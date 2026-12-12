using CommunityToolkit.Mvvm.ComponentModel;

namespace Lumen.App.ViewModels;

public sealed partial class PaletteItemViewModel(PaletteItemKind kind, string title, string detail, string shortcut, Func<Task> run) : ObservableObject
{
    public PaletteItemKind Kind { get; } = kind;

    public string Title { get; } = title;

    public string Detail { get; } = detail;

    /// <summary>The key that does the same thing without the palette, e.g. "J" or "Ctrl+F".</summary>
    public string Shortcut { get; } = shortcut;

    public bool HasShortcut => Shortcut.Length > 0;

    public string KindLabel => KindText ?? Kind switch
    {
        PaletteItemKind.File => "File",
        PaletteItemKind.PullRequest => "Pull request",
        PaletteItemKind.Symbol => "Symbol",
        PaletteItemKind.View => "View",
        _ => "Action",
    };

    /// <summary>The palette group this item is listed under.</summary>
    public string Group => Kind switch
    {
        PaletteItemKind.File => "Files",
        PaletteItemKind.PullRequest => "Pull requests",
        PaletteItemKind.Symbol => "Symbols",
        PaletteItemKind.View => "Views",
        _ => "Commands",
    };

    /// <summary>True for the first item of its group in the current list: it shows the group header.</summary>
    [ObservableProperty]
    public partial bool StartsGroup { get; set; }

    /// <summary>A symbol's kind in words ("method", "class"), in place of the item kind.</summary>
    public string? KindText { get; init; }

    /// <summary>"in this change" and the like, written as a pill.</summary>
    public string Tag { get; init; } = "";

    public bool HasTag => Tag.Length > 0;

    [ObservableProperty]
    public partial bool IsSelected { get; set; }

    public Task RunAsync() => run();
}
