namespace Lumen.Engine.Hosting;

/// <summary>
/// Gives memory back to Windows once a large load is over, or a review was let go. The garbage collector only runs when
/// something allocates, so an engine that has just read a repository and then waits for the reviewer would keep all the
/// garbage of the load, and the space it filled, for as long as it is idle. The collection stops the engine for a moment,
/// so it waits until nothing is under way.
/// </summary>
public sealed class IdleMemory(EngineWork work, ManagedHeap heap, TimeProvider time) : BackgroundService
{
    private static readonly TimeSpan Interval = TimeSpan.FromSeconds(5);

    /// <summary>Less than this between two looks is an engine at rest: polling, a ping, a file shown.</summary>
    private const long RestingBytes = 32L * 1024 * 1024;

    /// <summary>Less than this since the last collection isn't worth the pause.</summary>
    private const long WorthwhileBytes = 512L * 1024 * 1024;

    private long _seen;
    private long _collectedAt;
    private int _released;

    /// <summary>Something large was let go: collect at the next quiet moment, however little was allocated.</summary>
    public void CollectWhenQuiet() => Volatile.Write(ref _released, 1);

    /// <summary>A request to collect stays until a look finds the engine quiet.</summary>
    private void Look()
    {
        long allocated = heap.AllocatedBytes;
        bool resting = allocated - _seen < RestingBytes;
        _seen = allocated;
        if (!resting || work.IsUnderWay)
        {
            return;
        }

        bool released = Interlocked.Exchange(ref _released, 0) == 1;
        if (released || allocated - _collectedAt >= WorthwhileBytes)
        {
            _collectedAt = allocated;
            heap.Collect();
        }
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using PeriodicTimer timer = new(Interval, time);
        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false))
            {
                Look();
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
    }
}
