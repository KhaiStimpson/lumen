namespace Lumen.App.ViewModels;

/// <summary>One line of "Before you re-request": a thread and whether it's ready to go back.</summary>
public sealed class ChecklistItemViewModel(FeedbackItemViewModel item, string mark, string kind, string detail)
{
    public FeedbackItemViewModel Item { get; } = item;

    /// <summary>"✓", "✗" or "–", with the words beside it saying the same.</summary>
    public string Mark { get; } = mark;

    public bool IsOk => kind == "ok";

    public bool IsCrit => kind == "crit";

    public bool IsNeutral => kind == "none";

    public string Title => (Item.HasLabel ? Item.LabelText + " · " : "") + Item.LocationLabel;

    public string Detail { get; } = detail;
}
