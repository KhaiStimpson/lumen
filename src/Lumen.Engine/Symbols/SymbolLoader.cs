using System.Diagnostics;
using System.Globalization;
using Lumen.Contracts;
using Lumen.Domain;
using Lumen.Engine.Sessions;
using Lumen.Roslyn.Symbols;

namespace Lumen.Engine.Symbols;

/// <summary>
/// Builds a review's code workspace once its diff is published (docs/code-area.md, part 2, "Lifecycle"). It runs beside
/// triage and slicing, never before the diff; it reports under its own progress stage; a failure leaves the review
/// working and every symbol answer says why there are none.
/// </summary>
public sealed partial class SymbolLoader(CodeWorkspaceOptions options, ILogger<SymbolLoader> logger)
{
    /// <summary>The progress stage the app can watch while symbols load; SymbolsReady ends it.</summary>
    public const string Stage = "symbols";

    public SymbolSource Start(PullRequestSession session, Domain.PullRequestSnapshot snapshot, IPullRequestCheckout checkout)
    {
        var ct = session.Cancellation;
        var change = SymbolChange.From(snapshot.Files);
        var stopwatch = Stopwatch.StartNew();
        var source = SymbolSource.Start(
            () => BuildAsync(session, checkout, ct),
            change,
            ex => LogFailed(logger, ex, session.Key));
        session.Symbols = source;
        _ = source.Completion.ContinueWith(
            async t =>
            {
                var workspace = await t.ConfigureAwait(false);
                if (ct.IsCancellationRequested)
                {
                    return;
                }

                var ready = SymbolRequests.Ready(workspace, source.Problem, stopwatch.Elapsed);
                Progress(session, ready.Message);
                session.Publish(new PullRequestEvent { SymbolsReady = ready });
                if (workspace is not null)
                {
                    LogReady(logger, session.Key, workspace.Stats.Projects, workspace.Stats.Files, stopwatch.ElapsedMilliseconds);
                }
            },
            CancellationToken.None,
            TaskContinuationOptions.None,
            TaskScheduler.Default).Unwrap();
        return source;
    }

    private async Task<CodeWorkspace> BuildAsync(PullRequestSession session, IPullRequestCheckout checkout, CancellationToken ct)
    {
        Progress(session, "Loading symbols: listing files…");
        var paths = await checkout.ListHeadFilesAsync(ct).ConfigureAwait(false);
        var files = new CodeFiles(checkout.RootPath, paths, (wanted, token) => checkout.ReadHeadFilesAsync(wanted, token));
        var read = Stopwatch.StartNew();
        var lastStep = "";
        var progress = new InlineProgress(p =>
        {
            if (p.Step == lastStep)
            {
                return;
            }

            lastStep = p.Step;
            switch (p.Step)
            {
                case "reading":
                    Progress(session, string.Create(CultureInfo.InvariantCulture, $"Loading symbols: reading {p.Files:N0} C# files and {p.Projects} project files…"));
                    break;
                case "projects":
                    Progress(session, string.Create(CultureInfo.InvariantCulture, $"Loading symbols: finding references for {p.Projects}+ projects (files read in {SymbolRequests.Describe(read.Elapsed)})…"));
                    break;
            }
        });
        return await CodeWorkspace.BuildAsync(files, options, progress, ct).ConfigureAwait(false);
    }

    private static void Progress(PullRequestSession session, string message) =>
        session.Publish(new PullRequestEvent { Progress = new AnalysisProgress { Stage = Stage, Message = message } });

    /// <summary>Reports synchronously, so progress events keep their order.</summary>
    private sealed class InlineProgress(Action<CodeWorkspaceProgress> report) : IProgress<CodeWorkspaceProgress>
    {
        public void Report(CodeWorkspaceProgress value) => report(value);
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "{PullRequest}: symbols ready ({Projects} projects, {Files} files) in {Elapsed} ms")]
    private static partial void LogReady(ILogger logger, PullRequestKey pullRequest, int projects, int files, long elapsed);

    [LoggerMessage(Level = LogLevel.Warning, Message = "{PullRequest}: symbols couldn't be loaded; the review goes on without them")]
    private static partial void LogFailed(ILogger logger, Exception exception, PullRequestKey pullRequest);
}
