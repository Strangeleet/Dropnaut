using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using DropPilot.App.Localization;
using DropPilot.Core;
using DropPilot.Core.Config;

namespace DropPilot.App.Views;

/// <summary>
/// Asked when the window is closed and the user has not said yet what that should do: keep the
/// app running in the tray, or exit. Closing the question itself (its own close button, Esc)
/// answers nothing and leaves the window open.
/// </summary>
public sealed partial class CloseDialog : Window
{
    public CloseDialog()
    {
        InitializeComponent();
        Title = AppInfo.Name;
        AppNameText.Text = AppInfo.Name;
        TitleText.Text = Loc.T("Close.Title", AppInfo.Name);
        BodyText.Text = Loc.T("Close.Text", AppInfo.Name);
    }

    /// <summary>What the user chose; null when the question was dismissed.</summary>
    public CloseAction? Choice { get; private set; }

    /// <summary>Whether the choice is to be used from now on without asking.</summary>
    public bool Remember => Choice is not null && RememberBox.IsChecked == true;

    protected override void OnOpened(EventArgs e)
    {
        base.OnOpened(e);

        // Staying in the tray is what the app is for, so it is the answer Enter gives.
        TrayButton.Focus();
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            Close();
            return;
        }

        base.OnKeyDown(e);
    }

    private void OnTray(object? sender, RoutedEventArgs e) => Answer(CloseAction.Tray);

    private void OnExit(object? sender, RoutedEventArgs e) => Answer(CloseAction.Exit);

    private void Answer(CloseAction choice)
    {
        Choice = choice;
        Close();
    }
}
