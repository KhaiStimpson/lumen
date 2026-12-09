using Lumen.Domain;
using Lumen.Repository;

namespace Lumen.Engine.Hosting;

/// <summary>
/// Once per engine start, after a short delay, deletes the PR head worktrees earlier versions wrote: pull requests are
/// read from the clone now, so nothing uses them. It runs on the thread pool after the engine is serving, so it never
/// holds up the app or a pull request being opened.
/// </summary>
public sealed partial class WorktreeCleanup(
    IRepositoryWorkspace workspace,
    EngineOptions options,
    TimeProvider time,
    ILogger<WorktreeCleanup> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (workspace is not GitRepositoryWorkspace git)
        {
            return;
        }

        try
        {
            await Task.Delay(options.WorktreeCleanupDelay, time, stoppingToken).ConfigureAwait(false);
            WorktreeCleanupResult result = await Task.Run(
                () => git.RemoveLeftoverWorktreesAsync(stoppingToken),
                stoppingToken).ConfigureAwait(false);

            if (result.Removed > 0 || result.Failed > 0)
            {
                LogCleaned(logger, result.Removed, result.BytesFreed / (1024 * 1024), result.Failed);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
#pragma warning disable CA1031 // A failed clean-up must never stop the engine; it is retried on the next start.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            LogFailed(logger, ex);
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Removed {Removed} leftover worktrees ({Megabytes} MB); {Failed} could not be deleted")]
    private static partial void LogCleaned(ILogger logger, int removed, long megabytes, int failed);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Worktree clean-up failed")]
    private static partial void LogFailed(ILogger logger, Exception exception);
}
