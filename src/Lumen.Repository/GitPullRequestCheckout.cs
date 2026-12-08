using Lumen.Domain;

namespace Lumen.Repository;

internal sealed class GitPullRequestCheckout : IPullRequestCheckout
{
    private static readonly StringComparison PathComparison =
        OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

    private readonly GitRunner git;
    private readonly string gitDir;
    private readonly Func<CancellationToken, Task<IReadOnlyDictionary<string, string>?>> environment;
    private readonly Task workingTree;

    public GitPullRequestCheckout(
        GitRunner git,
        string gitDir,
        string rootPath,
        string baseSha,
        string headSha,
        string mergeBaseSha,
        Func<CancellationToken, Task<IReadOnlyDictionary<string, string>?>> environment,
        Task? workingTree = null)
    {
        this.git = git;
        this.gitDir = gitDir;
        this.environment = environment;
        this.workingTree = workingTree ?? Task.CompletedTask;
        RootPath = Path.GetFullPath(rootPath);
        BaseSha = baseSha;
        HeadSha = headSha;
        MergeBaseSha = mergeBaseSha;
    }

    public string RootPath { get; }

    public string BaseSha { get; }

    public string HeadSha { get; }

    public string MergeBaseSha { get; }

    public Task WhenWorkingTreeReadyAsync(CancellationToken cancellationToken) => workingTree.WaitAsync(cancellationToken);

    /// <summary>Every file at head, from git's tree (no working tree needed): what a fresh checkout would write.</summary>
    public async Task<IReadOnlyList<string>> ListHeadFilesAsync(CancellationToken cancellationToken)
    {
        var listing = await git.RunAsync(gitDir, ["ls-tree", "-r", "-z", HeadSha], cancellationToken).ConfigureAwait(false);
        return
        [
            .. listing.StandardOutput.Split('\0', StringSplitOptions.RemoveEmptyEntries)
                .Select(ParseTreeEntry)
                .Where(e => e.Type == "blob")
                .Select(e => e.Path),
        ];
    }

    public async Task<string> GetDiffAsync(CancellationToken cancellationToken)
    {
        var env = await environment(cancellationToken).ConfigureAwait(false);
        var result = await git.RunAsync(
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
        var env = await environment(cancellationToken).ConfigureAwait(false);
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

        var result = await git.RunAsync(gitDir, args, cancellationToken, env).ConfigureAwait(false);
        return result.StandardOutput;
    }

    public async Task<bool> IsAncestorAsync(string ancestor, string descendant, CancellationToken cancellationToken)
    {
        ValidateSha(ancestor);
        ValidateSha(descendant);
        var result = await git.RunAsync(gitDir, ["merge-base", "--is-ancestor", ancestor, descendant], cancellationToken, throwOnError: false)
            .ConfigureAwait(false);
        return result.Succeeded;
    }

    public async Task<string?> MergeBaseOfAsync(string first, string second, CancellationToken cancellationToken)
    {
        ValidateSha(first);
        ValidateSha(second);
        var result = await git.RunAsync(gitDir, ["merge-base", first, second], cancellationToken, throwOnError: false).ConfigureAwait(false);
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
        var env = await environment(cancellationToken).ConfigureAwait(false);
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
        var result = await git.RunAsync(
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
        var relative = NormalizeRelative(path);
        var env = await environment(cancellationToken).ConfigureAwait(false);
        var texts = await GitObjectReader.ReadAsync(gitDir, sha, [relative], p => p, env, cancellationToken).ConfigureAwait(false);
        return texts.GetValueOrDefault(relative);
    }

    private async Task<bool> HasCommitAsync(string sha, CancellationToken cancellationToken)
    {
        var result = await git.RunAsync(
            gitDir,
            ["cat-file", "-e", sha + "^{commit}"],
            cancellationToken,
            new Dictionary<string, string> { ["GIT_NO_LAZY_FETCH"] = "1" },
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
        var gitPath = NormalizeRelative(path);

        // ls-tree gives a definitive "absent" (empty output) instead of parsing git show's error text.
        var listing = await git.RunAsync(gitDir, ["ls-tree", "-z", MergeBaseSha, "--", gitPath], cancellationToken)
            .ConfigureAwait(false);
        var entry = listing.StandardOutput.Split('\0', StringSplitOptions.RemoveEmptyEntries)
            .Select(ParseTreeEntry)
            .FirstOrDefault(e => e.Path == gitPath);
        if (entry.Type != "blob")
        {
            return null;
        }

        var env = await environment(cancellationToken).ConfigureAwait(false);
        var blob = await git.RunAsync(gitDir, ["cat-file", "blob", entry.ObjectId], cancellationToken, env).ConfigureAwait(false);
        return blob.StandardOutput;
    }

    public async Task<IReadOnlyList<string>?> ListBaseFilesAsync(CancellationToken cancellationToken)
    {
        var listing = await git.RunAsync(gitDir, ["ls-tree", "-r", "-z", "--name-only", MergeBaseSha], cancellationToken).ConfigureAwait(false);
        return [.. listing.StandardOutput.Split('\0', StringSplitOptions.RemoveEmptyEntries)];
    }

    /// <summary>Several merge-base files through one <c>git cat-file --batch</c> (never the working tree).</summary>
    public async Task<IReadOnlyDictionary<string, string>> ReadBaseFilesAsync(IReadOnlyList<string> paths, CancellationToken cancellationToken)
    {
        var env = await environment(cancellationToken).ConfigureAwait(false);
        return await GitObjectReader.ReadAsync(gitDir, MergeBaseSha, paths, NormalizeRelative, env, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Several head files at once, read in parallel: the slicer reads every code file in the repository, and one at a
    /// time that is slow on a large repository (more so with a virus scanner inspecting each open). A file that can't
    /// be read is left out.
    /// </summary>
    public async Task<IReadOnlyDictionary<string, string>> ReadHeadFilesAsync(IReadOnlyList<string> paths, CancellationToken cancellationToken)
    {
        // From git when the clone already has every file's contents (after the diff for the changed files; after any
        // earlier checkout of the repository for most of the rest): neither waiting for the working tree nor fetching one
        // file at a time. Files the clone lacks come from the working tree, whose checkout fetches them in one batch.
        var absent = new List<string>();
        var fromGit = await GitObjectReader.ReadAsync(gitDir, HeadSha, paths, NormalizeRelative, NoLazyFetch, cancellationToken, absent).ConfigureAwait(false);
        if (absent.Count == 0)
        {
            return fromGit;
        }

        try
        {
            await WhenWorkingTreeReadyAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // No working tree: fetch the rest from git after all.
            var env = await environment(cancellationToken).ConfigureAwait(false);
            var fetched = await GitObjectReader.ReadAsync(gitDir, HeadSha, absent, NormalizeRelative, env, cancellationToken).ConfigureAwait(false);
            return fromGit.Concat(fetched).ToDictionary(kv => kv.Key, kv => kv.Value, StringComparer.Ordinal);
        }

        var fromDisk = await ReadWorkingTreeFilesAsync(absent, cancellationToken).ConfigureAwait(false);
        return fromGit.Concat(fromDisk).ToDictionary(kv => kv.Key, kv => kv.Value, StringComparer.Ordinal);
    }

    private static readonly Dictionary<string, string> NoLazyFetch = new() { ["GIT_NO_LAZY_FETCH"] = "1" };

    private async Task<IReadOnlyDictionary<string, string>> ReadWorkingTreeFilesAsync(IReadOnlyList<string> paths, CancellationToken cancellationToken)
    {
        var texts = new System.Collections.Concurrent.ConcurrentDictionary<string, string>(StringComparer.Ordinal);
        await Parallel.ForEachAsync(paths, new ParallelOptions { MaxDegreeOfParallelism = 8, CancellationToken = cancellationToken }, async (path, ct) =>
        {
            try
            {
                if (await ReadHeadFileAsync(path, ct).ConfigureAwait(false) is { } text)
                {
                    texts[path] = text;
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
            {
            }
        }).ConfigureAwait(false);
        return new Dictionary<string, string>(texts, StringComparer.Ordinal);
    }

    public async Task<string?> ReadHeadFileAsync(string path, CancellationToken cancellationToken)
    {
        var relative = NormalizeRelative(path);
        var fullPath = ResolveUnderRoot(relative);
        if (!workingTree.IsCompletedSuccessfully)
        {
            // The working tree is still being written (or couldn't be): the full file view reads head from git instead.
            var env = await environment(cancellationToken).ConfigureAwait(false);
            var texts = await GitObjectReader.ReadAsync(gitDir, HeadSha, [relative], p => p, env, cancellationToken).ConfigureAwait(false);
            return texts.GetValueOrDefault(relative);
        }

        var info = new FileInfo(fullPath);
        if (!info.Exists)
        {
            return null;
        }

        if (info.LinkTarget is not null)
        {
            var target = info.ResolveLinkTarget(returnFinalTarget: true);
            if (target is null || !target.Exists)
            {
                return null;
            }

            EnsureUnderRoot(target.FullName, path);
        }

        return await File.ReadAllTextAsync(fullPath, cancellationToken).ConfigureAwait(false);
    }

    private string ResolveUnderRoot(string relative)
    {
        var fullPath = Path.GetFullPath(Path.Combine(RootPath, relative.Replace('/', Path.DirectorySeparatorChar)));
        EnsureUnderRoot(fullPath, relative);
        return fullPath;
    }

    private void EnsureUnderRoot(string fullPath, string original)
    {
        var root = RootPath.EndsWith(Path.DirectorySeparatorChar) ? RootPath : RootPath + Path.DirectorySeparatorChar;
        if (!fullPath.StartsWith(root, PathComparison))
        {
            throw new ArgumentException($"Path '{original}' resolves outside the checkout.", nameof(original));
        }

        var relative = fullPath[root.Length..];
        if (relative.Equals(".git", PathComparison) || relative.StartsWith(".git" + Path.DirectorySeparatorChar, PathComparison))
        {
            throw new ArgumentException($"Path '{original}' refers to git metadata.", nameof(original));
        }
    }

    private static string NormalizeRelative(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        var normalized = path.Replace('\\', '/');
        if (normalized.StartsWith('/') || Path.IsPathRooted(path) || normalized.Contains('\0', StringComparison.Ordinal))
        {
            throw new ArgumentException($"Path '{path}' must be relative to the repository root.", nameof(path));
        }

        var segments = normalized.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (segments.Any(s => s is "." or ".."))
        {
            throw new ArgumentException($"Path '{path}' must not contain '.' or '..' segments.", nameof(path));
        }

        return string.Join('/', segments);
    }

    private static (string Type, string ObjectId, string Path) ParseTreeEntry(string line)
    {
        var tab = line.IndexOf('\t', StringComparison.Ordinal);
        if (tab < 0)
        {
            return default;
        }

        var meta = line[..tab].Split(' ');
        return meta.Length == 3 ? (meta[1], meta[2], line[(tab + 1)..]) : default;
    }
}
