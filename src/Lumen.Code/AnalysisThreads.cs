namespace Lumen.Code;

/// <summary>
/// The threads that reading and judging a whole repository may use, shared by everything that does so at once: triage,
/// slicing and navigation load side by side. Each on its own would take every thread of the pool, and the app's requests
/// would then wait for seconds behind them.
/// </summary>
internal static class AnalysisThreads
{
    private const int LeftForRequests = 3;

    private static readonly TaskScheduler Scheduler =
        new ConcurrentExclusiveSchedulerPair(TaskScheduler.Default, Math.Max(1, Environment.ProcessorCount - LeftForRequests)).ConcurrentScheduler;

    public static ParallelOptions Options(CancellationToken cancellationToken = default) => new() { TaskScheduler = Scheduler, CancellationToken = cancellationToken };
}
