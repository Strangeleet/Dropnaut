using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Platform.Storage;
using DropPilot.App.Localization;
using DropPilot.App.ViewModels;

namespace DropPilot.App.Views;

public sealed partial class MainWindow : Window
{
    public MainWindow()
    {
        InitializeComponent();
    }

    public MainWindow(MainViewModel viewModel)
        : this()
    {
        DataContext = viewModel;

        // The view models know nothing about the window: it lends them what they need from it.
        viewModel.Activity.CopyText = CopyTextAsync;
        viewModel.Settings.PickSessionFile = PickSessionFileAsync;
        viewModel.Login.PickSessionFile = PickSessionFileAsync;
    }

    private Task CopyTextAsync(string text) => Clipboard?.SetTextAsync(text) ?? Task.CompletedTask;

    private async Task<string?> PickSessionFileAsync()
    {
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = Loc.T("Picker.Title"),
            AllowMultiple = false,
            FileTypeFilter =
            [
                new FilePickerFileType(Loc.T("Picker.FileType")) { Patterns = ["cookies.jar", "*.jar", "*.json"] },
                FilePickerFileTypes.All,
            ],
        });
        return files.Count > 0 ? files[0].TryGetLocalPath() : null;
    }
}
