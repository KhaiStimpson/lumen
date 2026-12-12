using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Lumen.App.ViewModels;

namespace Lumen.App.Views;

public sealed partial class AboutView : UserControl
{
    public AboutView() => InitializeComponent();

    private AboutViewModel? ViewModel => DataContext as AboutViewModel;

    private MainWindowViewModel? Shell => TopLevel.GetTopLevel(this)?.DataContext as MainWindowViewModel;

    private void OnOpenGitHub(object? sender, RoutedEventArgs e) => Shell?.OpenUrl(AboutViewModel.RepositoryUrl);

    private void OnOpenWebsite(object? sender, RoutedEventArgs e) => Shell?.OpenUrl(AboutViewModel.WebsiteUrl);

    private async void OnCopyVersionInfo(object? sender, RoutedEventArgs e)
    {
        if (ViewModel is { } about && TopLevel.GetTopLevel(this)?.Clipboard is { } clipboard)
        {
            await clipboard.SetTextAsync(about.VersionInfo).ConfigureAwait(true);
        }
    }
}
