using Lumen.Domain;

namespace Lumen.Repository;

/// <summary>Questions about commits that a clone answers from its own objects, the same for every kind of clone.</summary>
internal static class GitHistory
{
    public static async Task<bool> IsAncestorAsync(GitRunner git, string directory, string ancestor, string descendant, CancellationToken cancellationToken) =>
        (await git.RunAsync(directory, ["merge-base", "--is-ancestor", GitNames.Sha(ancestor), GitNames.Sha(descendant)], cancellationToken, throwOnError: false).ConfigureAwait(false)).Succeeded;

    /// <summary>Null when the two share no history.</summary>
    public static async Task<string?> MergeBaseAsync(GitRunner git, string directory, string first, string second, CancellationToken cancellationToken)
    {
        GitResult result = await git.RunAsync(directory, ["merge-base", GitNames.Sha(first), GitNames.Sha(second)], cancellationToken, throwOnError: false).ConfigureAwait(false);
        return result.Succeeded && result.StandardOutput.Trim() is { Length: > 0 } sha ? sha : null;
    }

    /// <summary>The commits after <paramref name="fromSha"/> up to <paramref name="toSha"/>, oldest first.</summary>
    public static async Task<IReadOnlyList<CommitHeadline>> ListAsync(GitRunner git, string directory, string fromSha, string toSha, CancellationToken cancellationToken)
    {
        GitResult result = await git.RunAsync(
            directory,
            ["log", "--first-parent", "--reverse", "--format=%H%x1f%s", $"{GitNames.Sha(fromSha)}..{GitNames.Sha(toSha)}", "--"],
            cancellationToken).ConfigureAwait(false);
        return
        [
            .. result.StandardOutput.Split('\n', StringSplitOptions.RemoveEmptyEntries)
                .Select(line => line.TrimEnd('\r').Split('\x1f', 2))
                .Where(parts => parts.Length == 2)
                .Select(parts => new CommitHeadline(parts[0], parts[1])),
        ];
    }
}
