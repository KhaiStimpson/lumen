using System.Globalization;
using Lumen.Domain;

namespace Lumen.Triage;

public static class ChangedFiles
{
    /// <summary>Parses a unified diff into changed files, classifying mechanical ones.</summary>
    /// <param name="mechanicalPaths">The repository's own mechanical path patterns, on top of the built-in rules.</param>
    public static IReadOnlyList<ChangedFile> FromUnifiedDiff(string diff, IReadOnlyList<string>? mechanicalPaths = null) =>
    [
        .. OnePerPath(UnifiedDiffParser.Parse(diff))
            .Select(f => new ChangedFile(
                f.Path,
                f.OldPath,
                f.Kind,
                f.Additions,
                f.Deletions,
                f.IsBinary,
                MechanicalClassifier.Classify(f.Path, f.Hunks, mechanicalPaths),
                f.Hunks) { Similarity = f.Similarity, HeadBlob = f.HeadBlob })
            .OrderBy(f => f.Path, StringComparer.Ordinal),
    ];

    /// <summary>
    /// Git writes a file replaced by a symlink (or the other way round) as a deletion and an addition of the same path.
    /// Everything downstream knows a file by its path, so the two are read as one modified file.
    /// </summary>
    private static IEnumerable<UnifiedDiffParser.ParsedFile> OnePerPath(IReadOnlyList<UnifiedDiffParser.ParsedFile> files) =>
        files.GroupBy(f => f.Path, StringComparer.Ordinal).Select(same => same.Aggregate(Replaced));

    private static UnifiedDiffParser.ParsedFile Replaced(UnifiedDiffParser.ParsedFile first, UnifiedDiffParser.ParsedFile second)
    {
        (UnifiedDiffParser.ParsedFile before, UnifiedDiffParser.ParsedFile after) = first.Kind == FileChangeKind.Added ? (second, first) : (first, second);
        List<DiffHunk> hunks = [.. before.Hunks, .. after.Hunks];
        if (before.Hunks.Count > 0 && after.Hunks.Count > 0)
        {
            (int oldStart, int oldCount) = (before.Hunks[0].OldStart, hunks.Sum(h => h.OldCount));
            (int newStart, int newCount) = (after.Hunks[0].NewStart, hunks.Sum(h => h.NewCount));
            string header = string.Create(CultureInfo.InvariantCulture, $"@@ -{oldStart},{oldCount} +{newStart},{newCount} @@");
            hunks = [new DiffHunk(oldStart, oldCount, newStart, newCount, header, [.. hunks.SelectMany(h => h.Lines)])];
        }

        return new UnifiedDiffParser.ParsedFile(after.Path, before.OldPath ?? after.OldPath, FileChangeKind.Modified, before.IsBinary || after.IsBinary, hunks)
        {
            HeadBlob = after.HeadBlob,
        };
    }
}
