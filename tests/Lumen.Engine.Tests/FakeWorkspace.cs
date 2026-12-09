using System.Collections.Concurrent;
using Lumen.Domain;

namespace Lumen.Engine.Tests;

internal sealed class FakeWorkspace(IPullRequestCheckout checkout) : IRepositoryWorkspace
{
    public Task<IPullRequestCheckout> CheckoutAsync(
        PullRequestKey key,
        string baseSha,
        string headSha,
        IProgress<string>? progress,
        CancellationToken cancellationToken)
    {
        progress?.Report("Using test checkout");
        return Task.FromResult(checkout);
    }

    public ConcurrentQueue<(PullRequestKey Key, string BaseSha, string HeadSha)> Prefetched { get; } = new();

    public Task PrefetchAsync(PullRequestKey key, string baseSha, string headSha, CancellationToken cancellationToken)
    {
        Prefetched.Enqueue((key, baseSha, headSha));
        return Task.CompletedTask;
    }
}
