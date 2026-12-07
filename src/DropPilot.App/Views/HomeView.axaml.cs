using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using DropPilot.App.ViewModels;

namespace DropPilot.App.Views;

public sealed partial class HomeView : UserControl
{
    public HomeView()
    {
        InitializeComponent();
    }

    // The list of live channels is only asked for when the user opens it.
    private void OnChannelsOpened(object? sender, EventArgs e)
    {
        if (DataContext is HomeViewModel viewModel)
        {
            viewModel.LoadChannelsCommand.Execute(null);
        }
    }

    // Picking an entry closes the list. The click reaches this handler before the entry's own
    // command runs, and a command does not run on a button that has just left the screen, so the
    // list is closed afterwards.
    private void OnChannelPicked(object? sender, RoutedEventArgs e) =>
        Dispatcher.UIThread.Post(() => ChannelButton.Flyout?.Hide());
}
