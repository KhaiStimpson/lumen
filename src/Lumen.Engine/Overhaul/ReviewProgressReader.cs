using System.Text.Json;
using Lumen.Contracts;
using Lumen.Domain;

namespace Lumen.Engine.Overhaul;

/// <summary>What the last analysis of a target left behind, written after each analysis and read by the inbox.</summary>
public sealed record AnalysisSummary(string Head, int ChangedLines, int OpenLines, IReadOnlyList<IReadOnlyList<string>> SliceUnits, IReadOnlyDictionary<string, string> Fingerprints)
{
    /// <summary>Changed lines folded as proven mechanical. Absent in summaries written before the inbox workbench.</summary>
    public int MechanicalLines { get; init; }

    /// <summary>Changed lines summarised as boilerplate.</summary>
    public int BoilerplateLines { get; init; }

    /// <summary>The slices in reading order, mechanical-only left out.</summary>
    public IReadOnlyList<SummarySlice> Slices { get; init; } = [];

    public IReadOnlyList<SummaryFlag> Flags { get; init; } = [];

    /// <summary>Every changed path, for the inbox's touches: filter.</summary>
    public IReadOnlyList<string> Paths { get; init; } = [];
}

/// <summary>One slice as the inbox shows it: its units decide whether it counts as reviewed.</summary>
public sealed record SummarySlice(string Id, string Title, Domain.SliceKind Kind, int OpenLines, int Files, IReadOnlyList<string> Units);

public sealed record SummaryFlag(Domain.FlagKind Kind, string Message, string Path, int Line);

/// <summary>Turns a stored <see cref="AnalysisSummary"/> and the target's marks into the inbox's progress figures.</summary>
public sealed class ReviewProgressReader(IReviewStore cache, IReviewMarkStore marks)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public static string Key(ReviewTarget target) => $"summary:{target.Key}";

    public Task SaveAsync(ReviewTarget target, AnalysisSummary summary, CancellationToken ct) =>
        cache.SetCacheAsync(Key(target), JsonSerializer.Serialize(summary, Json), ct);

    /// <param name="currentHead">The head GitHub reports now (null when unknown, e.g. a local working tree).</param>
    /// <param name="changedLines">Added plus removed lines GitHub reports now.</param>
    public async Task<ReviewProgress> ReadAsync(ReviewTarget target, string? currentHead, int changedLines, CancellationToken ct)
    {
        ReviewProgress progress = new ReviewProgress { ChangedLines = changedLines };
        if (await cache.GetCacheAsync(Key(target), ct).ConfigureAwait(false) is not { } json
            || JsonSerializer.Deserialize<AnalysisSummary>(json, Json) is not { } summary)
        {
            return progress;
        }

        progress.Analysed = true;
        progress.AnalysedHead = summary.Head;
        progress.ToReadLines = summary.OpenLines;
        progress.ChangedLines = changedLines > 0 ? changedLines : summary.ChangedLines;
        progress.OutOfDate = currentHead is { Length: > 0 } head && !string.Equals(head, summary.Head, StringComparison.OrdinalIgnoreCase);
        Dictionary<string, string> marked = (await marks.GetMarksAsync(target, ct).ConfigureAwait(false)).ToDictionary(m => m.Unit, m => m.Fingerprint, StringComparer.Ordinal);
        bool Reviewed(IReadOnlyList<string> units) => units.Count > 0
            && units.All(u => marked.TryGetValue(u, out string? fp) && summary.Fingerprints.TryGetValue(u, out string? now) && fp == now);
        progress.SlicesTotal = summary.SliceUnits.Count;
        progress.SlicesReviewed = summary.SliceUnits.Count(Reviewed);
        progress.MechanicalLines = summary.MechanicalLines;
        progress.BoilerplateLines = summary.BoilerplateLines;
        progress.Slices.AddRange((summary.Slices ?? []).Select(s => new ProgressSlice
        {
            Id = s.Id,
            Title = s.Title,
            Kind = (Contracts.SliceKind)s.Kind,
            OpenLines = s.OpenLines,
            Files = s.Files,
            Reviewed = Reviewed(s.Units ?? []),
        }));
        progress.Flags.AddRange((summary.Flags ?? []).Select(f => new ProgressFlag { Kind = (Contracts.FlagKind)f.Kind, Message = f.Message, Path = f.Path, Line = f.Line }));
        progress.Paths.AddRange(summary.Paths ?? []);
        return progress;
    }
}
