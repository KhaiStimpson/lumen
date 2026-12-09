using CommunityToolkit.Mvvm.ComponentModel;

namespace Lumen.App.ViewModels;

/// <summary>One row of a code list (the code menu, the definition picker).</summary>
public sealed partial class CodeListItem(string title, string detail, string shortcut, bool isEnabled, Func<Task> run) : ObservableObject
{
    public string Title { get; } = title;

    public string Detail { get; } = detail;

    public bool HasDetail => Detail.Length > 0;

    /// <summary>The key that does the same without the list ("F12").</summary>
    public string Shortcut { get; } = shortcut;

    public bool HasShortcut => Shortcut.Length > 0;

    public bool IsEnabled { get; } = isEnabled;

    /// <summary>A rule above this row (the next part's commands sit below one).</summary>
    public bool SeparatorBefore { get; init; }

    /// <summary>"changed in this change" and the like, written next to the title.</summary>
    public string Tag { get; init; } = "";

    public bool HasTag => Tag.Length > 0;

    [ObservableProperty]
    public partial bool IsSelected { get; set; }

    public Task RunAsync() => run();
}
