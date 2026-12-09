namespace Lumen.Domain;

/// <summary>Immutable view of a pull request at a specific head commit.</summary>
public sealed record PullRequestSnapshot(
    PullRequestKey Key,
    string BaseSha,
    string HeadSha,
    string MergeBaseSha,
    PullRequestMetadata Metadata,
    IReadOnlyList<ChangedFile> Files,
    IReadOnlyList<ReviewThread> Threads)
{
    /// <summary>What is being reviewed; a pull request unless a local session set it.</summary>
    public ReviewTarget Target
    {
        get => field ??= new PullRequestTarget(Key);
        init;
    }

    public ChangedFile? FindFile(string path) =>
        Files.FirstOrDefault(f => string.Equals(f.Path, path, StringComparison.Ordinal));
}
