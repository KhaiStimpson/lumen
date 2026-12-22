namespace Lumen.Domain;

public sealed record ChangedFile(
    string Path,
    string? OldPath,
    FileChangeKind Kind,
    int Additions,
    int Deletions,
    bool IsBinary,
    MechanicalClassification Mechanical,
    IReadOnlyList<DiffHunk> Hunks)
{
    /// <summary>Git's similarity index (0–100) for a rename; null for anything else.</summary>
    public int? Similarity { get; init; }

    /// <summary>The git id of the file's contents at head: all there is to tell two versions of a binary file apart.</summary>
    public string? HeadBlob { get; init; }

    /// <summary>Head-side line numbers that appear in the diff (added or context); comments may only anchor here.</summary>
    public bool ContainsNewLine(int line) =>
        Hunks.Any(h => h.Lines.Any(l => l.NewNumber == line));

    /// <summary>Base-side line numbers that appear in the diff (removed or context); left-side comments anchor here.</summary>
    public bool ContainsOldLine(int line) =>
        Hunks.Any(h => h.Lines.Any(l => l.OldNumber == line));

    /// <summary>Head-side line numbers that were added or modified by this change.</summary>
    public IEnumerable<int> AddedLines() =>
        Hunks.SelectMany(h => h.Lines).Where(l => l.Kind == DiffLineKind.Added).Select(l => l.NewNumber!.Value);
}
