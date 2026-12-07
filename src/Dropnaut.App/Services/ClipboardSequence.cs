using System.Runtime.InteropServices;

namespace Dropnaut.App.Services;

/// <summary>
/// Tells whether the clipboard has changed without opening it: Windows counts every change, and
/// reading the count disturbs no other program. The contents are only read once it has moved.
/// </summary>
internal static class ClipboardSequence
{
    /// <summary>The count of changes so far; it differs after anything is copied.</summary>
    public static uint Current => GetClipboardSequenceNumber();

    // A signature that needs no marshalling: no unsafe code and no runtime code generation required.
    [DllImport("user32.dll", ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern uint GetClipboardSequenceNumber();
}
