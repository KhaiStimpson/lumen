using System.Collections.Concurrent;
using System.Text;
using System.Text.RegularExpressions;
using Lumen.Domain;

namespace Lumen.Repository;

/// <summary>
/// Keeps a bare, blobless clone per repository under the cache root and hands out pull requests read from its objects.
/// Nothing of a pull request is checked out: no working tree is written.
/// </summary>
public sealed partial class GitRepositoryWorkspace : IRepositoryWorkspace
{
    private static readonly TimeSpan CloneTimeout = TimeSpan.FromHours(1);

    private static readonly Dictionary<string, string> NoLazyFetch = new() { ["GIT_NO_LAZY_FETCH"] = "1" };

    private readonly RepositoryWorkspaceOptions options;
    private readonly GitRunner git = new();
    private readonly ConcurrentDictionary<string, SemaphoreSlim> locks = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, SemaphoreSlim> contentLocks = new(StringComparer.OrdinalIgnoreCase);

    public GitRepositoryWorkspace()
        : this(new RepositoryWorkspaceOptions())
    {
    }

    public GitRepositoryWorkspace(RepositoryWorkspaceOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        this.options = options;
    }

    public GitRepositoryWorkspace(IGitHubTokenSource tokenSource)
        : this(RepositoryWorkspaceOptions.FromTokenSource(tokenSource))
    {
    }

    public async Task<IPullRequestCheckout> CheckoutAsync(
        PullRequestKey key,
        string baseSha,
        string headSha,
        IProgress<string>? progress,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(key);
        RepositoryRef repo = key.Repository;
        ValidateName(repo.Owner, nameof(key));
        ValidateName(repo.Name, nameof(key));
        ValidateSha(baseSha, nameof(baseSha));
        ValidateSha(headSha, nameof(headSha));
        baseSha = baseSha.ToLowerInvariant();
        headSha = headSha.ToLowerInvariant();

        (string gitDir, string mergeBase) = await FetchAsync(key, baseSha, headSha, progress, cancellationToken).ConfigureAwait(false);
        SemaphoreSlim contents = contentLocks.GetOrAdd(repo.FullName, _ => new SemaphoreSlim(1, 1));
        return new GitPullRequestCheckout(git, gitDir, baseSha, headSha, mergeBase, GetEnvironmentAsync, contents);
    }

    /// <summary>
    /// Fetches a pull request's commits and the files its diff needs, without writing a working tree, so opening it later
    /// needs no network for git. Used for the pull request selected in the inbox.
    /// </summary>
    public async Task PrefetchAsync(PullRequestKey key, string baseSha, string headSha, CancellationToken cancellationToken)
    {
        (string gitDir, string mergeBase) = await FetchAsync(key, baseSha, headSha, progress: null, cancellationToken).ConfigureAwait(false);

        // A blobless clone fetches the changed files' contents the first time they are diffed, in one batch.
        IReadOnlyDictionary<string, string>? env = await GetEnvironmentAsync(cancellationToken).ConfigureAwait(false);
        await git.RunAsync(gitDir, ["diff", "--no-color", "--no-ext-diff", "--no-textconv", "-M", "--stat", mergeBase, headSha.ToLowerInvariant(), "--"], cancellationToken, env, throwOnError: false)
            .ConfigureAwait(false);
    }

    /// <summary>The clone, both commits and their merge base, under the repository's lock.</summary>
    private async Task<(string GitDir, string MergeBase)> FetchAsync(
        PullRequestKey key,
        string baseSha,
        string headSha,
        IProgress<string>? progress,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(key);
        RepositoryRef repo = key.Repository;
        ValidateName(repo.Owner, nameof(key));
        ValidateName(repo.Name, nameof(key));
        ValidateSha(baseSha, nameof(baseSha));
        ValidateSha(headSha, nameof(headSha));
        baseSha = baseSha.ToLowerInvariant();
        headSha = headSha.ToLowerInvariant();

        SemaphoreSlim gate = locks.GetOrAdd(repo.FullName, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            string gitDir = Path.Combine(options.CacheRoot, "repos", repo.Owner, repo.Name + ".git");
            await EnsureCloneAsync(repo, gitDir, progress, cancellationToken).ConfigureAwait(false);
            await EnsureCommitsAsync(repo, gitDir, key.Number, baseSha, headSha, progress, cancellationToken).ConfigureAwait(false);
            string mergeBase = (await git.RunAsync(gitDir, ["merge-base", baseSha, headSha], cancellationToken).ConfigureAwait(false))
                .StandardOutput.Trim();
            return (gitDir, mergeBase);
        }
        finally
        {
            gate.Release();
        }
    }

    /// <summary>
    /// Deletes the working trees earlier versions wrote: one per pull request head, under <c>worktrees</c>. Nothing reads
    /// them any more and they hold files written by pull request authors, so all of them go, and git is told to forget
    /// them. The blobless clones stay. A folder that can't be deleted now (a file held open) is tried again next time.
    /// </summary>
    public async Task<WorktreeCleanupResult> RemoveLeftoverWorktreesAsync(CancellationToken cancellationToken)
    {
        string worktreesRoot = Path.Combine(options.CacheRoot, "worktrees");
        if (!Directory.Exists(worktreesRoot))
        {
            return new WorktreeCleanupResult(0, 0, 0);
        }

        int removed = 0, failed = 0;
        long bytes = 0;
        foreach (string group in Directory.EnumerateDirectories(worktreesRoot))
        {
            foreach (string worktree in Directory.EnumerateFileSystemEntries(group))
            {
                cancellationToken.ThrowIfCancellationRequested();
                try
                {
                    long size = MeasureDirectory(worktree);
                    if (Directory.Exists(worktree))
                    {
                        DeleteDirectory(worktree);
                    }
                    else
                    {
                        File.SetAttributes(worktree, FileAttributes.Normal);
                        File.Delete(worktree);
                    }

                    removed++;
                    bytes += size;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    failed++;
                }
            }
        }

        // The clones' own records of those working trees.
        foreach (string gitDir in ListRepositories())
        {
            if (Directory.Exists(Path.Combine(gitDir, "worktrees")))
            {
                await git.RunAsync(gitDir, ["worktree", "prune"], cancellationToken, throwOnError: false).ConfigureAwait(false);
            }
        }

        if (failed == 0)
        {
            try
            {
                DeleteDirectory(worktreesRoot);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                failed++;
            }
        }

        return new WorktreeCleanupResult(removed, bytes, failed);
    }

    /// <summary>Every bare clone under the cache root.</summary>
    private List<string> ListRepositories()
    {
        string reposRoot = Path.Combine(options.CacheRoot, "repos");
        return Directory.Exists(reposRoot)
            ? [.. Directory.EnumerateDirectories(reposRoot).SelectMany(owner => Directory.EnumerateDirectories(owner, "*.git"))]
            : [];
    }

    /// <summary>The size of the files in a folder, for the log. A link in it is not followed.</summary>
    private static long MeasureDirectory(string path)
    {
        try
        {
            EnumerationOptions inside = new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint, IgnoreInaccessible = true };
            return Directory.Exists(path) ? new DirectoryInfo(path).EnumerateFiles("*", inside).Sum(f => f.Length) : 0;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return 0;
        }
    }

    private async Task EnsureCloneAsync(RepositoryRef repo, string gitDir, IProgress<string>? progress, CancellationToken ct)
    {
        if (Directory.Exists(gitDir))
        {
            GitResult check = await git.RunAsync(gitDir, ["rev-parse", "--is-bare-repository"], ct, throwOnError: false).ConfigureAwait(false);
            if (check.Succeeded && check.StandardOutput.Trim() == "true")
            {
                return;
            }

            DeleteDirectory(gitDir);
        }

        progress?.Report($"Cloning {repo.FullName}…");
        string parent = Path.GetDirectoryName(gitDir)!;
        Directory.CreateDirectory(parent);
        string staging = gitDir + ".tmp-" + Guid.NewGuid().ToString("N")[..8];
        string url = options.RemoteUrl(repo);
        IReadOnlyDictionary<string, string>? env = await GetEnvironmentAsync(ct).ConfigureAwait(false);

        try
        {
            GitResult clone = await git.RunAsync(
                parent,
                ["clone", "--bare", "--filter=blob:none", "--", url, staging],
                ct,
                env,
                CloneTimeout,
                throwOnError: false).ConfigureAwait(false);

            if (!clone.Succeeded && clone.StandardError.Contains("filter", StringComparison.OrdinalIgnoreCase))
            {
                DeleteDirectory(staging);
                clone = await git.RunAsync(parent, ["clone", "--bare", "--", url, staging], ct, env, CloneTimeout, throwOnError: false)
                    .ConfigureAwait(false);
            }

            if (!clone.Succeeded)
            {
                throw new GitCommandException($"git clone --bare {url}", clone.ExitCode, clone.StandardError);
            }

            await git.RunAsync(staging, ["config", "core.autocrlf", "false"], ct).ConfigureAwait(false);
            await git.RunAsync(staging, ["config", "core.longpaths", "true"], ct).ConfigureAwait(false);
            await git.RunAsync(staging, ["config", "gc.auto", "0"], ct).ConfigureAwait(false);
            Directory.Move(staging, gitDir);
        }
        finally
        {
            DeleteDirectory(staging);
        }
    }

    private async Task EnsureCommitsAsync(
        RepositoryRef repo,
        string gitDir,
        int number,
        string baseSha,
        string headSha,
        IProgress<string>? progress,
        CancellationToken ct)
    {
        if (await HasCommitAsync(gitDir, baseSha, ct).ConfigureAwait(false)
            && await HasCommitAsync(gitDir, headSha, ct).ConfigureAwait(false))
        {
            return;
        }

        progress?.Report("Fetching pull request…");
        IReadOnlyDictionary<string, string>? env = await GetEnvironmentAsync(ct).ConfigureAwait(false);
        string prefix = $"refs/lumen/pr/{number}";

        // The partial-clone filter is inherited from remote.origin.partialclonefilter; passing
        // --filter explicitly fails when the clone fell back to a full (unfiltered) clone. A base the clone lacks (its
        // branch moved on) comes in the same fetch: one round trip instead of two. A server that won't hand out a commit
        // by SHA fails the pair, and the steps below fetch them one at a time as before.
        string pullHead = $"+refs/pull/{number}/head:{prefix}/head";
        if (await HasCommitAsync(gitDir, baseSha, ct).ConfigureAwait(false)
            || !await TryFetchAsync(gitDir, [pullHead, $"+{baseSha}:{prefix}/base"], env, ct).ConfigureAwait(false))
        {
            await TryFetchAsync(gitDir, pullHead, env, ct).ConfigureAwait(false);
        }

        if (!await HasCommitAsync(gitDir, headSha, ct).ConfigureAwait(false))
        {
            await TryFetchAsync(gitDir, $"+{headSha}:{prefix}/head-{headSha[..12]}", env, ct).ConfigureAwait(false);
        }

        if (!await HasCommitAsync(gitDir, baseSha, ct).ConfigureAwait(false)
            && !await TryFetchAsync(gitDir, $"+{baseSha}:{prefix}/base", env, ct).ConfigureAwait(false))
        {
            await TryFetchAsync(gitDir, "+refs/heads/*:refs/remotes/origin/*", env, ct).ConfigureAwait(false);
        }

        foreach (string sha in new[] { headSha, baseSha })
        {
            if (!await HasCommitAsync(gitDir, sha, ct).ConfigureAwait(false))
            {
                throw new InvalidOperationException($"Commit {sha} of {repo.FullName}#{number} could not be fetched from origin.");
            }
        }
    }

    private Task<bool> TryFetchAsync(string gitDir, string refspec, IReadOnlyDictionary<string, string>? env, CancellationToken ct) =>
        TryFetchAsync(gitDir, [refspec], env, ct);

    private async Task<bool> TryFetchAsync(string gitDir, IReadOnlyList<string> refspecs, IReadOnlyDictionary<string, string>? env, CancellationToken ct)
    {
        GitResult result = await git.RunAsync(
            gitDir,
            ["fetch", "--no-tags", "--no-write-fetch-head", "origin", .. refspecs],
            ct,
            env,
            CloneTimeout,
            throwOnError: false).ConfigureAwait(false);
        return result.Succeeded;
    }

    private async Task<bool> HasCommitAsync(string gitDir, string sha, CancellationToken ct)
    {
        // Without this a partial clone silently lazy-fetches the missing commit (and later its
        // ancestors, one round trip each) from the promisor remote.
        GitResult result = await git.RunAsync(gitDir, ["cat-file", "-e", sha + "^{commit}"], ct, NoLazyFetch, throwOnError: false)
            .ConfigureAwait(false);
        return result.Succeeded;
    }

    private async Task<IReadOnlyDictionary<string, string>?> GetEnvironmentAsync(CancellationToken ct)
    {
        if (options.TokenProvider is null)
        {
            return null;
        }

        string? token = await options.TokenProvider(ct).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(token))
        {
            return null;
        }

        string credentials = Convert.ToBase64String(Encoding.UTF8.GetBytes("x-access-token:" + token.Trim()));
        return new Dictionary<string, string>
        {
            ["GIT_CONFIG_COUNT"] = "1",
            ["GIT_CONFIG_KEY_0"] = "http.https://github.com/.extraheader",
            ["GIT_CONFIG_VALUE_0"] = "AUTHORIZATION: basic " + credentials,
        };
    }

    /// <summary>
    /// Deletes a folder and everything in it, read-only files included. A link to another folder is removed as a link:
    /// nothing behind it is listed, changed or deleted.
    /// </summary>
    internal static void DeleteDirectory(string path)
    {
        DirectoryInfo directory = new DirectoryInfo(path);
        if (directory.Exists)
        {
            DeleteTree(directory);
        }
    }

    private static void DeleteTree(DirectoryInfo directory)
    {
        if (!directory.Attributes.HasFlag(FileAttributes.ReparsePoint))
        {
            foreach (FileSystemInfo entry in directory.EnumerateFileSystemInfos())
            {
                if (entry is DirectoryInfo child)
                {
                    DeleteTree(child);
                }
                else
                {
                    entry.Attributes = FileAttributes.Normal;
                    entry.Delete();
                }
            }

            directory.Attributes = FileAttributes.Directory;
        }

        directory.Delete();
    }

    private static void ValidateName(string value, string paramName)
    {
        if (!NamePattern().IsMatch(value) || value is "." or "..")
        {
            throw new ArgumentException($"Invalid repository component '{value}'.", paramName);
        }
    }

    private static void ValidateSha(string value, string paramName)
    {
        if (value is null || !ShaPattern().IsMatch(value))
        {
            throw new ArgumentException($"'{value}' is not a full commit SHA.", paramName);
        }
    }

    [GeneratedRegex("^[A-Za-z0-9._-]+$")]
    private static partial Regex NamePattern();

    [GeneratedRegex("^([0-9a-fA-F]{40}|[0-9a-fA-F]{64})$")]
    private static partial Regex ShaPattern();
}
