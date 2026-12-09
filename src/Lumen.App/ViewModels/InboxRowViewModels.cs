using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Lumen.Contracts;

namespace Lumen.App.ViewModels;

/// <summary>A piece of a title: matched words are marked.</summary>
public sealed record TitlePart(string Text, bool IsMatch);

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
        InboxCheckState.Failure => "crit",
        InboxCheckState.Pending => "warn",
        InboxCheckState.Success => "ok",
        _ => "",
    };

    public string ReviewLabel => row.Review switch
    {
        InboxReviewState.Awaiting => row.Source == InboxRowSource.Requested ? "Awaiting you" : "Awaiting",
        InboxReviewState.Approved => "Approved",
        InboxReviewState.ChangesRequested => "Changes req.",
        _ => "—",
    };

    public string ReviewTone => row.Review switch
    {
        InboxReviewState.Approved => "ok",
        InboxReviewState.ChangesRequested => "crit",
        InboxReviewState.Awaiting => "warn",
        _ => "",
    };

    public string Tip => row.Local is null ? row.Reference : row.Local.Ref.ClonePath;

    [ObservableProperty]
    public partial bool IsSelected { get; set; }

    [RelayCommand]
    private void Select() => select(this);

    [RelayCommand]
    private Task Open() => open(this);
}

public sealed partial class InspectorSliceViewModel(ProgressSlice slice, int number, int widest, Func<InspectorSliceViewModel, Task> open)
{
    public string Id => slice.Id;

    public int Number => number;

    /// <summary>"1 · Contacts / Enrich page".</summary>
    public string Label => string.Create(CultureInfo.InvariantCulture, $"{number} · {slice.Title}");

    public string LinesLabel => slice.OpenLines > 0 ? slice.OpenLines.ToString("N0", CultureInfo.InvariantCulture) : "folded";

    public bool IsReviewed => slice.Reviewed;

    /// <summary>Bar share of the widest slice, as star widths.</summary>
    public double Fill => widest == 0 ? 0 : Math.Max(slice.OpenLines, widest / 50.0);

    public double Rest => Math.Max(0, widest - Fill);

    public string Tip => string.Create(CultureInfo.InvariantCulture, $"{slice.Files} file{(slice.Files == 1 ? "" : "s")}{(slice.Reviewed ? " · reviewed" : "")}. Opens the review at this slice{(number <= 9 ? $" ({number})" : "")}.");

    [RelayCommand]
    private Task Open() => open(this);
}

public sealed class InspectorFlagViewModel(ProgressFlag flag)
{
    public string KindLabel => FlagViewModel.Label(flag.Kind);

    public string Message => flag.Message;

    /// <summary>"EnrichJob.cs:88".</summary>
    public string Location => string.Create(CultureInfo.InvariantCulture, $"{flag.Path[(flag.Path.LastIndexOf('/') + 1)..]}:{flag.Line}");

    public string Path => flag.Path;
}

/// <summary>The docked inspector: the selected row before you open it.</summary>
public sealed class InboxInspectorViewModel
{
    public InboxInspectorViewModel(InboxRow row, InboxQuery query, QueryContext context, Func<InspectorSliceViewModel, Task> openAtSlice)
    {
        Row = row;
        ReviewProgress p = row.Progress;
        int widest = p.Slices.Count == 0 ? 0 : p.Slices.Max(s => s.OpenLines);
        Slices = [.. p.Slices.Select((s, i) => new InspectorSliceViewModel(s, i + 1, widest, openAtSlice))];
        Flags = [.. p.Flags.Select(f => new InspectorFlagViewModel(f))];
        string why = query.Explain(row, context);
        List<QueryTerm> unknown = query.UnknownTerms(row, context).ToList();
        Matched = unknown.Count > 0
            ? $"Can't tell yet: {string.Join(", ", unknown)} needs an analysis."
            : why.Length > 0 ? $"Matched: {why}." : "";
    }

    public InboxRow Row { get; }

    public string Title => Row.Title;

    /// <summary>"contoso/shop#42 · priya-n", or the clone path and base.</summary>
    public string Header => Row.Local is { } local
        ? $"{local.Ref.ClonePath} · {(local.Ref.WorkingTree ? "working tree" : local.Ref.HeadRef)} → {(local.Ref.BaseRef.Length > 0 ? local.Ref.BaseRef : "default branch")}"
        : $"{Row.Reference} · {Row.Author}";

    public bool IsAnalysed => Row.Analysed;

    public bool IsStale => Row.Progress is { Analysed: true, OutOfDate: true };

    /// <summary>The plain verdict first: "3,879 of 19,820 lines need reading."</summary>
    public string Verdict => Row.Analysed
        ? string.Create(CultureInfo.InvariantCulture, $"{Row.Progress.ToReadLines:N0} of {Row.Progress.ChangedLines:N0} lines need reading.")
        : string.Create(CultureInfo.InvariantCulture, $"Not analysed yet: {Row.ChangedLines:N0} changed lines.");

    public string VerdictDetail => Row.Analysed
        ? (Row.Progress.MechanicalLines + Row.Progress.BoilerplateLines > 0 ? "The rest is proved mechanical or summarised as boilerplate." : "Nothing could be folded.")
        : "Open it to fold and slice it; the figures here fill in after.";

    public static string StaleNote => "New commits since the analysis: the figures are out of date until it is opened again.";

    public double ToRead => Row.Progress.ToReadLines;

    public double Boilerplate => Row.Progress.BoilerplateLines;

    public double Mechanical => Row.Progress.MechanicalLines;

    public bool HasSplit => Row.Analysed && Row.Progress.ChangedLines > 0;

    public string ToReadLabel => Row.Progress.ToReadLines.ToString("N0", CultureInfo.InvariantCulture);

    public string BoilerplateLabel => Row.Progress.BoilerplateLines.ToString("N0", CultureInfo.InvariantCulture);

    public string MechanicalLabel => Row.Progress.MechanicalLines.ToString("N0", CultureInfo.InvariantCulture);

    public IReadOnlyList<InspectorSliceViewModel> Slices { get; }

    public bool HasSlices => Slices.Count > 0;

    public string SlicesTitle => string.Create(CultureInfo.InvariantCulture, $"Slices · {Slices.Count}{(Slices.Count(x => x.IsReviewed) is > 0 and var done ? $" · {done} reviewed" : "")}");

    public IReadOnlyList<InspectorFlagViewModel> Flags { get; }

    public bool HasFlags => Flags.Count > 0;

    public string FlagsTitle => string.Create(CultureInfo.InvariantCulture, $"Red flags · {Flags.Count}");

    public bool ShowNoFlags => Row.Analysed && Flags.Count == 0;

    public string ChecksLabel => Row.Checks switch
    {
        InboxCheckState.Failure => "✕ Checks failing",
        InboxCheckState.Pending => "● Checks running",
        InboxCheckState.Success => "✓ Checks passed",
        _ => Row.Local is null ? "No checks" : "",
    };

    public string ChecksTone => Row.Checks switch
    {
        InboxCheckState.Failure => "crit",
        InboxCheckState.Pending => "warn",
        InboxCheckState.Success => "ok",
        _ => "",
    };

    public string ReviewLabel => Row.Review switch
    {
        InboxReviewState.Awaiting => Row.Source == InboxRowSource.Requested ? "Your review is requested" : "Awaiting review",
        InboxReviewState.Approved => "Approved",
        InboxReviewState.ChangesRequested => "Changes requested",
        InboxReviewState.None => "No review required",
        _ => "Local branch: read-only, nothing is posted",
    };

    public string ReviewTone => Row.Review switch
    {
        InboxReviewState.Approved => "ok",
        InboxReviewState.ChangesRequested => "crit",
        _ => "",
    };

    public string Matched { get; }

    public bool HasMatched => Matched.Length > 0;

    public string Url => Row.Url;

    public bool HasUrl => Row.Url.Length > 0;

    public bool CanOpenAtSlice => Slices.Count > 0;
}
