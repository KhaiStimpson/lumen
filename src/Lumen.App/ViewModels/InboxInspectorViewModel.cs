using System.Globalization;
using Lumen.Contracts;

namespace Lumen.App.ViewModels;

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
