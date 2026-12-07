using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Threading;
using Dropnaut.App.Controls;

namespace Dropnaut.App.Views;

/// <summary>
/// The app's own notification: a small card in the bottom-right corner of the main screen, just
/// above the taskbar. It never takes the focus and closes by itself, unless it is a hint, which
/// stays for as long as what it points at is still to be done.
/// </summary>
public sealed partial class ToastWindow : Window
{
    private static readonly TimeSpan Lifetime = TimeSpan.FromSeconds(6);
    private const int ScreenMargin = 8;
    private bool _stays;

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

    /// <summary>
    /// A hint with the app's own picture that stays until it is clicked or closed from outside:
    /// the next step of something the person started, shown over whatever they are looking at.
    /// </summary>
    public static ToastWindow Hint(string eyebrow, string title, string detail)
    {
        var hint = new ToastWindow(eyebrow, title, detail, imageUrl: null) { _stays = true };
        var assembly = typeof(ToastWindow).Assembly.GetName().Name;
        using var picture = AssetLoader.Open(new Uri($"avares://{assembly}/Assets/app-256.png"));
        hint.Picture.Source = Bitmap.DecodeToWidth(picture, 104);
        return hint;
    }

    /// <summary>The user clicked the notification.</summary>
    public event Action? Clicked;

    protected override void OnOpened(EventArgs e)
    {
        base.OnOpened(e);

        // Again once the window exists for real: only now is its screen scaling certain.
        PlaceInCorner();
        if (!_stays)
        {
            DispatcherTimer.RunOnce(Close, Lifetime);
        }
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
