using Avalonia;
using Avalonia.Controls;
using DropPilot.App.Services;

namespace DropPilot.App.Controls;

/// <summary>
/// Attached properties for showing a remote image in an <see cref="Image"/>:
/// <c>AsyncImage.Url</c> sets the address and <c>AsyncImage.DecodeWidth</c> the width (in physical
/// pixels) to decode at. Loading happens off the UI thread and plays well with virtualized
/// lists: if the control is recycled for another item, the earlier load is ignored.
/// </summary>
public sealed class AsyncImage : AvaloniaObject
{
    public static readonly AttachedProperty<string?> UrlProperty =
        AvaloniaProperty.RegisterAttached<AsyncImage, Image, string?>("Url");

    public static readonly AttachedProperty<int> DecodeWidthProperty =
        AvaloniaProperty.RegisterAttached<AsyncImage, Image, int>("DecodeWidth", 128);

    static AsyncImage()
    {
        UrlProperty.Changed.AddClassHandler<Image>(OnUrlChanged);
    }

    /// <summary>Loader shared by the whole app; set at startup.</summary>
    public static ImageLoader? Loader { get; set; }

    public static string? GetUrl(Image image) => image.GetValue(UrlProperty);

    public static void SetUrl(Image image, string? value) => image.SetValue(UrlProperty, value);

    public static int GetDecodeWidth(Image image) => image.GetValue(DecodeWidthProperty);

    public static void SetDecodeWidth(Image image, int value) => image.SetValue(DecodeWidthProperty, value);

    private static async void OnUrlChanged(Image image, AvaloniaPropertyChangedEventArgs change)
    {
        var url = change.NewValue as string;
        var loader = Loader;
        if (string.IsNullOrEmpty(url) || loader is null)
        {
            image.Source = null;
            return;
        }

        var width = Math.Clamp(GetDecodeWidth(image), 16, 1024);
        if (loader.TryGetCached(url, width) is { } ready)
        {
            image.Source = ready;
            return;
        }

        image.Source = null;
        try
        {
            var bitmap = await loader.LoadAsync(url, width);
            // The control may have been recycled for another item in the meantime.
            if (bitmap is not null && GetUrl(image) == url)
            {
                image.Source = bitmap;
            }
        }
        catch (Exception)
        {
            // A thumbnail that fails to load must never affect the rest of the UI.
        }
    }
}
