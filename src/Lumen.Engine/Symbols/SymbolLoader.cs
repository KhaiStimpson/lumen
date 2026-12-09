using System.Diagnostics;
using System.Globalization;
using Lumen.Contracts;
using Lumen.Domain;
using Lumen.Engine.Sessions;
using Lumen.Roslyn.Symbols;

namespace Lumen.Engine.Symbols;

/// <summary>
/// Builds a review's code workspace once its diff is published. It runs beside
/// triage and slicing, never before the diff; it reports under its own progress stage; a failure leaves the review
/// working and every symbol answer says why there are none.
/// </summary>
public sealed partial class SymbolLoader(CodeWorkspaceOptions options, ILogger<SymbolLoader> logger)
{
    /// <summary>The progress stage the app can watch while symbols load; SymbolsReady ends it.</summary>
    public const string Stage = "symbols";

    public SymbolSource Start(PullRequestSession session, Domain.PullRequestSnapshot snapshot, IPullRequestCheckout checkout)
    {
        CancellationToken ct = session.Cancellation;
        SymbolChange change = SymbolChange.From(snapshot.Files);
        Stopwatch stopwatch = Stopwatch.StartNew();
        SymbolSource source = SymbolSource.Start(
            () => BuildAsync(session, checkout, ct),
            change,
            ex => LogFailed(logger, ex, session.Key),
            () => BuildBaseAsync(session, checkout, ct),
            SymbolChange.BaseOf(snapshot.Files));
        session.Symbols = source;
        _ = source.Completion.ContinueWith(
            async t =>
            {
                CodeWorkspace? workspace = await t.ConfigureAwait(false);
                if (ct.IsCancellationRequested)
                {
                    return;
                }

                SymbolsReady ready = SymbolRequests.Ready(workspace, source.Problem, stopwatch.Elapsed);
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
        IReadOnlyList<string> paths = await checkout.ListHeadFilesAsync(ct).ConfigureAwait(false);
        CodeFiles files = new CodeFiles(checkout.RootPath, paths, (wanted, token) => checkout.ReadHeadFilesAsync(wanted, token))
        {
            ReadBytesAsync = (wanted, token) => checkout.ReadBinaryFilesAsync(wanted, fromBase: false, token),
        };
        Stopwatch read = Stopwatch.StartNew();
        string lastStep = "";
        InlineProgress progress = new InlineProgress(p =>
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

    /// <summary>
    /// The merge-base workspace, built on the first base request: listed with
    /// <c>git ls-tree</c> and read through one <c>git cat-file --batch</c>, never into the clone. Metadata references are
    /// shared with the head (process-wide); parsing is lazy, so files unchanged since the base cost nothing until asked.
    /// </summary>
    private async Task<CodeWorkspace> BuildBaseAsync(PullRequestSession session, IPullRequestCheckout checkout, CancellationToken ct)
    {
        Stopwatch stopwatch = Stopwatch.StartNew();
        try
        {
            Progress(session, "Loading base symbols: listing the merge-base's files…");
            IReadOnlyList<string> paths = await checkout.ListBaseFilesAsync(ct).ConfigureAwait(false)
                ?? throw new InvalidOperationException("this checkout can't list the merge-base's files");
            CodeFiles files = new CodeFiles(checkout.RootPath, paths, (wanted, token) => checkout.ReadBaseFilesAsync(wanted, token))
            {
                ReadBytesAsync = (wanted, token) => checkout.ReadBinaryFilesAsync(wanted, fromBase: true, token),
            };
            string lastStep = "";
            InlineProgress progress = new InlineProgress(p =>
            {
                if (p.Step == lastStep || p.Step != "reading")
                {
                    return;
                }

                lastStep = p.Step;
                Progress(session, string.Create(CultureInfo.InvariantCulture, $"Loading base symbols: reading {p.Files:N0} C# files and {p.Projects} project files…"));
            });
            CodeWorkspace workspace = await CodeWorkspace.BuildAsync(files, options, progress, ct).ConfigureAwait(false);
            Progress(session, string.Create(CultureInfo.InvariantCulture, $"Base symbols ready: {workspace.Stats.Files:N0} files in {workspace.Stats.Projects} project{(workspace.Stats.Projects == 1 ? "" : "s")} ({SymbolRequests.Describe(stopwatch.Elapsed)})."));
            LogBaseReady(logger, session.Key, workspace.Stats.Projects, workspace.Stats.Files, stopwatch.ElapsedMilliseconds);
            return workspace;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Progress(session, $"Base symbols aren't available: {ex.Message}.");
            throw;
        }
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

    [LoggerMessage(Level = LogLevel.Information, Message = "{PullRequest}: base symbols ready ({Projects} projects, {Files} files) in {Elapsed} ms")]
    private static partial void LogBaseReady(ILogger logger, PullRequestKey pullRequest, int projects, int files, long elapsed);

    [LoggerMessage(Level = LogLevel.Warning, Message = "{PullRequest}: symbols couldn't be loaded; the review goes on without them")]
    private static partial void LogFailed(ILogger logger, Exception exception, PullRequestKey pullRequest);
}
