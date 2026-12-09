namespace Lumen.App.Diff;

/// <summary>Matches in a document, or a written reason there are none (an invalid or too slow pattern).</summary>
public sealed record SearchResult(IReadOnlyList<FindMatch> Matches, string? Error)
{
    public static readonly SearchResult Empty = new([], null);
}
