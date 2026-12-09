using Grpc.Core;
using Lumen.Contracts;
using Lumen.Domain;
using Lumen.Engine.Sessions;
using Lumen.Roslyn.Slicing;
using Lumen.Roslyn.Slicing.Report;

namespace Lumen.Engine.Overhaul;

/// <summary>
/// One slicing run as the anonymized report needs it: the link graph (null when the slices came from the cache), the
/// result (fallbacks included) and how long each step took.
/// </summary>
public sealed record SlicingRun(LinkGraph? Graph, SliceResult Result, SliceRunTimes Times)
{
    /// <summary>The engine's progress wording for a step → the report's step name.</summary>
    public static string Step(string stage) => stage switch
    {
        "reading the repository" => "Index",
        "linking files" => "Links",
        "grouping changes" => "Slicing",
        _ => "",
    };
}

/// <summary>
/// The anonymized slicing report for an open review. It is built from
/// what the session already holds, checked for leaks, and handed to the app, which shows it before the user saves it.
/// Nothing here writes a file or uses the network.
/// </summary>
public static class SlicingReports
{
    public static async Task<SlicingReportReply> ExportAsync(PullRequestSession session, CancellationToken cancellationToken)
    {
        if (session.Snapshot is not { } snapshot || session.SliceRun is not { } run || (session.Index is null && session.Checkout is null))
        {
            throw new RpcException(new Status(StatusCode.FailedPrecondition, "The slices aren't ready yet: export the report once slicing has finished."));
        }

        // Slices from the cache came without reading the repository: read it now.
        RepositoryIndex index = session.Index ??= await OverhaulAnalysis.BuildIndexAsync(session.Checkout!, cancellationToken).ConfigureAwait(false);

        // A cached result has no graph with it: build it again from the index (no slicing, no git).
        LinkGraph graph = run.Graph ?? await Task.Run(() => LinkResolver.Build(index), cancellationToken).ConfigureAwait(false);
        List<ChangedFileFacts> facts = Slicer.Facts(snapshot, session.Triage);
        IReadOnlyDictionary<string, string>? views = null;
        if (session.Checkout is { } checkout)
        {
            try
            {
                views = await checkout.ReadHeadFilesAsync([.. index.Razor.Keys], cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // The section counts are left out (-1) rather than failing the report.
            }
        }

        (string? symbolsStatus, Roslyn.Symbols.ResolutionSurvey? survey) = await SurveySymbolsAsync(session, cancellationToken).ConfigureAwait(false);
        SlicingReportInput input = new SlicingReportInput(graph, facts, run.Result)
        {
            Target = session.Target is LocalBranchTarget ? "LocalBranch" : "PullRequest",
            Times = run.Times,
            ViewTexts = views,
            Symbols = survey,
            SymbolsStatus = symbolsStatus,
        };
        SlicingReportExport export = await Task.Run(() => SlicingReportWriter.Export(input, NamesOutsideTheIndex(session)), cancellationToken).ConfigureAwait(false);
        SlicingReportReply reply = new SlicingReportReply
        {
            Passed = export.Passed,
            Text = export.Text,
            SuggestedFileName = SlicingReportWriter.SuggestedFileName(DateTimeOffset.Now),
        };
        if (export.Leak is { } leak)
        {
            reply.LeakField = leak.Field;
            reply.LeakToken = leak.Token;
            reply.LeakProblem = leak.Problem;
        }

        return reply;
    }

    /// <summary>How long binding every file may take before the report's symbol figures are a sample.</summary>
    public static TimeSpan SymbolSurveyBudget { get; set; } = TimeSpan.FromMinutes(1);

    /// <summary>
    /// Symbol resolution figures when the workspace is built: every file is bound (within a budget) only now, when the
    /// user asks for the report, so loading symbols stays lazy. Not waited for when it is still loading.
    /// </summary>
    private static async Task<(string Status, Roslyn.Symbols.ResolutionSurvey? Survey)> SurveySymbolsAsync(PullRequestSession session, CancellationToken ct)
    {
        if (session.Symbols is not { } symbols || !symbols.Completion.IsCompleted)
        {
            return ("NotLoaded", null);
        }

        if (await symbols.Completion.ConfigureAwait(false) is not { } workspace)
        {
            return ("NotAvailable", null);
        }

        try
        {
            return ("Ready", await Roslyn.Symbols.ResolutionSurvey.RunAsync(workspace, SymbolSurveyBudget, ct).ConfigureAwait(false));
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return ("NotAvailable", null);
        }
    }

    /// <summary>Names the index doesn't hold that must not appear either: repository, branches, title, authors, clone path.</summary>
    private static List<string> NamesOutsideTheIndex(PullRequestSession session)
    {
        List<string> names = new List<string> { session.Key.Repository.Owner, session.Key.Repository.Name };
        if (session.Snapshot is { } snapshot)
        {
            PullRequestMetadata m = snapshot.Metadata;
            names.AddRange([m.Title, m.Author, m.BaseRef, m.HeadRef, m.Url, m.Body ?? ""]);
        }

        if (session.Target is LocalBranchTarget local)
        {
            names.AddRange([local.ClonePath, local.BaseRef, local.HeadRef ?? ""]);
        }

        if (session.Checkout is { } checkout)
        {
            names.Add(checkout.RootPath);
        }

        foreach (Domain.CommitInfo commit in session.Details?.Commits ?? [])
        {
            names.AddRange([commit.Message, commit.Author]);
        }

        return names;
    }
}
