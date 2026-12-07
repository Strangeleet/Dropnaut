using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Threading;
using DropPilot.App.Controls;

namespace DropPilot.App.Views;

/// <summary>
/// The app's own notification: a small card in the bottom-right corner of the main screen, just
/// above the taskbar. It never takes the focus and closes by itself.
/// </summary>
public sealed partial class ToastWindow : Window
{
    private static readonly TimeSpan Lifetime = TimeSpan.FromSeconds(6);
    private const int ScreenMargin = 8;

    public ToastWindow()
    {
        InitializeComponent();
    }

    public ToastWindow(string eyebrow, string title, string detail, string? imageUrl)
        : this()
    {
        EyebrowText.Text = eyebrow;
        TitleText.Text = title;
        DetailText.Text = detail;
        AsyncImage.SetDecodeWidth(Picture, 104);
        AsyncImage.SetUrl(Picture, imageUrl);
        PlaceInCorner();
    }

    /// <summary>The user clicked the notification.</summary>
    public event Action? Clicked;

    protected override void OnOpened(EventArgs e)
    {
        base.OnOpened(e);

        // Again once the window exists for real: only now is its screen scaling certain.
        PlaceInCorner();
        DispatcherTimer.RunOnce(Close, Lifetime);
    }

    /// <summary>
    /// Puts the window against the bottom-right corner of the main screen's working area (the
    /// screen minus the taskbar). The size comes from the fixed Width and Height, not from the
    /// layout, which has not happened yet when the window is first placed.
    /// </summary>
    private void PlaceInCorner()
    {
        if (Screens.Primary is not { } screen)
        {
            return;
        }

        var area = screen.WorkingArea;
        var width = (int)Math.Ceiling(Width * screen.Scaling);
        var height = (int)Math.Ceiling(Height * screen.Scaling);
        var margin = (int)Math.Round(ScreenMargin * screen.Scaling);
        Position = new PixelPoint(area.Right - width - margin, area.Bottom - height - margin);
    }

    private void OnPressed(object? sender, PointerPressedEventArgs e)
    {
        Clicked?.Invoke();
        Close();
    }
}
