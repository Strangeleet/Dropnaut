using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Platform.Storage;
using Dropnaut.App.Localization;
using Dropnaut.App.ViewModels;

namespace Dropnaut.App.Views;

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

    /// <summary>
    /// Copies a text. The clipboard belongs to every program at once, so Windows may refuse it
    /// for a moment while another one holds it: that is a copy that did not happen, not an error.
    /// </summary>
    private async Task CopyTextAsync(string text)
    {
        if (Clipboard is not { } clipboard)
        {
            return;
        }

        try
        {
            await clipboard.SetTextAsync(text);
        }
        catch (Exception exception) when (exception is System.Runtime.InteropServices.ExternalException or InvalidOperationException or TimeoutException)
        {
        }
    }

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
