using System.Collections.Concurrent;
using Lumen.Domain;

namespace Lumen.Repository;

/// <summary>
/// A pull request in the bare clone. Everything is read from git's objects: no file of the pull request is ever written
/// to disk, so nothing in it (attributes, filters, links, file names) can act on this machine.
/// </summary>
internal sealed class GitPullRequestCheckout : IPullRequestCheckout
{
    private static readonly TimeSpan FetchTimeout = TimeSpan.FromHours(1);

    private static readonly Dictionary<string, string> NoLazyFetch = new() { ["GIT_NO_LAZY_FETCH"] = "1" };

    private readonly GitRunner _git;
    private readonly string _gitDir;
    private readonly Func<CancellationToken, Task<IReadOnlyDictionary<string, string>?>> _environment;
    private readonly ConcurrentDictionary<string, Lazy<Task<Tree>>> _trees = new(StringComparer.Ordinal);
    private readonly SemaphoreSlim _fetchGate;

    /// <param name="fetchGate">The clone's own: one fetch of file contents into it at a time, whichever pull request asks.</param>
    public GitPullRequestCheckout(
        GitRunner git,
        string gitDir,
        string baseSha,
        string headSha,
        string mergeBaseSha,
        Func<CancellationToken, Task<IReadOnlyDictionary<string, string>?>> environment,
        SemaphoreSlim fetchGate)
    {
        _git = git;
        _gitDir = gitDir;
        _environment = environment;
        _fetchGate = fetchGate;
        BaseSha = baseSha;
        HeadSha = headSha;
        MergeBaseSha = mergeBaseSha;
    }

    /// <summary>Empty: a pull request has no folder of files.</summary>
    public string RootPath => "";

    public string BaseSha { get; }

    public string HeadSha { get; }

    public string MergeBaseSha { get; }

    /// <summary>Every file at head, from git's tree: what a fresh checkout would write.</summary>
    public async Task<IReadOnlyList<string>> ListHeadFilesAsync(CancellationToken cancellationToken) =>
        (await TreeAsync(HeadSha, cancellationToken).ConfigureAwait(false)).Paths;

    public async Task<string> GetDiffAsync(CancellationToken cancellationToken)
    {
        IReadOnlyDictionary<string, string>? env = await _environment(cancellationToken).ConfigureAwait(false);
        GitResult result = await _git.RunAsync(_gitDir, GitDiff.Arguments(MergeBaseSha, HeadSha), cancellationToken, env).ConfigureAwait(false);
        return result.StandardOutput;
    }

    public async Task<string> GetRangeDiffAsync(string fromSha, string toSha, bool ignoreWhitespace, IReadOnlyList<string>? paths, CancellationToken cancellationToken)
    {
        GitNames.Sha(fromSha);
        GitNames.Sha(toSha);
        IReadOnlyDictionary<string, string>? env = await _environment(cancellationToken).ConfigureAwait(false);
        GitResult result = await _git.RunAsync(_gitDir, GitDiff.Arguments(fromSha, toSha, ignoreWhitespace, paths?.Select(GitNames.Relative)), cancellationToken, env).ConfigureAwait(false);
        return result.StandardOutput;
    }

    public Task<bool> IsAncestorAsync(string ancestor, string descendant, CancellationToken cancellationToken) =>
        GitHistory.IsAncestorAsync(_git, _gitDir, ancestor, descendant, cancellationToken);

    public Task<string?> MergeBaseOfAsync(string first, string second, CancellationToken cancellationToken) =>
        GitHistory.MergeBaseAsync(_git, _gitDir, first, second, cancellationToken);

    public async Task<bool> EnsureCommitAsync(string sha, CancellationToken cancellationToken)
    {
        GitNames.Sha(sha);
        if (await HasCommitAsync(sha, cancellationToken).ConfigureAwait(false))
        {
            return true;
        }

        // A force-pushed-away head can still be fetched by SHA while GitHub keeps it (it usually does for a while).
        IReadOnlyDictionary<string, string>? env = await _environment(cancellationToken).ConfigureAwait(false);
        await _git.RunAsync(
            _gitDir,
            ["fetch", "--no-tags", "--no-write-fetch-head", "origin", $"+{sha}:refs/lumen/commits/{sha[..12]}"],
            cancellationToken,
            env,
            throwOnError: false).ConfigureAwait(false);
        return await HasCommitAsync(sha, cancellationToken).ConfigureAwait(false);
    }

    public Task<IReadOnlyList<CommitHeadline>> ListCommitsAsync(string fromSha, string toSha, CancellationToken cancellationToken) =>
        GitHistory.ListAsync(_git, _gitDir, fromSha, toSha, cancellationToken);

    public async Task<string?> ReadFileAtAsync(string sha, string path, CancellationToken cancellationToken)
    {
        GitNames.Sha(sha);
        string relative = GitNames.Relative(path);
        IReadOnlyDictionary<string, string>? env = await _environment(cancellationToken).ConfigureAwait(false);
        IReadOnlyDictionary<string, string> texts = await GitObjectReader.ReadTextAsync(_gitDir, sha, [relative], p => p, env, cancellationToken).ConfigureAwait(false);
        return texts.GetValueOrDefault(relative);
    }

    private async Task<bool> HasCommitAsync(string sha, CancellationToken cancellationToken)
    {
        GitResult result = await _git.RunAsync(
            _gitDir,
            ["cat-file", "-e", sha + "^{commit}"],
            cancellationToken,
            NoLazyFetch,
            throwOnError: false).ConfigureAwait(false);
        return result.Succeeded;
    }

    public async Task<string?> ReadBaseFileAsync(string path, CancellationToken cancellationToken)
    {
        string gitPath = GitNames.Relative(path);

        // ls-tree gives a definitive "absent" (empty output) instead of parsing git show's error text.
        GitResult listing = await _git.RunAsync(_gitDir, ["ls-tree", "-z", MergeBaseSha, "--", gitPath], cancellationToken)
            .ConfigureAwait(false);
        (string Type, string ObjectId, string Path) entry = listing.StandardOutput.Split('\0', StringSplitOptions.RemoveEmptyEntries)
            .Select(ParseTreeEntry)
            .FirstOrDefault(e => e.Path == gitPath);
        if (entry.Type != "blob")
        {
            return null;
        }

        IReadOnlyDictionary<string, string>? env = await _environment(cancellationToken).ConfigureAwait(false);
        GitResult blob = await _git.RunAsync(_gitDir, ["cat-file", "blob", entry.ObjectId], cancellationToken, env).ConfigureAwait(false);
        return blob.StandardOutput;
    }

    public async Task<IReadOnlyList<string>?> ListBaseFilesAsync(CancellationToken cancellationToken) =>
        (await TreeAsync(MergeBaseSha, cancellationToken).ConfigureAwait(false)).Paths;

    /// <summary>Several merge-base files through one <c>git cat-file --batch</c>.</summary>
    public Task<IReadOnlyDictionary<string, string>> ReadBaseFilesAsync(IReadOnlyList<string> paths, CancellationToken cancellationToken) =>
        ReadFilesAsync(MergeBaseSha, paths, GitObjectReader.ReadTextAsync, cancellationToken);

    /// <summary>
    /// Several head files through one <c>git cat-file --batch</c>: the slicer and the code workspace read every code file
    /// in the repository.
    /// </summary>
    public Task<IReadOnlyDictionary<string, string>> ReadHeadFilesAsync(IReadOnlyList<string> paths, CancellationToken cancellationToken) =>
        ReadFilesAsync(HeadSha, paths, GitObjectReader.ReadTextAsync, cancellationToken);

    public async Task FetchHeadFilesAsync(IReadOnlyList<string> paths, CancellationToken cancellationToken)
    {
        Tree tree = await TreeAsync(HeadSha, cancellationToken).ConfigureAwait(false);
        string[] wanted = [.. paths.Select(p => tree.Blobs.GetValueOrDefault(p)).OfType<string>().Distinct(StringComparer.Ordinal)];
        if (wanted.Length == 0)
        {
            return;
        }

        await _fetchGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            const string missing = " missing";
            GitResult held = await _git.RunAsync(_gitDir, ["cat-file", "--batch-check"], cancellationToken, NoLazyFetch, throwOnError: false, standardInput: string.Join('\n', wanted) + "\n").ConfigureAwait(false);
            string[] lacking = [.. held.StandardOutput.Split('\n').Select(l => l.TrimEnd('\r')).Where(l => l.EndsWith(missing, StringComparison.Ordinal)).Select(l => l[..^missing.Length])];
            if (lacking.Length > 0)
            {
                IReadOnlyDictionary<string, string>? env = await _environment(cancellationToken).ConfigureAwait(false);
                await FetchContentsAsync(lacking, env, cancellationToken).ConfigureAwait(false);
            }
        }
        finally
        {
            _fetchGate.Release();
        }
    }

    public async Task<string?> ReadHeadFileAsync(string path, CancellationToken cancellationToken)
    {
        string relative = HeadPath(path);
        IReadOnlyDictionary<string, string>? env = await _environment(cancellationToken).ConfigureAwait(false);
        IReadOnlyDictionary<string, string> texts = await GitObjectReader.ReadTextAsync(_gitDir, HeadSha, [relative], p => p, env, cancellationToken).ConfigureAwait(false);
        return texts.GetValueOrDefault(relative);
    }

    public Task<IReadOnlyDictionary<string, byte[]>> ReadBinaryFilesAsync(IReadOnlyList<string> paths, bool fromBase, CancellationToken cancellationToken) =>
        ReadFilesAsync(fromBase ? MergeBaseSha : HeadSha, paths, GitObjectReader.ReadBytesAsync, cancellationToken);

    /// <summary>One of <see cref="GitObjectReader"/>'s two ways to read files.</summary>
    private delegate Task<IReadOnlyDictionary<string, T>> BlobReader<T>(
        string workingDirectory,
        string commit,
        IReadOnlyList<string> paths,
        Func<string, string> relative,
        IReadOnlyDictionary<string, string>? environment,
        CancellationToken cancellationToken,
        ICollection<string>? absent = null);

    /// <summary>
    /// A commit's files from the clone. The clone is blobless, so it holds a file's contents only once something asked
    /// for them: the ones it lacks are fetched together, in one round trip, rather than one at a time as git would.
    /// </summary>
    private async Task<IReadOnlyDictionary<string, T>> ReadFilesAsync<T>(string commit, IReadOnlyList<string> paths, BlobReader<T> read, CancellationToken cancellationToken)
    {
        List<string> absent = new();
        IReadOnlyDictionary<string, T> held = await read(_gitDir, commit, paths, GitNames.Relative, NoLazyFetch, cancellationToken, absent).ConfigureAwait(false);
        if (absent.Count == 0)
        {
            return held;
        }

        // "Absent" is also what git says of a path the commit doesn't have: only the commit's own files are fetched.
        Tree tree = await TreeAsync(commit, cancellationToken).ConfigureAwait(false);
        List<string> lacking = absent.Where(p => tree.Blobs.ContainsKey(GitNames.Relative(p))).ToList();
        if (lacking.Count == 0)
        {
            return held;
        }

        Dictionary<string, T> files = new(held, StringComparer.Ordinal);
        IReadOnlyDictionary<string, string>? env = await _environment(cancellationToken).ConfigureAwait(false);

        // One fetch at a time: symbols, slicing and triage ask for much the same files at once.
        await _fetchGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            List<string> still = new();
            foreach ((string path, T file) in await read(_gitDir, commit, lacking, GitNames.Relative, NoLazyFetch, cancellationToken, still).ConfigureAwait(false))
            {
                files[path] = file;
            }

            if (still.Count > 0)
            {
                await FetchContentsAsync([.. still.Select(p => tree.Blobs[GitNames.Relative(p)]).Distinct(StringComparer.Ordinal)], env, cancellationToken).ConfigureAwait(false);

                // Whatever the fetch didn't bring (an old git, a server that refuses) git fetches as it is read.
                foreach ((string path, T file) in await read(_gitDir, commit, still, GitNames.Relative, env, cancellationToken).ConfigureAwait(false))
                {
                    files[path] = file;
                }
            }
        }
        finally
        {
            _fetchGate.Release();
        }

        return files;
    }

    /// <summary>Fetches file contents by object id, as git does for a file a blobless clone lacks, but all of them at once.</summary>
    private Task<GitResult> FetchContentsAsync(IReadOnlyList<string> objectIds, IReadOnlyDictionary<string, string>? env, CancellationToken cancellationToken) =>
        _git.RunAsync(
            _gitDir,
            [
                "-c", "fetch.negotiationAlgorithm=noop", "fetch", "origin", "--no-tags", "--no-write-fetch-head",
                "--recurse-submodules=no", "--filter=blob:none", "--stdin",
            ],
            cancellationToken,
            env,
            FetchTimeout,
            throwOnError: false,
            standardInput: string.Join('\n', objectIds) + "\n");

    /// <summary>A commit's files and the object each holds, listed once.</summary>
    private async Task<Tree> TreeAsync(string commit, CancellationToken cancellationToken)
    {
        Task<Tree> listing = _trees.GetOrAdd(commit, c => new Lazy<Task<Tree>>(() => ListTreeAsync(c))).Value;
        try
        {
            return await listing.WaitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch when (listing.IsFaulted)
        {
            _trees.TryRemove(commit, out _);
            throw;
        }
    }

    private async Task<Tree> ListTreeAsync(string commit)
    {
        GitResult listing = await _git.RunAsync(_gitDir, ["ls-tree", "-r", "-z", commit], CancellationToken.None).ConfigureAwait(false);
        List<string> paths = new();
        Dictionary<string, string> blobs = new(StringComparer.Ordinal);
        foreach ((string Type, string ObjectId, string Path) entry in listing.StandardOutput.Split('\0', StringSplitOptions.RemoveEmptyEntries).Select(ParseTreeEntry))
        {
            if (entry.Type == "blob")
            {
                paths.Add(entry.Path);
                blobs[entry.Path] = entry.ObjectId;
            }
        }

        return new Tree(paths, blobs);
    }

    /// <summary>A head path as git names it. Git metadata is never a file of the pull request.</summary>
    private static string HeadPath(string path)
    {
        string relative = GitNames.Relative(path);
        if (relative.Equals(".git", StringComparison.OrdinalIgnoreCase) || relative.StartsWith(".git/", StringComparison.OrdinalIgnoreCase))
        {
            throw new ArgumentException($"Path '{path}' refers to git metadata.", nameof(path));
        }

        return relative;
    }

    private static (string Type, string ObjectId, string Path) ParseTreeEntry(string line)
    {
        int tab = line.IndexOf('\t', StringComparison.Ordinal);
        if (tab < 0)
        {
            return default;
        }

        string[] meta = line[..tab].Split(' ');
        return meta.Length == 3 ? (meta[1], meta[2], line[(tab + 1)..]) : default;
    }

    private sealed record Tree(IReadOnlyList<string> Paths, IReadOnlyDictionary<string, string> Blobs);
}
