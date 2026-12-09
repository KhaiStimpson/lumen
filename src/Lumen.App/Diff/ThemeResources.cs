using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace Lumen.App.Diff;

internal static class ThemeResources
{
    public static IBrush Brush(StyledElement element, string key) =>
        element.TryFindResource(key, element.ActualThemeVariant, out object? value) && value is IBrush brush
            ? brush
            : Brushes.Transparent;
}
