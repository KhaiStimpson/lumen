using System.Diagnostics;
using System.Globalization;
using Lumen.Code.Symbols;
using Lumen.Contracts;
using Lumen.Domain;
using Lumen.Engine.Hosting;
using Lumen.Engine.Sessions;

namespace Lumen.Engine.Symbols;

/// <summary>
/// Builds a review's code workspace once its diff is published. It runs beside
/// triage and slicing, never before the diff; it reports under its own progress stage; a failure leaves the review
/// working and every symbol answer says why there are none.
/// </summary>
public partial class SymbolLoader(CodeWorkspaceOptions options, EngineWork work, TimeProvider time, ILogger<SymbolLoader> logger)
{
    /// <summary>The progress stage the app can watch while symbols load; SymbolsReady ends it.</summary>
    public const string Stage = "symbols";

    /// <summary>
    /// Starts loading the head's symbols. A workspace let go later is built again by the next question about it; whoever is
    /// watching sees that progress, but the review doesn't replay it.
    /// </summary>
    public SymbolSource Start(PullRequestSession session, Domain.PullRequestSnapshot snapshot, IPullRequestCheckout checkout)
    {
        CancellationToken ct = session.Cancellation;
        int headBuilds = 0, baseBuilds = 0;
        bool announced = false;
        SymbolSource source = SymbolSource.Start(
            build =>
            {
                bool first = Interlocked.Increment(ref headBuilds) == 1;
                return CountedAsync(() => BuildAsync(checkout, message => build.UnlessReplaced(() => Progress(session, message, replay: first)), build.Stop), build.Stop);
            },
            SymbolChange.From(snapshot.Files),
            build =>
            {
                bool first = Interlocked.Increment(ref baseBuilds) == 1;
                return CountedAsync(() => BuildBaseAsync(session.Key, checkout, message => build.UnlessReplaced(() => Progress(session, message, replay: first)), build.Stop), build.Stop);
            },
            SymbolChange.BaseOf(snapshot.Files),
            time,
            ex => LogFailed(logger, ex, session.Key),
            (workspace, problem, elapsed) =>
            {
                if (ct.IsCancellationRequested)
                {
                    return;
                }

                SymbolsReady ready = SymbolRequests.Ready(workspace, problem, elapsed);
                Progress(session, ready.Message, replay: !announced);
                session.Publish(new PullRequestEvent { SymbolsReady = ready });
                announced = true;
                if (workspace is not null)
                {
                    LogReady(logger, session.Key, workspace.Stats.Projects, workspace.Stats.Files, (long)elapsed.TotalMilliseconds);
                }
            });
        session.SetSymbols(source);
        return source;
    }

    /// <summary>
    /// Reads a workspace's views and scripts, which goes on after the workspace is handed over, and even after it is let go:
    /// nothing stops it, so no token here, and until it ends it holds all of the workspace.
    /// </summary>
    protected virtual Task ReadViewsAsync(CodeWorkspace workspace) => workspace.WebReadyAsync();

    /// <summary>A build counts as work until its views and scripts are read too.</summary>
    private async Task<CodeWorkspace> CountedAsync(Func<Task<CodeWorkspace>> build, CancellationToken ct)
    {
        using IDisposable building = work.Begin();
        CodeWorkspace workspace = await build().ConfigureAwait(false);
        if (!ct.IsCancellationRequested)
        {
            _ = CountedAsync(ReadViewsAsync(workspace));
        }

        return workspace;
    }

    private async Task CountedAsync(Task reading)
    {
        using IDisposable running = work.Begin();
        await reading.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
    }

    private async Task<CodeWorkspace> BuildAsync(IPullRequestCheckout checkout, Action<string> report, CancellationToken ct)
    {
        report("Loading symbols: listing files…");
        IReadOnlyList<string> paths = await checkout.ListHeadFilesAsync(ct).ConfigureAwait(false);
        CodeFiles files = new(checkout.RootPath, paths, (wanted, token) => checkout.ReadHeadFilesAsync(wanted, token))
        {
            ReadBytesAsync = (wanted, token) => checkout.ReadBinaryFilesAsync(wanted, fromBase: false, token),
        };
        Stopwatch read = Stopwatch.StartNew();
        string lastStep = "";
        InlineProgress progress = new(p =>
        {
            if (p.Step == lastStep)
            {
                return;
            }

            lastStep = p.Step;
            switch (p.Step)
            {
                case "reading":
                    report(string.Create(CultureInfo.InvariantCulture, $"Loading symbols: reading {p.Files:N0} C# files and {p.Projects} project files…"));
                    break;
                case "projects":
                    report(string.Create(CultureInfo.InvariantCulture, $"Loading symbols: finding references for {p.Projects}+ projects (files read in {SymbolRequests.Describe(read.Elapsed)})…"));
                    break;
            }
        });
        return await CodeWorkspace.BuildAsync(files, options, progress, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// The merge-base workspace, built on the first base request: listed with
    /// <c>git ls-tree</c> and read through one <c>git cat-file --batch</c>, never into the clone. Metadata references are
    /// shared with the head (process-wide); parsing is lazy, so files unchanged since the base cost nothing until asked.
    /// </summary>
    private async Task<CodeWorkspace> BuildBaseAsync(PullRequestKey key, IPullRequestCheckout checkout, Action<string> report, CancellationToken ct)
    {
        Stopwatch stopwatch = Stopwatch.StartNew();
        try
        {
            report("Loading base symbols: listing the merge-base's files…");
            IReadOnlyList<string> paths = await checkout.ListBaseFilesAsync(ct).ConfigureAwait(false)
                ?? throw new InvalidOperationException("this checkout can't list the merge-base's files");
            CodeFiles files = new(checkout.RootPath, paths, (wanted, token) => checkout.ReadBaseFilesAsync(wanted, token))
            {
                ReadBytesAsync = (wanted, token) => checkout.ReadBinaryFilesAsync(wanted, fromBase: true, token),
            };
            string lastStep = "";
            InlineProgress progress = new(p =>
            {
                if (p.Step == lastStep || p.Step != "reading")
                {
                    return;
                }

                lastStep = p.Step;
                report(string.Create(CultureInfo.InvariantCulture, $"Loading base symbols: reading {p.Files:N0} C# files and {p.Projects} project files…"));
            });
            CodeWorkspace workspace = await CodeWorkspace.BuildAsync(files, options, progress, ct).ConfigureAwait(false);
            report(string.Create(CultureInfo.InvariantCulture, $"Base symbols ready: {workspace.Stats.Files:N0} files in {workspace.Stats.Projects} project{(workspace.Stats.Projects == 1 ? "" : "s")} ({SymbolRequests.Describe(stopwatch.Elapsed)})."));
            LogBaseReady(logger, key, workspace.Stats.Projects, workspace.Stats.Files, stopwatch.ElapsedMilliseconds);
            return workspace;
        }
        catch (OperationCanceledException)
        {
            // Ends the "Loading base symbols" the app shows; a review replayed later must not look busy.
            report("Base symbols load when they are asked for.");
            throw;
        }
        catch (Exception ex)
        {
            report($"Base symbols aren't available: {ex.Message}.");
            throw;
        }
    }

    private static void Progress(PullRequestSession session, string message, bool replay) =>
        session.Publish(new PullRequestEvent { Progress = new AnalysisProgress { Stage = Stage, Message = message } }, replay);

    /// <summary>Reports synchronously, so progress events keep their order.</summary>
    private sealed class InlineProgress(Action<CodeWorkspaceProgress> report) : IProgress<CodeWorkspaceProgress>
    {
        public void Report(CodeWorkspaceProgress value) => report(value);
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "{PullRequest}: symbols ready ({Projects} projects, {Files} files) in {Elapsed} ms")]
    private static partial void LogReady(ILogger logger, PullRequestKey pullRequest, int projects, int files, long elapsed);

    [LoggerMessage(Level = LogLevel.Information, Message = "{PullRequest}: base symbols ready ({Projects} projects, {Files} files) in {Elapsed} ms")]
    private static partial void LogBaseReady(ILogger logger, PullRequestKey pullRequest, int projects, int files, long elapsed);

    [LoggerMessage(Level = LogLevel.Warning, Message = "{PullRequest}: symbols couldn't be loaded; the review goes on without them")]
    private static partial void LogFailed(ILogger logger, Exception exception, PullRequestKey pullRequest);
}
