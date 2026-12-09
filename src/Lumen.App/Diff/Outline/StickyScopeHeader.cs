using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;

namespace Lumen.App.Diff.Outline;

/// <summary>
/// The full-file view's sticky header: the type and member enclosing the first line on screen, whose own first lines
/// have scrolled away ("class OrderService › PlaceOrder()"). Each name is a button that scrolls back to it.
/// </summary>
internal sealed class StickyScopeHeader : Border
{
    private readonly DiffEditor _owner;
    private readonly StackPanel _path;
    private IReadOnlyList<StructureRange> _shown = [];

    public StickyScopeHeader(DiffEditor owner)
    {
        _owner = owner;
        Name = "StickyScope";
        VerticalAlignment = VerticalAlignment.Top;
        BorderThickness = new Thickness(0, 0, 0, 1);
        Padding = new Thickness(10, 2, 10, 2);
        IsVisible = false;
        this[!BackgroundProperty] = owner.GetResourceObservable("Surface.Raised").ToBinding();
        this[!BorderBrushProperty] = owner.GetResourceObservable("Border.Subtle").ToBinding();
        _path = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 2 };
        Child = _path;
    }

    /// <summary>The scopes shown, outermost first (empty when hidden).</summary>
    public IReadOnlyList<StructureRange> Shown => _shown;

    public void Show(IReadOnlyList<StructureRange> scopes, Func<StructureRange, int?> documentLine)
    {
        if (scopes.SequenceEqual(_shown))
        {
            return;
        }

        _shown = scopes;
        _path.Children.Clear();
        IsVisible = scopes.Count > 0;
        for (int i = 0; i < scopes.Count; i++)
        {
            StructureRange scope = scopes[i];
            if (i > 0)
            {
                TextBlock separator = new TextBlock { Text = "›", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(2, 0) };
                separator[!TextBlock.ForegroundProperty] = _owner.GetResourceObservable("Text.Tertiary").ToBinding();
                _path.Children.Add(separator);
            }

            TextBlock label = new TextBlock { Text = scope.Name, VerticalAlignment = VerticalAlignment.Center };
            label[!TextBlock.FontFamilyProperty] = _owner.GetResourceObservable("CodeFont").ToBinding();
            label[!TextBlock.FontSizeProperty] = _owner.GetResourceObservable("CodeFontSize").ToBinding();
            label[!TextBlock.ForegroundProperty] = _owner.GetResourceObservable(i == scopes.Count - 1 ? "Text.Primary" : "Text.Secondary").ToBinding();
            Button button = new Button
            {
                Content = label,
                Padding = new Thickness(4, 1),
                Background = Brushes.Transparent,
                BorderThickness = new Thickness(0),
                MinHeight = 0,
                Name = "StickyScope" + i,
            };
            button.Classes.Add("ghost");
            ToolTip.SetTip(button, $"Go to line {scope.StartLine}");
            button.Click += (_, _) =>
            {
                if (documentLine(scope) is { } line)
                {
                    _ = _owner.RevealDocumentLineAtTopAsync(line, App.Motion);
                }
            };
            _path.Children.Add(button);
        }
    }
}
