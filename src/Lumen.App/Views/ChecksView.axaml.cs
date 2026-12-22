using Avalonia.Controls;
using Avalonia.Interactivity;

namespace Lumen.App.Views;

public sealed partial class ChecksView : UserControl
{
    public ChecksView()
    {
        InitializeComponent();
    }

    private async void OnOpen(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string url })
        {
            await Services.WebLink.OpenAsync(this, url).ConfigureAwait(true);
        }
    }
}
