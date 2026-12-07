using System.Runtime.InteropServices;
using System.Security;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Dropnaut.Core;
using Microsoft.Win32;

namespace Dropnaut.App.Services;

/// <summary>
/// Standard Windows notifications: the ones that slide in above the clock and stay in the
/// notification center. Windows only accepts them from an app it knows by name, so choosing this
/// style registers the app's name and icon for the current user (and choosing the app's own style
/// removes that again). Nothing is written unless the user picks the option in Settings; with it
/// picked, a registration made under an earlier name of the app moves to the current name.
/// </summary>
internal static class WindowsNotifications
{
    private const string RegistryRoot = @"Software\Classes\AppUserModelId\";
    private const string IconFileName = "notification-icon.png";

    private static readonly Guid XmlDocumentIoId = new("6cd0e74e-ee65-4489-9ebf-ca43e87ba637");
    private static readonly Guid XmlDocumentId = new("f7f3a506-1e87-42d6-bcfb-b8c809fa5494");
    private static readonly Guid ToastFactoryId = new("04124b20-82c6-4229-b109-fd9ed4662b53");
    private static readonly Guid ToastManagerId = new("50ac103f-d235-4598-bbef-98fe4d1a3ad4");

    private static string ApplicationId => AppInfo.Name;

    private static string RegistryPath => RegistryRoot + ApplicationId;

    /// <summary>Whether Windows already knows the app's name, i.e. the user chose this style before.</summary>
    public static bool IsRegistered()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RegistryPath);
            return key is not null;
        }
        catch (Exception exception) when (exception is SecurityException or UnauthorizedAccessException or IOException)
        {
            return false;
        }
    }

    /// <summary>Tells Windows the name and icon to show on the app's notifications.</summary>
    public static bool Register(string dataDirectory)
    {
        try
        {
            using var key = Registry.CurrentUser.CreateSubKey(RegistryPath, writable: true);
            if (key is null)
            {
                return false;
            }

            key.SetValue("DisplayName", AppInfo.Name, RegistryValueKind.String);
            if (WriteIcon(dataDirectory) is { } icon)
            {
                key.SetValue("IconUri", icon, RegistryValueKind.String);
            }

            return true;
        }
        catch (Exception exception) when (exception is SecurityException or UnauthorizedAccessException or IOException)
        {
            return false;
        }
    }

    /// <summary>
    /// For an app that has been renamed while the user had this style picked: Windows knows it by
    /// its earlier name only, so it is registered under the current one and the old registration
    /// is removed. Returns true when something changed.
    /// </summary>
    public static bool CarryOver(string dataDirectory)
    {
        var changed = false;
        foreach (var former in AppInfo.PreviousNames)
        {
            try
            {
                using (var key = Registry.CurrentUser.OpenSubKey(RegistryRoot + former))
                {
                    // Only the app's own: the one whose icon is the file Register writes.
                    if (key?.GetValue("IconUri") is not string icon
                        || !string.Equals(Path.GetFileName(icon), IconFileName, StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }
                }

                Registry.CurrentUser.DeleteSubKeyTree(RegistryRoot + former, throwOnMissingSubKey: false);
                changed = true;
            }
            catch (Exception exception) when (exception is SecurityException or UnauthorizedAccessException or IOException or ArgumentException)
            {
            }
        }

        if (!IsRegistered())
        {
            changed |= Register(dataDirectory);
        }

        return changed;
    }

    public static void Unregister()
    {
        try
        {
            Registry.CurrentUser.DeleteSubKeyTree(RegistryPath, throwOnMissingSubKey: false);
        }
        catch (Exception exception) when (exception is SecurityException or UnauthorizedAccessException or IOException)
        {
        }
    }

    private static string? WriteIcon(string dataDirectory)
    {
        try
        {
            var path = Path.Combine(dataDirectory, IconFileName);
            var assembly = typeof(WindowsNotifications).Assembly.GetName().Name;
            using var source = AssetLoader.Open(new Uri($"avares://{assembly}/Assets/app-256.png"));
            using var target = File.Create(path);
            source.CopyTo(target);
            return path;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or FileNotFoundException)
        {
            return null;
        }
    }

    /// <summary>
    /// Saves a picture as a small PNG the notification can show (Windows takes local files only).
    /// Returns null when there is no picture to show.
    /// </summary>
    public static async Task<string?> PrepareImageAsync(ImageLoader images, string? url, string dataDirectory)
    {
        if (string.IsNullOrEmpty(url))
        {
            return null;
        }

        try
        {
            if (await images.LoadAsync(url, 128) is not Bitmap bitmap)
            {
                return null;
            }

            var path = Path.Combine(dataDirectory, "cache", "notification.png");
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            bitmap.Save(path, PngBitmapEncoderOptions.Default);
            return path;
        }
        catch (Exception)
        {
            // A notification without its picture is still a notification.
            return null;
        }
    }

    /// <summary>
    /// Shows a notification with up to three lines of text. Returns false when Windows would not
    /// take it, so the caller can fall back to the app's own; <paramref name="error"/> says why.
    /// </summary>
    public static bool TryShow(IReadOnlyList<string> lines, string? imagePath, out string? error)
    {
        if (!IsRegistered())
        {
            error = "the app is not registered for Windows notifications";
            return false;
        }

        return TryShow(ApplicationId, lines, imagePath, out error);
    }

    /// <summary>Shows the notification under the given application id, which Windows must know.</summary>
    internal static unsafe bool TryShow(string applicationName, IReadOnlyList<string> lines, string? imagePath, out string? error)
    {
        error = null;
        nint documentClass = 0, toastClass = 0, managerClass = 0, applicationId = 0, xmlText = 0;
        nint document = 0, documentIo = 0, xmlDocument = 0, factory = 0, toast = 0, manager = 0, notifier = 0;
        try
        {
            Check(CreateString("Windows.Data.Xml.Dom.XmlDocument", out documentClass));
            Check(CreateString("Windows.UI.Notifications.ToastNotification", out toastClass));
            Check(CreateString("Windows.UI.Notifications.ToastNotificationManager", out managerClass));
            Check(CreateString(applicationName, out applicationId));
            Check(CreateString(BuildXml(lines, imagePath), out xmlText));

            // The notification content is an XML document.
            Check(RoActivateInstance(documentClass, out document));
            Check(QueryInterface(document, XmlDocumentIoId, out documentIo));
            Check(((delegate* unmanaged[Stdcall]<nint, nint, int>)Slot(documentIo, 6))(documentIo, xmlText));
            Check(QueryInterface(document, XmlDocumentId, out xmlDocument));

            var factoryId = ToastFactoryId;
            Check(RoGetActivationFactory(toastClass, &factoryId, out factory));
            nint created;
            Check(((delegate* unmanaged[Stdcall]<nint, nint, nint*, int>)Slot(factory, 6))(factory, xmlDocument, &created));
            toast = created;

            var managerId = ToastManagerId;
            Check(RoGetActivationFactory(managerClass, &managerId, out manager));
            nint notifierPointer;
            Check(((delegate* unmanaged[Stdcall]<nint, nint, nint*, int>)Slot(manager, 7))(manager, applicationId, &notifierPointer));
            notifier = notifierPointer;

            Check(((delegate* unmanaged[Stdcall]<nint, nint, int>)Slot(notifier, 6))(notifier, toast));
            return true;
        }
        catch (Exception exception) when (exception is COMException or DllNotFoundException or EntryPointNotFoundException)
        {
            error = exception.Message;
            return false;
        }
        finally
        {
            Release(notifier);
            Release(manager);
            Release(toast);
            Release(factory);
            Release(xmlDocument);
            Release(documentIo);
            Release(document);
            DeleteString(xmlText);
            DeleteString(applicationId);
            DeleteString(managerClass);
            DeleteString(toastClass);
            DeleteString(documentClass);
        }
    }

    private static string BuildXml(IReadOnlyList<string> lines, string? imagePath)
    {
        var builder = new System.Text.StringBuilder("<toast><visual><binding template=\"ToastGeneric\">");
        foreach (var line in lines.Take(3))
        {
            builder.Append("<text>").Append(SecurityElement.Escape(line)).Append("</text>");
        }

        if (imagePath is not null && File.Exists(imagePath))
        {
            builder.Append("<image placement=\"appLogoOverride\" src=\"")
                .Append(SecurityElement.Escape(new Uri(imagePath).AbsoluteUri))
                .Append("\"/>");
        }

        return builder.Append("</binding></visual></toast>").ToString();
    }

    // ───────────────────────────── Windows Runtime plumbing ─────────────────────────────

    private static void Check(int result)
    {
        if (result < 0)
        {
            throw new COMException($"Windows refused the notification (0x{result:X8}).", result);
        }
    }

    /// <summary>Method number <paramref name="index"/> of a COM object's interface.</summary>
    private static unsafe void* Slot(nint instance, int index) => (*(void***)instance)[index];

    private static unsafe int QueryInterface(nint instance, Guid interfaceId, out nint result)
    {
        nint found;
        var code = ((delegate* unmanaged[Stdcall]<nint, Guid*, nint*, int>)Slot(instance, 0))(instance, &interfaceId, &found);
        result = code < 0 ? 0 : found;
        return code;
    }

    private static unsafe void Release(nint instance)
    {
        if (instance != 0)
        {
            ((delegate* unmanaged[Stdcall]<nint, uint>)Slot(instance, 2))(instance);
        }
    }

    private static unsafe int CreateString(string text, out nint handle)
    {
        fixed (char* characters = text)
        {
            return WindowsCreateString(characters, (uint)text.Length, out handle);
        }
    }

    private static void DeleteString(nint handle)
    {
        if (handle != 0)
        {
            _ = WindowsDeleteString(handle);
        }
    }

    [DllImport("combase.dll", ExactSpelling = true)]
    private static extern unsafe int WindowsCreateString(char* source, uint length, out nint handle);

    [DllImport("combase.dll", ExactSpelling = true)]
    private static extern int WindowsDeleteString(nint handle);

    [DllImport("combase.dll", ExactSpelling = true)]
    private static extern int RoActivateInstance(nint activatableClassId, out nint instance);

    [DllImport("combase.dll", ExactSpelling = true)]
    private static extern unsafe int RoGetActivationFactory(nint activatableClassId, Guid* interfaceId, out nint factory);
}
