using System.Globalization;
using Lumen.Contracts;

namespace Lumen.App.ViewModels;

public sealed class InboxItemViewModel(InboxItem item, DateTimeOffset now)
{
    public InboxItem Model { get; } = item;

    public string Reference => $"{Model.PullRequest.Owner}/{Model.PullRequest.Name}#{Model.PullRequest.Number}";

    public string RepositoryLabel => $"{Model.PullRequest.Owner}/{Model.PullRequest.Name}";

    public string NumberLabel => $"#{Model.PullRequest.Number}";

    public string Title => Model.Title;

    public string Author => Model.Author;

    public string AgeLabel => Age(Model.UpdatedAt?.ToDateTimeOffset() ?? now, now);

    public ReviewProgress Progress => Model.Progress ?? new ReviewProgress { ChangedLines = Model.Additions + Model.Deletions };

    /// <summary>"4,212 changed" alone until the change has been analysed, then "4,212 changed → 1,180 to read".</summary>
    public string ShrinkLabel => ProgressText.Shrink(Progress);

    /// <summary>The head moved since the analysis, so the to-read figure is out of date.</summary>
    public bool IsOutOfDate => Progress is { Analysed: true, OutOfDate: true };

    /// <summary>"3 of 8 slices reviewed"; empty until analysed.</summary>
    public string SlicesLabel => ProgressText.Slices(Progress);

    public bool HasSlices => SlicesLabel.Length > 0;

    public string SizeLabel => string.Create(
        CultureInfo.InvariantCulture,
        $"+{Model.Additions:N0} −{Model.Deletions:N0} · {Model.ChangedFiles} file{(Model.ChangedFiles == 1 ? "" : "s")}");

    public bool IsDraft => Model.IsDraft;

    public bool IsUnread => Model.Unread;

    public bool IsNew => Model.IsNew;

    /// <summary>"success", "failure", "pending" or "" (none), for the check glyph.</summary>
    public string ChecksKind => Model.Checks switch
    {
        InboxCheckState.Success => "success",
        InboxCheckState.Failure => "failure",
        InboxCheckState.Pending => "pending",
        _ => "",
    };

    public string ChecksLabel => Model.Checks switch
    {
        InboxCheckState.Success => "Checks passed",
        InboxCheckState.Failure => "Checks failing",
        InboxCheckState.Pending => "Checks running",
        _ => "No checks",
    };

    public bool HasChecks => Model.Checks != InboxCheckState.None;

    public string ReviewLabel => Model.Review switch
    {
        InboxReviewState.Approved => "Approved",
        InboxReviewState.ChangesRequested => "Changes requested",
        InboxReviewState.Awaiting => "Awaiting review",
        _ => "",
    };

    /// <summary>"approved", "changes" or "awaiting", for the pill colour.</summary>
    public string ReviewKind => Model.Review switch
    {
        InboxReviewState.Approved => "approved",
        InboxReviewState.ChangesRequested => "changes",
        InboxReviewState.Awaiting => "awaiting",
        _ => "",
    };

    public bool HasReviewState => ReviewLabel.Length > 0;

    /// <summary>"now", "5m", "3h", "2d", "Oct 3".</summary>
    public static string Age(DateTimeOffset at, DateTimeOffset now)
    {
        TimeSpan age = now - at;
        return age.TotalMinutes < 1 ? "just now"
            : age.TotalHours < 1 ? string.Create(CultureInfo.InvariantCulture, $"{(int)age.TotalMinutes}m ago")
            : age.TotalDays < 1 ? string.Create(CultureInfo.InvariantCulture, $"{(int)age.TotalHours}h ago")
            : age.TotalDays < 30 ? string.Create(CultureInfo.InvariantCulture, $"{(int)age.TotalDays}d ago")
            : at.ToLocalTime().ToString("MMM d", CultureInfo.InvariantCulture);
    }
}
