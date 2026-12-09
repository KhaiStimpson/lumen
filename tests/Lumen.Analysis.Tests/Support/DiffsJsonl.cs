using System.Text.Json;
using Lumen.Domain;

namespace Lumen.Analysis.Tests.Support;

/// <summary>Reads the recorded <c>diffs.jsonl</c> replay format (one JSON file per line, proto-JSON diff lines) into changed files.</summary>
internal static class DiffsJsonl
{
    public static IReadOnlyList<ChangedFile> Load(string path)
    {
        List<ChangedFile> files = new List<ChangedFile>();
        foreach (string line in File.ReadLines(path).Where(l => !string.IsNullOrWhiteSpace(l)))
        {
            using JsonDocument doc = JsonDocument.Parse(line);
            string filePath = doc.RootElement.GetProperty("path").GetString()!;
            List<DiffHunk> hunks = doc.RootElement.GetProperty("hunks").EnumerateArray().Select(ParseHunk).ToList();
            int additions = hunks.Sum(h => h.Lines.Count(l => l.Kind == DiffLineKind.Added));
            int deletions = hunks.Sum(h => h.Lines.Count(l => l.Kind == DiffLineKind.Removed));
            bool isNew = hunks.Count > 0 && hunks.All(h => h.OldCount == 0);
            files.Add(new ChangedFile(
                filePath,
                null,
                isNew ? FileChangeKind.Added : FileChangeKind.Modified,
                additions,
                deletions,
                false,
                MechanicalClassifier.Classify(filePath, hunks),
                hunks));
        }

        return files.OrderBy(f => f.Path, StringComparer.Ordinal).ToList();
    }

    private static DiffHunk ParseHunk(JsonElement h) => new(
        Int(h, "oldStart"),
        Int(h, "oldCount"),
        Int(h, "newStart"),
        Int(h, "newCount"),
        h.TryGetProperty("header", out JsonElement header) ? header.GetString() ?? "" : "",
        h.GetProperty("lines").EnumerateArray().Select(ParseLine).ToList());

    private static DiffLine ParseLine(JsonElement l)
    {
        string? kind = l.TryGetProperty("kind", out JsonElement k) ? k.GetString() : null;
        DiffLineKind diffKind = kind switch
        {
            "DIFF_LINE_KIND_ADDED" => DiffLineKind.Added,
            "DIFF_LINE_KIND_REMOVED" => DiffLineKind.Removed,
            _ => DiffLineKind.Context,
        };
        return new DiffLine(
            diffKind,
            l.TryGetProperty("oldNumber", out JsonElement o) ? o.GetInt32() : null,
            l.TryGetProperty("newNumber", out JsonElement n) ? n.GetInt32() : null,
            l.TryGetProperty("text", out JsonElement t) ? t.GetString() ?? "" : "");
    }

    private static int Int(JsonElement e, string name) => e.TryGetProperty(name, out JsonElement v) ? v.GetInt32() : 0;
}
