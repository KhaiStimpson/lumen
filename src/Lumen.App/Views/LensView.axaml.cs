using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Lumen.App.Diff;
using Lumen.App.ViewModels;

namespace Lumen.App.Views;

/// <summary>A lens line: indented to its member's code at the current zoom, and as tall as a line of code.</summary>
public partial class LensView : UserControl
{
    public LensView()
    {
        InitializeComponent();
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        CodeAreaSettings.Current.PropertyChanged += OnSettingsChanged;
        Layout();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        CodeAreaSettings.Current.PropertyChanged -= OnSettingsChanged;
    }

    private void OnSettingsChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(CodeAreaSettings.Zoom))
        {
            Layout();
        }
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        Layout();
    }

    private void Layout()
    {
        if (DataContext is not MemberLensViewModel lens || this.FindControl<StackPanel>("LensLine") is not { } line)
        {
            return;
        }

        double size = CodeAreaSettings.Current.FontSize;
        FontFamily font = Application.Current?.TryFindResource("CodeFont", out object? found) == true && found is FontFamily family ? family : FontFamily.Default;
        FormattedText probe = new FormattedText("0000000000", System.Globalization.CultureInfo.InvariantCulture, FlowDirection.LeftToRight, new Typeface(font), size, Brushes.Black);
        line.Margin = new Thickness(lens.IndentColumns * probe.WidthIncludingTrailingWhitespace / 10, 0, 0, 0);
        // As tall as the code's text: the editor sits an inline element on the text's baseline, so anything taller makes
        // the row taller than a line of code.
        line.Height = Math.Round(size);
    }
}
