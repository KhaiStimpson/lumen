using System.Collections.Concurrent;
using Lumen.Domain;

namespace Lumen.Engine.Sessions;

/// <summary>
/// Warms the pull request selected in the inbox before it is opened: its head and base from GitHub, then its commits and
/// the changed files' contents into the clone, without writing a working tree or analysing anything. Opening it then
/// needs no git network round trips. Best effort: a failure only means the open does the fetch itself.
/// </summary>
public sealed partial class PullRequestPrefetcher(
    IGitHubClient gitHub,
    IRepositoryWorkspace workspace,
    TimeProvider time,
    ILogger<PullRequestPrefetcher> logger) : IDisposable
{
    /// <summary>How long a prefetched head and base are trusted to start an open's fetch early.</summary>
    public static readonly TimeSpan Fresh = TimeSpan.FromMinutes(2);

    private readonly ConcurrentDictionary<PullRequestKey, Task> _inFlight = new();
    private readonly ConcurrentDictionary<PullRequestKey, (PullRequestInfo Info, DateTimeOffset At)> _known = new();

    // Two at a time: selections move faster than fetches, and a burst should not crowd out the pull request being opened.
    private readonly SemaphoreSlim _slots = new(2, 2);

    /// <summary>Starts warming <paramref name="key"/> unless it already is; returns at once.</summary>
    public void Prepare(PullRequestKey key)
    {
        if (_known.TryGetValue(key, out (PullRequestInfo Info, DateTimeOffset At) known) && time.GetUtcNow() - known.At < Fresh)
        {
            return;
        }

        TaskCompletionSource started = new();
        if (!_inFlight.TryAdd(key, started.Task))
        {
            return;
        }

        _ = Task.Run(async () =>
        {
            try
            {
                await _slots.WaitAsync().ConfigureAwait(false);
                try
                {
                    PullRequestInfo info = await gitHub.GetPullRequestAsync(key, CancellationToken.None).ConfigureAwait(false);
                    _known[key] = (info, time.GetUtcNow());
                    await workspace.PrefetchAsync(key, info.BaseSha, info.HeadSha, CancellationToken.None).ConfigureAwait(false);
                }
                finally
                {
                    _slots.Release();
                }
            }
#pragma warning disable CA1031 // A failed prefetch is logged; opening the pull request loads it again.
            catch (Exception ex)
#pragma warning restore CA1031
            {
                LogPrefetchFailed(logger, ex, key);
            }
            finally
            {
                _inFlight.TryRemove(key, out _);
                started.SetResult();
            }
        });
    }

    /// <summary>The head and base a prefetch saw within <see cref="Fresh"/>, if any; the open still checks with GitHub.</summary>
    public PullRequestInfo? Recent(PullRequestKey key) =>
        _known.TryGetValue(key, out (PullRequestInfo Info, DateTimeOffset At) known) && time.GetUtcNow() - known.At < Fresh ? known.Info : null;

    /// <summary>Completes when the prefetch under way for <paramref name="key"/> (if any) finishes; for tests.</summary>
    public Task WhenIdleAsync(PullRequestKey key) => _inFlight.TryGetValue(key, out Task? task) ? task : Task.CompletedTask;

    public void Dispose() => _slots.Dispose();

    [LoggerMessage(Level = LogLevel.Debug, Message = "{PullRequest}: couldn't prefetch")]
    private static partial void LogPrefetchFailed(ILogger logger, Exception exception, PullRequestKey pullRequest);
}
