using System.Diagnostics.CodeAnalysis;
using Lumen.Contracts;

namespace Lumen.App.ViewModels;

/// <summary>
/// What a review keeps of the files the reader has opened. A big change has a thousand files and more, and a file's
/// symbols take many times the room of its text, so only the files read last stay; an older one is asked for again when
/// it is opened, as it was the first time.
/// </summary>
public sealed partial class PullRequestViewModel
{
    private const long KeptDiffLines = 100_000;
    private const long KeptHeadCharacters = 8_000_000;
    private const long KeptSymbolSpans = 200_000;

    private RecentCache<DiffKey, FileDiff> _diffCache = null!;

    /// <summary>Since my last look: the engine's own comparison per file, which no later request would give again.</summary>
    private readonly Dictionary<DiffKey, FileDiff> _sinceDiffs = [];

    // Head-side file text for the full-file view; null when the file has none (deleted) or couldn't be loaded.
    private RecentCache<string, string?> _headCache = null!;

    private RecentCache<(string Path, CodeSide Side), FileSymbols> _symbolCache = null!;

    private void InitialiseCaches()
    {
        _diffCache = new RecentCache<DiffKey, FileDiff>(KeptDiffLines, diff => diff.Hunks.Sum(h => (long)h.Lines.Count + 1), key => IsDiffNeeded(key.Path));
        _headCache = new RecentCache<string, string?>(KeptHeadCharacters, text => text?.Length ?? 0, path => path == SelectedFile?.Path);
        _symbolCache = new RecentCache<(string Path, CodeSide Side), FileSymbols>(
            KeptSymbolSpans, s => s.Classifications.Count + s.Navigable.Count + s.Outline.Count + s.Folds.Count, _ => false);
    }

    /// <summary>
    /// Read without asking the engine: the file on screen, and any file with a thread, a comment or the Dossier on it,
    /// whose quotes and suggestions come from its lines.
    /// </summary>
    private bool IsDiffNeeded(string path) =>
        path == SelectedFile?.Path
        || path == Dossier.DossierPath
        || Drafts.Any(d => d.Path == path)
        || PendingComments.Any(c => c.Path == path)
        || Threads.Any(t => t.Path == path);

    /// <summary>The file's diff in the scope on screen, if it is still here.</summary>
    private bool TryGetDiff(string path, [MaybeNullWhen(false)] out FileDiff diff)
    {
        DiffKey key = DiffKeyFor(path);
        return _sinceDiffs.TryGetValue(key, out diff) || _diffCache.TryGetValue(key, out diff);
    }

    private DiffKey DiffKeyFor(string path) => new(Scope?.Key ?? "pr", IgnoreWhitespace, path);

    private void ClearCaches()
    {
        _diffCache.Clear();
        _sinceDiffs.Clear();
        _headCache.Clear();
        _symbolCache.Clear();
    }

    private readonly record struct DiffKey(string Scope, bool IgnoreWhitespace, string Path);
}
