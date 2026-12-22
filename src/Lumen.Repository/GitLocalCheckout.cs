using Lumen.Domain;

namespace Lumen.Repository;

/// <summary>A local clone at two commits, read entirely from the object database.</summary>
internal sealed class GitLocalCheckout(GitRunner git, string root, string baseSha, string headSha, string mergeBaseSha) : IPullRequestCheckout
{
    public string RootPath { get; } = root;

    public string BaseSha { get; } = baseSha;

    public string HeadSha { get; } = headSha;

    public string MergeBaseSha { get; } = mergeBaseSha;

    public Task<string> GetDiffAsync(CancellationToken cancellationToken) =>
        GetRangeDiffAsync(MergeBaseSha, HeadSha, ignoreWhitespace: false, null, cancellationToken);

    public async Task<string> GetRangeDiffAsync(string fromSha, string toSha, bool ignoreWhitespace, IReadOnlyList<string>? paths, CancellationToken cancellationToken)
    {
        return (await git.RunAsync(RootPath, GitDiff.Arguments(GitNames.Sha(fromSha), GitNames.Sha(toSha), ignoreWhitespace, paths?.Select(GitNames.Relative)), cancellationToken).ConfigureAwait(false)).StandardOutput;
    }

    public Task<bool> IsAncestorAsync(string ancestor, string descendant, CancellationToken cancellationToken) =>
        GitHistory.IsAncestorAsync(git, RootPath, ancestor, descendant, cancellationToken);

    public Task<string?> MergeBaseOfAsync(string first, string second, CancellationToken cancellationToken) =>
        GitHistory.MergeBaseAsync(git, RootPath, first, second, cancellationToken);

    public Task<IReadOnlyList<CommitHeadline>> ListCommitsAsync(string fromSha, string toSha, CancellationToken cancellationToken) =>
        GitHistory.ListAsync(git, RootPath, fromSha, toSha, cancellationToken);

    public Task<string?> ReadFileAtAsync(string sha, string path, CancellationToken cancellationToken) => ReadAtAsync(GitNames.Sha(sha), path, cancellationToken);

    /// <summary>A local clone never fetches: a commit is there or it isn't.</summary>
    public async Task<bool> EnsureCommitAsync(string sha, CancellationToken cancellationToken) =>
        (await git.RunAsync(RootPath, ["cat-file", "-e", GitNames.Sha(sha) + "^{commit}"], cancellationToken, throwOnError: false).ConfigureAwait(false)).Succeeded;

    public Task<string?> ReadBaseFileAsync(string path, CancellationToken cancellationToken) => ReadAtAsync(MergeBaseSha, path, cancellationToken);

    public async Task<IReadOnlyList<string>> ListHeadFilesAsync(CancellationToken cancellationToken)
    {
        GitResult listing = await git.RunAsync(RootPath, ["ls-tree", "-r", "-z", "--name-only", HeadSha], cancellationToken).ConfigureAwait(false);
        return [.. listing.StandardOutput.Split('\0', StringSplitOptions.RemoveEmptyEntries)];
    }

    public Task<IReadOnlyDictionary<string, string>> ReadHeadFilesAsync(IReadOnlyList<string> paths, CancellationToken cancellationToken) =>
        ReadFilesAtAsync(HeadSha, paths, cancellationToken);

    public Task<IReadOnlyDictionary<string, string>> ReadBaseFilesAsync(IReadOnlyList<string> paths, CancellationToken cancellationToken) =>
        ReadFilesAtAsync(MergeBaseSha, paths, cancellationToken);

    /// <summary>All the files in one <c>git cat-file --batch</c>, instead of a process per file.</summary>
    private Task<IReadOnlyDictionary<string, string>> ReadFilesAtAsync(string commit, IReadOnlyList<string> paths, CancellationToken cancellationToken) =>
        GitObjectReader.ReadAsync(RootPath, commit, paths, GitNames.Relative, environment: null, cancellationToken);

    public async Task<IReadOnlyList<string>?> ListBaseFilesAsync(CancellationToken cancellationToken)
    {
        GitResult listing = await git.RunAsync(RootPath, ["ls-tree", "-r", "-z", "--name-only", MergeBaseSha], cancellationToken).ConfigureAwait(false);
        return [.. listing.StandardOutput.Split('\0', StringSplitOptions.RemoveEmptyEntries)];
    }

    /// <summary>Head content comes from the head commit (or snapshot), never from the working tree on disk.</summary>
    public Task<string?> ReadHeadFileAsync(string path, CancellationToken cancellationToken) => ReadAtAsync(HeadSha, path, cancellationToken);

    public Task<IReadOnlyDictionary<string, byte[]>> ReadBinaryFilesAsync(IReadOnlyList<string> paths, bool fromBase, CancellationToken cancellationToken) =>
        GitObjectReader.ReadAsync(RootPath, fromBase ? MergeBaseSha : HeadSha, paths, GitNames.Relative, environment: null, bytes => bytes, cancellationToken);

    private async Task<string?> ReadAtAsync(string commit, string path, CancellationToken ct)
    {
        string gitPath = GitNames.Relative(path);
        GitResult listing = await git.RunAsync(RootPath, ["ls-tree", "-z", commit, "--", gitPath], ct).ConfigureAwait(false);
        string[]? entry = listing.StandardOutput.Split('\0', StringSplitOptions.RemoveEmptyEntries)
            .Select(line => line.Split('\t', 2))
            .Where(parts => parts.Length == 2 && parts[1] == gitPath)
            .Select(parts => parts[0].Split(' '))
            .FirstOrDefault();
        if (entry is not [_, "blob", var objectId])
        {
            return null;
        }

        return (await git.RunAsync(RootPath, ["cat-file", "blob", objectId], ct).ConfigureAwait(false)).StandardOutput;
    }
}
