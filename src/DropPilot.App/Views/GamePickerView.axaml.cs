using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Threading;
using DropPilot.App.ViewModels;

namespace DropPilot.App.Views;

public sealed partial class GamePickerView : UserControl
{
    public GamePickerView()
    {
        InitializeComponent();
    }

    // Opens ready to type: the search box takes the keyboard.
    private void OnOpened(object? sender, EventArgs e)
    {
        if (DataContext is GamePickerViewModel viewModel)
        {
            viewModel.SearchText = string.Empty;
        }

        Dispatcher.UIThread.Post(() => SearchBox?.Focus(), DispatcherPriority.Input);
    }

    private void OnSelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (sender is ListBox { SelectedItem: GameOptionViewModel option } list && DataContext is GamePickerViewModel viewModel)
        {
            list.SelectedItem = null;
            Opener.Flyout?.Hide();
            viewModel.Pick(option);
        }
    }

    // Enter takes the first game of the list; Escape is handled by the drop-down itself.
    private void OnSearchKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && DataContext is GamePickerViewModel viewModel && viewModel.PickFirst())
        {
            Opener.Flyout?.Hide();
            e.Handled = true;
        }
    }
}
