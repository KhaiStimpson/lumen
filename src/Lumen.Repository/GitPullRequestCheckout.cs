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

    private readonly GitRunner git;
    private readonly string gitDir;
    private readonly Func<CancellationToken, Task<IReadOnlyDictionary<string, string>?>> environment;
    private readonly ConcurrentDictionary<string, Lazy<Task<Tree>>> trees = new(StringComparer.Ordinal);
    private readonly SemaphoreSlim fetchGate;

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
        this.git = git;
        this.gitDir = gitDir;
        this.environment = environment;
        this.fetchGate = fetchGate;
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
        IReadOnlyDictionary<string, string>? env = await environment(cancellationToken).ConfigureAwait(false);
        GitResult result = await git.RunAsync(
            gitDir,
            [
                "diff", "--no-color", "--no-ext-diff", "--no-textconv", "--no-relative",
                "--src-prefix=a/", "--dst-prefix=b/", "-M", "-U3", MergeBaseSha, HeadSha, "--",
            ],
            cancellationToken,
            env).ConfigureAwait(false);
        return result.StandardOutput;
    }

    public async Task<string> GetRangeDiffAsync(string fromSha, string toSha, bool ignoreWhitespace, IReadOnlyList<string>? paths, CancellationToken cancellationToken)
    {
        ValidateSha(fromSha);
        ValidateSha(toSha);
        IReadOnlyDictionary<string, string>? env = await environment(cancellationToken).ConfigureAwait(false);
        List<string> args =
        [
            "diff", "--no-color", "--no-ext-diff", "--no-textconv", "--no-relative",
            "--src-prefix=a/", "--dst-prefix=b/", "-M", "-U3",
        ];
        if (ignoreWhitespace)
        {
            args.Add("-w");
        }

        args.AddRange([fromSha, toSha, "--"]);
        if (paths is not null)
        {
            args.AddRange(paths.Select(NormalizeRelative));
        }

        GitResult result = await git.RunAsync(gitDir, args, cancellationToken, env).ConfigureAwait(false);
        return result.StandardOutput;
    }

    public async Task<bool> IsAncestorAsync(string ancestor, string descendant, CancellationToken cancellationToken)
    {
        ValidateSha(ancestor);
        ValidateSha(descendant);
        GitResult result = await git.RunAsync(gitDir, ["merge-base", "--is-ancestor", ancestor, descendant], cancellationToken, throwOnError: false)
            .ConfigureAwait(false);
        return result.Succeeded;
    }

    public async Task<string?> MergeBaseOfAsync(string first, string second, CancellationToken cancellationToken)
    {
        ValidateSha(first);
        ValidateSha(second);
        GitResult result = await git.RunAsync(gitDir, ["merge-base", first, second], cancellationToken, throwOnError: false).ConfigureAwait(false);
        return result.Succeeded && result.StandardOutput.Trim() is { Length: > 0 } sha ? sha : null;
    }

    public async Task<bool> EnsureCommitAsync(string sha, CancellationToken cancellationToken)
    {
        ValidateSha(sha);
        if (await HasCommitAsync(sha, cancellationToken).ConfigureAwait(false))
        {
            return true;
        }

        // A force-pushed-away head can still be fetched by SHA while GitHub keeps it (it usually does for a while).
        IReadOnlyDictionary<string, string>? env = await environment(cancellationToken).ConfigureAwait(false);
        await git.RunAsync(
            gitDir,
            ["fetch", "--no-tags", "--no-write-fetch-head", "origin", $"+{sha}:refs/lumen/commits/{sha[..12]}"],
            cancellationToken,
            env,
            throwOnError: false).ConfigureAwait(false);
        return await HasCommitAsync(sha, cancellationToken).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<CommitHeadline>> ListCommitsAsync(string fromSha, string toSha, CancellationToken cancellationToken)
    {
        ValidateSha(fromSha);
        ValidateSha(toSha);
        GitResult result = await git.RunAsync(
            gitDir,
            ["log", "--first-parent", "--reverse", "--format=%H%x1f%s", $"{fromSha}..{toSha}", "--"],
            cancellationToken).ConfigureAwait(false);
        return ParseCommitHeadlines(result.StandardOutput);
    }

    internal static IReadOnlyList<CommitHeadline> ParseCommitHeadlines(string log) =>
    [
        .. log.Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Select(line => line.TrimEnd('\r').Split('\x1f', 2))
            .Where(parts => parts.Length == 2)
            .Select(parts => new CommitHeadline(parts[0], parts[1])),
    ];

    public async Task<string?> ReadFileAtAsync(string sha, string path, CancellationToken cancellationToken)
    {
        ValidateSha(sha);
        string relative = NormalizeRelative(path);
        IReadOnlyDictionary<string, string>? env = await environment(cancellationToken).ConfigureAwait(false);
        IReadOnlyDictionary<string, string> texts = await GitObjectReader.ReadAsync(gitDir, sha, [relative], p => p, env, cancellationToken).ConfigureAwait(false);
        return texts.GetValueOrDefault(relative);
    }

    private async Task<bool> HasCommitAsync(string sha, CancellationToken cancellationToken)
    {
        GitResult result = await git.RunAsync(
            gitDir,
            ["cat-file", "-e", sha + "^{commit}"],
            cancellationToken,
            NoLazyFetch,
            throwOnError: false).ConfigureAwait(false);
        return result.Succeeded;
    }

    private static void ValidateSha(string sha)
    {
        if (sha is not { Length: 40 or 64 } || !sha.All(char.IsAsciiHexDigit))
        {
            throw new ArgumentException($"'{sha}' is not a full commit SHA.", nameof(sha));
        }
    }

    public async Task<string?> ReadBaseFileAsync(string path, CancellationToken cancellationToken)
    {
        string gitPath = NormalizeRelative(path);

        // ls-tree gives a definitive "absent" (empty output) instead of parsing git show's error text.
        GitResult listing = await git.RunAsync(gitDir, ["ls-tree", "-z", MergeBaseSha, "--", gitPath], cancellationToken)
            .ConfigureAwait(false);
        (string Type, string ObjectId, string Path) entry = listing.StandardOutput.Split('\0', StringSplitOptions.RemoveEmptyEntries)
            .Select(ParseTreeEntry)
            .FirstOrDefault(e => e.Path == gitPath);
        if (entry.Type != "blob")
        {
            return null;
        }

        IReadOnlyDictionary<string, string>? env = await environment(cancellationToken).ConfigureAwait(false);
        GitResult blob = await git.RunAsync(gitDir, ["cat-file", "blob", entry.ObjectId], cancellationToken, env).ConfigureAwait(false);
        return blob.StandardOutput;
    }

    public async Task<IReadOnlyList<string>?> ListBaseFilesAsync(CancellationToken cancellationToken) =>
        (await TreeAsync(MergeBaseSha, cancellationToken).ConfigureAwait(false)).Paths;

    /// <summary>Several merge-base files through one <c>git cat-file --batch</c>.</summary>
    public Task<IReadOnlyDictionary<string, string>> ReadBaseFilesAsync(IReadOnlyList<string> paths, CancellationToken cancellationToken) =>
        ReadFilesAsync(MergeBaseSha, paths, GitObjectReader.Text, cancellationToken);

    /// <summary>
    /// Several head files through one <c>git cat-file --batch</c>: the slicer and the code workspace read every code file
    /// in the repository.
    /// </summary>
    public Task<IReadOnlyDictionary<string, string>> ReadHeadFilesAsync(IReadOnlyList<string> paths, CancellationToken cancellationToken) =>
        ReadFilesAsync(HeadSha, paths, GitObjectReader.Text, cancellationToken);

    public async Task<string?> ReadHeadFileAsync(string path, CancellationToken cancellationToken)
    {
        string relative = HeadPath(path);
        IReadOnlyDictionary<string, string>? env = await environment(cancellationToken).ConfigureAwait(false);
        IReadOnlyDictionary<string, string> texts = await GitObjectReader.ReadAsync(gitDir, HeadSha, [relative], p => p, env, cancellationToken).ConfigureAwait(false);
        return texts.GetValueOrDefault(relative);
    }

    public Task<IReadOnlyDictionary<string, byte[]>> ReadBinaryFilesAsync(IReadOnlyList<string> paths, bool fromBase, CancellationToken cancellationToken) =>
        ReadFilesAsync(fromBase ? MergeBaseSha : HeadSha, paths, bytes => bytes, cancellationToken);

    /// <summary>
    /// A commit's files from the clone. The clone is blobless, so it holds a file's contents only once something asked
    /// for them: the ones it lacks are fetched together, in one round trip, rather than one at a time as git would.
    /// </summary>
    private async Task<IReadOnlyDictionary<string, T>> ReadFilesAsync<T>(string commit, IReadOnlyList<string> paths, Func<byte[], T> decode, CancellationToken cancellationToken)
    {
        List<string> absent = new List<string>();
        IReadOnlyDictionary<string, T> held = await GitObjectReader.ReadAsync(gitDir, commit, paths, NormalizeRelative, NoLazyFetch, decode, cancellationToken, absent).ConfigureAwait(false);
        if (absent.Count == 0)
        {
            return held;
        }

        // "Absent" is also what git says of a path the commit doesn't have: only the commit's own files are fetched.
        Tree tree = await TreeAsync(commit, cancellationToken).ConfigureAwait(false);
        List<string> lacking = absent.Where(p => tree.Blobs.ContainsKey(NormalizeRelative(p))).ToList();
        if (lacking.Count == 0)
        {
            return held;
        }

        Dictionary<string, T> files = new Dictionary<string, T>(held, StringComparer.Ordinal);
        IReadOnlyDictionary<string, string>? env = await environment(cancellationToken).ConfigureAwait(false);

        // One fetch at a time: symbols, slicing and triage ask for much the same files at once.
        await fetchGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            List<string> still = new List<string>();
            foreach ((string path, T file) in await GitObjectReader.ReadAsync(gitDir, commit, lacking, NormalizeRelative, NoLazyFetch, decode, cancellationToken, still).ConfigureAwait(false))
            {
                files[path] = file;
            }

            if (still.Count > 0)
            {
                await FetchContentsAsync([.. still.Select(p => tree.Blobs[NormalizeRelative(p)]).Distinct(StringComparer.Ordinal)], env, cancellationToken).ConfigureAwait(false);

                // Whatever the fetch didn't bring (an old git, a server that refuses) git fetches as it is read.
                foreach ((string path, T file) in await GitObjectReader.ReadAsync(gitDir, commit, still, NormalizeRelative, env, decode, cancellationToken).ConfigureAwait(false))
                {
                    files[path] = file;
                }
            }
        }
        finally
        {
            fetchGate.Release();
        }

        return files;
    }

    /// <summary>Fetches file contents by object id, as git does for a file a blobless clone lacks, but all of them at once.</summary>
    private Task<GitResult> FetchContentsAsync(IReadOnlyList<string> objectIds, IReadOnlyDictionary<string, string>? env, CancellationToken cancellationToken) =>
        git.RunAsync(
            gitDir,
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
        Task<Tree> listing = trees.GetOrAdd(commit, c => new Lazy<Task<Tree>>(() => ListTreeAsync(c))).Value;
        try
        {
            return await listing.WaitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch when (listing.IsFaulted)
        {
            trees.TryRemove(commit, out _);
            throw;
        }
    }

    private async Task<Tree> ListTreeAsync(string commit)
    {
        GitResult listing = await git.RunAsync(gitDir, ["ls-tree", "-r", "-z", commit], CancellationToken.None).ConfigureAwait(false);
        List<string> paths = new List<string>();
        Dictionary<string, string> blobs = new Dictionary<string, string>(StringComparer.Ordinal);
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
        string relative = NormalizeRelative(path);
        if (relative.Equals(".git", StringComparison.OrdinalIgnoreCase) || relative.StartsWith(".git/", StringComparison.OrdinalIgnoreCase))
        {
            throw new ArgumentException($"Path '{path}' refers to git metadata.", nameof(path));
        }

        return relative;
    }

    private static string NormalizeRelative(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        string normalized = path.Replace('\\', '/');
        if (normalized.StartsWith('/') || Path.IsPathRooted(path) || normalized.Contains('\0', StringComparison.Ordinal))
        {
            throw new ArgumentException($"Path '{path}' must be relative to the repository root.", nameof(path));
        }

        string[] segments = normalized.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (segments.Any(s => s is "." or ".."))
        {
            throw new ArgumentException($"Path '{path}' must not contain '.' or '..' segments.", nameof(path));
        }

        return string.Join('/', segments);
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
