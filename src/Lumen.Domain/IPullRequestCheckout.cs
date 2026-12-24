namespace Lumen.Domain;

/// <summary>The two sides of a review: a pull request in the engine's clone, or a branch of a clone on this machine.</summary>
public interface IPullRequestCheckout
{
    /// <summary>
    /// The folder the files are in, for a clone on this machine; empty for a pull request, which is read from git and
    /// never written to disk.
    /// </summary>
    string RootPath { get; }

    string BaseSha { get; }

    string HeadSha { get; }

    string MergeBaseSha { get; }

    /// <summary>Unified diff between merge-base and head (what GitHub shows for the PR).</summary>
    Task<string> GetDiffAsync(CancellationToken cancellationToken);

    /// <summary>Reads a file at the merge-base commit; null when it did not exist.</summary>
    Task<string?> ReadBaseFileAsync(string path, CancellationToken cancellationToken);

    /// <summary>Reads a file at the head commit; null when absent.</summary>
    Task<string?> ReadHeadFileAsync(string path, CancellationToken cancellationToken);

    /// <summary>
    /// The bytes of files at head or at the merge-base, for what isn't text (an assembly a project names by hint path). A
    /// file that is absent is left out; a checkout that can't read bytes gives none.
    /// </summary>
    Task<IReadOnlyDictionary<string, byte[]>> ReadBinaryFilesAsync(IReadOnlyList<string> paths, bool fromBase, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyDictionary<string, byte[]>>(new Dictionary<string, byte[]>());

    /// <summary>
    /// Unified diff between two commits of the pull request (a commit, a range, "since last review"), optionally
    /// ignoring whitespace and limited to <paramref name="paths"/> (give a renamed file's old path too, or git can't pair
    /// the two and reports the file as added). When <paramref name="fromSha"/> is not an ancestor of
    /// <paramref name="toSha"/> (a force-push) the file contents are compared directly, which git does anyway.
    /// </summary>
    Task<string> GetRangeDiffAsync(string fromSha, string toSha, bool ignoreWhitespace, IReadOnlyList<string>? paths, CancellationToken cancellationToken) =>
        throw new NotSupportedException("This checkout can only diff the whole pull request.");

    /// <summary>True when <paramref name="ancestor"/> is reachable from <paramref name="descendant"/>.</summary>
    Task<bool> IsAncestorAsync(string ancestor, string descendant, CancellationToken cancellationToken) => Task.FromResult(true);

    /// <summary>Every file at head, repository-relative with '/' separators (the slicer's index reads the whole repository).</summary>
    Task<IReadOnlyList<string>> ListHeadFilesAsync(CancellationToken cancellationToken)
    {
        if (!Directory.Exists(RootPath))
        {
            return Task.FromResult<IReadOnlyList<string>>([]);
        }

        string root = Path.GetFullPath(RootPath);
        IReadOnlyList<string> files =
        [
            .. Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories)
                .Select(f => Path.GetRelativePath(root, f).Replace('\\', '/'))
                .Where(f => !f.StartsWith(".git/", StringComparison.Ordinal) && f != ".git"),
        ];
        return Task.FromResult(files);
    }

    /// <summary>Gets the head files this checkout doesn't hold yet, all at once, for a caller about to read them in parts.</summary>
    Task FetchHeadFilesAsync(IReadOnlyList<string> paths, CancellationToken cancellationToken) => Task.CompletedTask;

    /// <summary>Several head files at once; a file that can't be read is left out.</summary>
    async Task<IReadOnlyDictionary<string, string>> ReadHeadFilesAsync(IReadOnlyList<string> paths, CancellationToken cancellationToken)
    {
        Dictionary<string, string> texts = new(StringComparer.Ordinal);
        foreach (string path in paths)
        {
            try
            {
                if (await ReadHeadFileAsync(path, cancellationToken).ConfigureAwait(false) is { } text)
                {
                    texts[path] = text;
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
            {
            }
        }

        return texts;
    }

    /// <summary>
    /// Every file at the merge-base, repository-relative with '/' separators (the base side's code workspace reads the
    /// whole tree); null when this checkout can't list it.
    /// </summary>
    Task<IReadOnlyList<string>?> ListBaseFilesAsync(CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<string>?>(null);

    /// <summary>
    /// Several merge-base files at once; a file that can't be read (or didn't exist) is left out. The git checkouts read
    /// them all through one <c>git cat-file --batch</c>; this default reads one at a time.
    /// </summary>
    async Task<IReadOnlyDictionary<string, string>> ReadBaseFilesAsync(IReadOnlyList<string> paths, CancellationToken cancellationToken)
    {
        Dictionary<string, string> texts = new(StringComparer.Ordinal);
        foreach (string path in paths)
        {
            try
            {
                if (await ReadBaseFileAsync(path, cancellationToken).ConfigureAwait(false) is { } text)
                {
                    texts[path] = text;
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException)
            {
            }
        }

        return texts;
    }

    /// <summary>The best common ancestor of two commits; null when they share no history.</summary>
    Task<string?> MergeBaseOfAsync(string first, string second, CancellationToken cancellationToken) => Task.FromResult<string?>(null);

    /// <summary>Makes sure a commit is available locally (fetching it by SHA if needed); false if GitHub no longer has it.</summary>
    Task<bool> EnsureCommitAsync(string sha, CancellationToken cancellationToken) => Task.FromResult(true);

    /// <summary>
    /// The commits after <paramref name="fromSha"/> up to and including <paramref name="toSha"/>, oldest first, along
    /// first parents (a merge from the base branch is one step). Empty when this checkout can't list them.
    /// </summary>
    Task<IReadOnlyList<CommitHeadline>> ListCommitsAsync(string fromSha, string toSha, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<CommitHeadline>>([]);

    /// <summary>Reads a file at any commit the clone has; null when it did not exist there (or this checkout can't read it).</summary>
    Task<string?> ReadFileAtAsync(string sha, string path, CancellationToken cancellationToken) => Task.FromResult<string?>(null);
}
