using Avalonia;
using CommunityToolkit.Mvvm.ComponentModel;

namespace Lumen.App.Diff;

/// <summary>
/// How code reads, app-wide: the zoom level (Ctrl+wheel, Ctrl+plus / minus / 0, as in Visual Studio) and the tab
/// width. Every <see cref="DiffEditor"/> and <see cref="CodeSnippet"/> follows it; Appearance saves it to settings.json.
/// </summary>
public sealed partial class CodeAreaSettings : ObservableObject
{
    /// <summary>The font size code is drawn at, at 100% (Gauge mono 12px). Matches <c>CodeFontSize</c> in Resources.axaml.</summary>
    public const double BaseFontSize = 12;

    /// <summary>Snippets in cards and the inspector use the same mono size as the diff (Gauge: 12px for code).</summary>
    public const double BaseSnippetFontSize = 12;

    public const int MinZoom = 50;

    public const int MaxZoom = 300;

    public const int DefaultTabSize = 4;

    /// <summary>
    /// Zoom stops, in percent. Visual Studio's own zoom list (50, 70, 100, 150, 200) with finer steps between, so
    /// Ctrl+wheel moves in small, even-feeling increments; 300% is the ceiling the brief asked for.
    /// </summary>
    public static readonly IReadOnlyList<int> ZoomSteps = [50, 60, 70, 80, 90, 100, 110, 125, 150, 175, 200, 250, 300];

    public static CodeAreaSettings Current { get; } = new();

    /// <summary>Zoom in percent, between <see cref="MinZoom"/> and <see cref="MaxZoom"/>.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(FontSize), nameof(SnippetFontSize), nameof(ZoomLabel))]
    public partial int Zoom { get; set; } = 100;

    /// <summary>Columns per tab stop (2–8).</summary>
    [ObservableProperty]
    public partial int TabSize { get; set; } = DefaultTabSize;

    /// <summary>Member lenses above changed types and members ("3 references, 1 outside this change"); on by default.</summary>
    [ObservableProperty]
    public partial bool MemberLenses { get; set; } = true;

    public double FontSize => Math.Round(BaseFontSize * Zoom / 100.0, 2);

    public double SnippetFontSize => Math.Round(BaseSnippetFontSize * Zoom / 100.0, 2);

    public string ZoomLabel => $"{Zoom}%";

    /// <summary>The next stop above (+1) or below (-1) <paramref name="zoom"/>, clamped to the ends.</summary>
    public static int Step(int zoom, int direction)
    {
        if (direction > 0)
        {
            return ZoomSteps.FirstOrDefault(s => s > zoom, MaxZoom);
        }

        return ZoomSteps.LastOrDefault(s => s < zoom, MinZoom);
    }

    public void ZoomIn() => Zoom = Step(Zoom, +1);

    public void ZoomOut() => Zoom = Step(Zoom, -1);

    public void ResetZoom() => Zoom = 100;

    partial void OnZoomChanged(int value)
    {
        int clamped = Math.Clamp(value, MinZoom, MaxZoom);
        if (clamped != value)
        {
            Zoom = clamped;
            return;
        }

        Apply();
    }

    partial void OnTabSizeChanged(int value)
    {
        int clamped = Math.Clamp(value, 1, 16);
        if (clamped != value)
        {
            TabSize = clamped;
        }
    }

    /// <summary>
    /// Publishes the zoomed font sizes as the <c>CodeFontSize</c> and <c>CodeSnippetFontSize</c> resources, so
    /// everything bound to them (the diff, its gutter, snippets) follows at once.
    /// </summary>
    public void Apply()
    {
        if (Application.Current is { } app)
        {
            app.Resources["CodeFontSize"] = FontSize;
            app.Resources["CodeSnippetFontSize"] = SnippetFontSize;
        }
    }
}
