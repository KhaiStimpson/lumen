namespace Lumen.App.ViewModels;

/// <summary>A stop on the Since review timeline: opened, a push, a review, now.</summary>
public sealed class TimelineStopViewModel(string title, string detail, string kind)
{
    public string Title { get; } = title;

    public string Detail { get; } = detail;

    /// <summary>"commit", "approved", "changes", "comment" or "now", for the dot's colour (the title says the same).</summary>
    public string Kind { get; } = kind;

    public bool IsApproved => Kind == "approved";

    public bool IsChanges => Kind == "changes";

    public bool IsNow => Kind == "now";

    public bool IsPlain => !IsApproved && !IsChanges && !IsNow;
}
