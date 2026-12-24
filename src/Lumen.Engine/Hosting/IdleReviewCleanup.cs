using Lumen.Engine.Sessions;

namespace Lumen.Engine.Hosting;

/// <summary>Lets go of what reviews nobody is looking at still hold, for as long as the engine runs.</summary>
public sealed partial class IdleReviewCleanup(
    PullRequestSessionManager sessions,
    SessionLifetime lifetime,
    TimeProvider time,
    ILogger<IdleReviewCleanup> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using PeriodicTimer timer = new(lifetime.CheckEvery, time);
        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false))
            {
                Check();
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
    }

    private void Check()
    {
        try
        {
            sessions.ReleaseIdle();
        }
#pragma warning disable CA1031 // A failed clean-up must never stop the engine; the next check tries again.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            LogFailed(logger, ex);
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Letting go of idle reviews failed")]
    private static partial void LogFailed(ILogger logger, Exception exception);
}
