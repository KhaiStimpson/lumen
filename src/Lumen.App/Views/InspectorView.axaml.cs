using Avalonia.Controls;
using Avalonia.Interactivity;

namespace Lumen.App.Views;

/// <summary>The right pane's Dossier tab.</summary>
public sealed partial class InspectorView : UserControl
{
    public InspectorView() => InitializeComponent();

    /// <summary>A label chip keeps the keyboard in the composer, so Ctrl+Enter still adds the comment.</summary>
    private void OnLabelChipClick(object? sender, RoutedEventArgs e)
    {
        if (this.FindControl<TextBox>("DossierComposer") is { } box)
        {
            box.Focus();
            box.CaretIndex = box.Text?.Length ?? 0;
        }
    }
}
