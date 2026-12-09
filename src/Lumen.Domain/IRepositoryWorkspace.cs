namespace Lumen.Domain;

public interface IRepositoryWorkspace
{
    /// <summary>Clones or updates the repository and returns a detached checkout at <paramref name="headSha"/>.</summary>
    Task<IPullRequestCheckout> CheckoutAsync(
        PullRequestKey key,
        string baseSha,
        string headSha,
        IProgress<string>? progress,
        CancellationToken cancellationToken);

    /// <summary>Fetches the commits and the diff's file contents ahead of an open; best effort.</summary>
    Task PrefetchAsync(PullRequestKey key, string baseSha, string headSha, CancellationToken cancellationToken) => Task.CompletedTask;
}
