using System.Security.Cryptography;
using System.Text;
using Lumen.Domain;

namespace Lumen.Repository;

/// <summary>
/// Opens local clones for review, read-only. Committed content is read from the object
/// database (<c>git cat-file</c>, like <c>git show</c>). The working tree is snapshotted into a tree object through a
/// private index (<c>GIT_INDEX_FILE</c> under the data directory) and wrapped in a commit object with fixed dates, so the
/// same uncommitted changes always get the same hash. Nothing checks out, stashes, or writes to the clone's working
/// tree, index or refs: the only writes are new objects in the object database.
/// </summary>
public sealed class GitLocalRepositories(string dataDirectory) : ILocalRepositories
{
    private const string FixedDate = "1970-01-01T00:00:00Z";
    private static readonly string[] DefaultBases = ["origin/HEAD", "main", "master", "develop", "origin/main", "origin/master"];

    private readonly GitRunner _git = new();

    public async Task<LocalReview> OpenAsync(LocalBranchTarget target, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(target);
        string root = await TopLevelAsync(target.ClonePath, cancellationToken).ConfigureAwait(false);
        string baseSha = await RevParseCommitAsync(root, target.BaseRef, cancellationToken).ConfigureAwait(false)
            ?? throw new ArgumentException($"'{target.BaseRef}' isn't a branch or commit in {target.ClonePath}.");

        string headSha;
        string headLabel;
        bool uncommitted = false;
        if (target.HeadKind == LocalHeadKind.Branch)
        {
            headSha = await RevParseCommitAsync(root, target.HeadRef!, cancellationToken).ConfigureAwait(false)
                ?? throw new ArgumentException($"'{target.HeadRef}' isn't a branch or commit in {target.ClonePath}.");
            headLabel = target.HeadRef!;
        }
        else
        {
            (headSha, uncommitted) = await SnapshotWorkingTreeAsync(root, target, cancellationToken).ConfigureAwait(false);
            headLabel = await CurrentBranchAsync(root, cancellationToken).ConfigureAwait(false) is { } branch
                ? $"{branch} (working tree)"
                : "working tree";
        }

        string mergeBase = (await _git.RunAsync(root, ["merge-base", baseSha, headSha], cancellationToken, throwOnError: false).ConfigureAwait(false))
            .StandardOutput.Trim();
        if (mergeBase.Length == 0)
        {
            throw new ArgumentException($"'{target.BaseRef}' and the head share no history.");
        }

        string author = (await _git.RunAsync(root, ["log", "-1", "--format=%an", headSha], cancellationToken, throwOnError: false).ConfigureAwait(false))
            .StandardOutput.Trim();
        return new LocalReview(
            new GitLocalCheckout(_git, root, baseSha, headSha, mergeBase),
            target.BaseRef,
            headLabel,
            author.Length > 0 ? author : "you",
            uncommitted);
    }

    public async Task<string> DefaultBaseAsync(string clonePath, CancellationToken cancellationToken)
    {
        string root = await TopLevelAsync(clonePath, cancellationToken).ConfigureAwait(false);
        foreach (string candidate in DefaultBases)
        {
            if (await RevParseCommitAsync(root, candidate, cancellationToken).ConfigureAwait(false) is not null)
            {
                return candidate == "origin/HEAD"
                    ? (await _git.RunAsync(root, ["rev-parse", "--abbrev-ref", "origin/HEAD"], cancellationToken, throwOnError: false).ConfigureAwait(false)).StandardOutput.Trim() is { Length: > 0 } name ? name : candidate
                    : candidate;
            }
        }

        throw new ArgumentException($"Couldn't find a base branch (main, master or develop) in {clonePath}; name one.");
    }

    /// <summary>The private index lives under the data directory, one per clone, never inside the clone.</summary>
    public string PrivateIndexPath(LocalBranchTarget target) =>
        Path.Combine(dataDirectory, "local-index", Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(target.ClonePath)))[..16] + ".index");

    private async Task<(string Sha, bool Uncommitted)> SnapshotWorkingTreeAsync(string root, LocalBranchTarget target, CancellationToken ct)
    {
        string index = PrivateIndexPath(target);
        Directory.CreateDirectory(Path.GetDirectoryName(index)!);
        File.Delete(index);

        // Left behind when git was killed part-way; nothing else uses this index.
        File.Delete(index + ".lock");
        Dictionary<string, string> env = new()
        {
            ["GIT_INDEX_FILE"] = index,
            ["GIT_AUTHOR_NAME"] = "Sagaro Review",
            ["GIT_AUTHOR_EMAIL"] = "snapshot@sagaro.invalid",
            ["GIT_COMMITTER_NAME"] = "Sagaro Review",
            ["GIT_COMMITTER_EMAIL"] = "snapshot@sagaro.invalid",
            ["GIT_AUTHOR_DATE"] = FixedDate,
            ["GIT_COMMITTER_DATE"] = FixedDate,

            // Never let git refresh or rewrite the user's real index on our behalf.
            ["GIT_OPTIONAL_LOCKS"] = "0",
        };

        string? head = await RevParseCommitAsync(root, "HEAD", ct).ConfigureAwait(false);
        if (head is not null)
        {
            await _git.RunAsync(root, ["read-tree", head], ct, env).ConfigureAwait(false);
        }

        // -A: modified, deleted and untracked files, honouring .gitignore. Only the private index and new objects change.
        await _git.RunAsync(root, ["-c", "core.fsmonitor=false", "add", "-A", "--", "."], ct, env).ConfigureAwait(false);
        string tree = (await _git.RunAsync(root, ["write-tree"], ct, env).ConfigureAwait(false)).StandardOutput.Trim();
        File.Delete(index);

        string? headTree = head is null ? null
            : (await _git.RunAsync(root, ["rev-parse", head + "^{tree}"], ct).ConfigureAwait(false)).StandardOutput.Trim();
        if (head is not null && tree == headTree)
        {
            return (head, false);
        }

        List<string> args = ["commit-tree", tree, "-m", "Sagaro Review: working tree snapshot"];
        if (head is not null)
        {
            args.InsertRange(2, ["-p", head]);
        }

        string commit = (await _git.RunAsync(root, args, ct, env).ConfigureAwait(false)).StandardOutput.Trim();
        return (commit, true);
    }

    private async Task<string> TopLevelAsync(string clonePath, CancellationToken ct)
    {
        string path = clonePath.Replace('/', Path.DirectorySeparatorChar);
        if (!Directory.Exists(path))
        {
            throw new ArgumentException($"'{clonePath}' isn't a folder on this machine.");
        }

        GitResult result = await _git.RunAsync(path, ["rev-parse", "--show-toplevel"], ct, throwOnError: false).ConfigureAwait(false);
        return result.Succeeded
            ? Path.GetFullPath(result.StandardOutput.Trim())
            : throw new ArgumentException($"'{clonePath}' isn't a git clone.");
    }

    private async Task<string?> RevParseCommitAsync(string root, string reference, CancellationToken ct)
    {
        if (reference.StartsWith('-'))
        {
            return null;
        }

        GitResult result = await _git.RunAsync(root, ["rev-parse", "--verify", "--quiet", reference + "^{commit}"], ct, throwOnError: false).ConfigureAwait(false);
        return result.Succeeded ? result.StandardOutput.Trim() : null;
    }

    private async Task<string?> CurrentBranchAsync(string root, CancellationToken ct)
    {
        GitResult result = await _git.RunAsync(root, ["symbolic-ref", "--quiet", "--short", "HEAD"], ct, throwOnError: false).ConfigureAwait(false);
        return result.Succeeded ? result.StandardOutput.Trim() : null;
    }
}
