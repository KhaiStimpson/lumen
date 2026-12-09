using Avalonia.Headless;
using Avalonia.Threading;
using Lumen.App.Services;
using Lumen.App.ViewModels;
using Lumen.Contracts;

namespace Lumen.App.Tests;

/// <summary>
/// The synthetic contoso/shop#42 session (the Razor Pages fixture's change as a pull request under review, with its
/// conversation, commits, checks and threads, but no slices), and helpers to drive it on the Avalonia dispatcher.
/// </summary>
internal static class Fixture
{
    public const string Reference = "contoso/shop#42";

    /// <summary>The file the tests start on: a new service with a resolved thread.</summary>
    public const string TopPointPath = "src/Shop.Web/Services/DashboardService.cs";

    public static string DirectoryPath => Path.Combine(AppContext.BaseDirectory, "fixtures", "contoso-shop-42");

    public static PullRequestRef PullRequest => new() { Owner = "contoso", Name = "shop", Number = 42 };

    public static FixtureReviewSource CreateSource() => new(DirectoryPath);

    /// <summary>
    /// A refactor of the Razor Pages app run through the engine offline (contoso/shop#43): a type renamed across files
    /// (one of them changed only by the rename), a type moved to its own file, and one behaviour change.
    /// </summary>
    public static FixtureReviewSource CreateRefactorSource() => new(Path.Combine(AppContext.BaseDirectory, "fixtures", "contoso-shop-refactor"));

    /// <summary>Starts a view model over the fixture and waits for the analysis to complete.</summary>
    public static async Task<PullRequestViewModel> LoadAsync(IReviewSource source)
    {
        PullRequestViewModel pr = new(source, PullRequest);
        pr.Start();
        await WaitUntilAsync(() => !pr.IsAnalysing);
        Assert.Null(pr.Error);
        return pr;
    }

    /// <summary>Runs dispatcher jobs and render ticks until <paramref name="condition"/> holds.</summary>
    public static async Task WaitUntilAsync(Func<bool> condition, TimeSpan? timeout = null)
    {
        DateTime deadline = DateTime.UtcNow + (timeout ?? TimeSpan.FromSeconds(20));
        while (!condition())
        {
            if (DateTime.UtcNow > deadline)
            {
                throw new TimeoutException("Condition was not met in time.");
            }

            await PumpAsync(1);
        }
    }

    /// <summary>
    /// Runs dispatcher jobs and render ticks until at least <paramref name="duration"/> has passed, so a dispatcher
    /// timer of that interval has had its chance to fire: for checking that something holds, not for waiting on it.
    /// </summary>
    public static async Task PumpForAsync(TimeSpan duration)
    {
        System.Diagnostics.Stopwatch stopwatch = System.Diagnostics.Stopwatch.StartNew();
        while (stopwatch.Elapsed < duration)
        {
            await PumpAsync(1);
        }

        await PumpAsync(1);
    }

    /// <summary>Runs what is already queued on the dispatcher, and one render tick, without waiting on the clock.</summary>
    public static void RunQueuedWork()
    {
        Dispatcher.UIThread.RunJobs();
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        Dispatcher.UIThread.RunJobs();
    }

    /// <summary>Lets queued work (async continuations, layout, animations) run for a few frames.</summary>
    public static async Task PumpAsync(int frames = 5)
    {
        for (int i = 0; i < frames; i++)
        {
            Dispatcher.UIThread.RunJobs();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            await Task.Delay(10);
            Dispatcher.UIThread.RunJobs();
        }
    }
}
