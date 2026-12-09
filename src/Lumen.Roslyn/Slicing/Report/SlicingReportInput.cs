using Lumen.Domain;

namespace Lumen.Roslyn.Slicing.Report;

/// <summary>Everything a report is built from: the head's link graph, the change, and the slicer's result.</summary>
public sealed record SlicingReportInput(LinkGraph Graph, IReadOnlyList<ChangedFileFacts> Facts, SliceResult Result)
{
    public SlicerOptions Options { get; init; } = new();

    /// <summary>PullRequest or LocalBranch.</summary>
    public string Target { get; init; } = "LocalBranch";

    public SliceRunTimes Times { get; init; } = new();

    /// <summary>The views' text at head, for counting <c>@section Scripts</c>; optional (only counts are kept).</summary>
    public IReadOnlyDictionary<string, string>? ViewTexts { get; init; }

    /// <summary>A feature slice with more files than this is counted as oversize.</summary>
    public int OversizeFiles { get; init; } = 15;

    /// <summary>Symbol resolution figures for the head's code workspace; null when there are none.</summary>
    public Symbols.ResolutionSurvey? Symbols { get; init; }

    /// <summary>Ready, NotAvailable or NotLoaded (see <see cref="ReportSymbols.Status"/>).</summary>
    public string SymbolsStatus { get; init; } = "NotLoaded";
}
