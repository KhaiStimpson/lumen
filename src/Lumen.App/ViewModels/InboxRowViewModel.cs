using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Lumen.Contracts;

namespace Lumen.App.ViewModels;

/// <summary>One row of the workbench list.</summary>
public sealed partial class InboxRowViewModel(
    InboxRow row,
    IReadOnlyList<string> words,
    DateTimeOffset now,
    bool cantTell,
    Action<InboxRowViewModel> select,
    Func<InboxRowViewModel, Task> open) : ObservableObject
{
    private const int MaxTicks = 6;

    private int SlicesTotal => Math.Max(row.Progress.SlicesTotal, row.Progress.Slices.Count);

    private int SlicesReviewed => Math.Max(row.Progress.SlicesReviewed, row.Progress.Slices.Count(s => s.Reviewed));

    public InboxRow Row => row;

    public string Title => row.Title;

    public IReadOnlyList<TitlePart> TitleParts { get; } = [.. InboxQuery.Highlight(row.Title, words).Select(p => new TitlePart(p.Text, p.Match))];

    /// <summary>"shop#42 · priya-n · 2d ago", or "C:\work\shop · against main · 10d ago" for a local branch.</summary>
    public string SubLine => row.Local is { } local
        ? $"{local.Ref.ClonePath} · against {(local.Ref.BaseRef.Length > 0 ? local.Ref.BaseRef : "default")}{When}"
        : $"{RepositoryName}#{row.Number} · {row.Author}{When}";

    private string RepositoryName => row.Repository[(row.Repository.IndexOf('/', StringComparison.Ordinal) + 1)..];

    private string When => row.Updated == DateTimeOffset.MinValue ? "" : " · " + InboxItemViewModel.Age(row.Updated, now);

    public bool IsUnread => row.Unread;

    public bool IsDraft => row.IsDraft;

    public bool IsLocal => row.Source == InboxRowSource.Local;

    public bool IsStale => row.Progress is { Analysed: true, OutOfDate: true };

    /// <summary>Listed under "Can't tell yet": the query asks something only an analysis knows.</summary>
    public bool CantTell => cantTell;

    public bool IsAnalysed => row.Analysed;

    /// <summary>"3,879" when analysed, else "60 changed" (a dash when not even that is known).</summary>
    public string ToReadLabel => row.Analysed
        ? row.Progress.ToReadLines.ToString("N0", CultureInfo.InvariantCulture)
        : row.ChangedLines > 0 ? string.Create(CultureInfo.InvariantCulture, $"{row.ChangedLines:N0} changed") : "—";

    /// <summary>"of 19,820" under the to-read figure.</summary>
    public string ToReadDetail => row.Analysed ? string.Create(CultureInfo.InvariantCulture, $"of {row.Progress.ChangedLines:N0}") : "";

    public bool HasToReadDetail => ToReadDetail.Length > 0;

    /// <summary>One box per slice, filled when reviewed; past six slices the words carry it alone.</summary>
    public IReadOnlyList<bool> Ticks => SlicesTotal is > 0 and <= MaxTicks
        ? row.Progress.Slices.Count > 0
            ? [.. row.Progress.Slices.Select(s => s.Reviewed)]
            : [.. Enumerable.Range(0, SlicesTotal).Select(i => i < SlicesReviewed)]
        : [];

    public string SlicesLabel => !row.Analysed ? "not analysed"
        : SlicesTotal == 0 ? "—"
        : string.Create(CultureInfo.InvariantCulture, $"{SlicesReviewed} of {SlicesTotal}");

    public bool HasTicks => Ticks.Count > 0;

    /// <summary>"✕ failing", "● running", "✓ pass", or a dash. The word carries the meaning; colour repeats it.</summary>
    public string ChecksLabel => row.Checks switch
    {
        InboxCheckState.Failure => "✕ failing",
        InboxCheckState.Pending => "● running",
        InboxCheckState.Success => "✓ pass",
        _ => "—",
    };

    /// <summary>"crit", "warn", "ok" or "" for the label colour.</summary>
    public string ChecksTone => row.Checks switch
    {
        // Only a failure asks for action; running and passing checks are plain text (Gauge: colour only what needs you).
        InboxCheckState.Failure => "crit",
        _ => "",
    };

    public string ReviewLabel => row.Review switch
    {
        InboxReviewState.Awaiting => row.Source == InboxRowSource.Requested ? "Awaiting you" : "Awaiting",
        InboxReviewState.Approved => "Approved",
        InboxReviewState.ChangesRequested => "Changes req.",
        _ => "—",
    };

    /// <summary>"you" when the review waits on you (bold, not a warning colour); every other review state is plain text.</summary>
    public string ReviewTone => row.Review == InboxReviewState.Awaiting && row.Source == InboxRowSource.Requested ? "you" : "";

    public string Tip => row.Local is null ? row.Reference : row.Local.Ref.ClonePath;

    [ObservableProperty]
    public partial bool IsSelected { get; set; }

    [RelayCommand]
    private void Select() => select(this);

    [RelayCommand]
    private Task Open() => open(this);
}
