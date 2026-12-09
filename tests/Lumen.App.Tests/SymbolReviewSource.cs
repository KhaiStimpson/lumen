using Lumen.App.Services;
using Lumen.Contracts;
using Lumen.Engine.Symbols;
using Lumen.Roslyn.Symbols;

#pragma warning disable CA2000 // Test sources hold only in-memory fixture data (their DisposeAsync is a no-op) and the window and view models live for one test.

namespace Lumen.App.Tests;

/// <summary>
/// Any review source (usually a fixture) whose symbol calls are answered by a real code workspace over a directory, the
/// way the engine answers them. For app tests of the editor's navigation: everything
/// else goes to <paramref name="inner"/>.
/// <code>
/// await using var source = await SymbolReviewSource.CreateAsync(new FixtureReviewSource(dir), SymbolReviewSource.FixtureHead);
/// </code>
/// </summary>
internal sealed class SymbolReviewSource(IReviewSource inner, SymbolSource symbols, string? headDirectory = null, string? baseDirectory = null) : IReviewSource
{
    /// <summary>tests/fixtures/razor-pages-app/head: the code the razor-pages-app-pr and -local fixtures review.</summary>
    public static string FixtureHead => Path.Combine(Lumen.TestSupport.FixtureRepository.FixtureDirectory, "head");

    /// <summary>tests/fixtures/razor-pages-app/base: the merge-base of the razor-pages-app-pr and -local fixtures.</summary>
    public static string FixtureBase => Path.Combine(Lumen.TestSupport.FixtureRepository.FixtureDirectory, "base");

    /// <summary>
    /// Builds the workspace for <paramref name="directory"/>. <paramref name="changedLines"/> marks paths (and their
    /// changed head lines) as part of the change; without it nothing is. With <paramref name="baseDirectory"/> the base
    /// side answers too (<paramref name="removedLines"/> marks its removed lines); without it base calls answer
    /// SIDE_NOT_AVAILABLE. Views, scripts and stylesheets are ready when this returns.
    /// </summary>
    public static async Task<SymbolReviewSource> CreateAsync(
        IReviewSource inner,
        string directory,
        IReadOnlyDictionary<string, IEnumerable<int>>? changedLines = null,
        string? baseDirectory = null,
        IReadOnlyDictionary<string, IEnumerable<int>>? removedLines = null)
    {
        CodeWorkspace workspace = await CodeWorkspace.BuildAsync(CodeFiles.FromDirectory(directory));
        await workspace.WebReadyAsync();
        SymbolChange change = changedLines is null ? SymbolChange.None : SymbolChange.Of(changedLines);
        CodeWorkspace? baseWorkspace = null;
        if (baseDirectory is not null)
        {
            baseWorkspace = await CodeWorkspace.BuildAsync(CodeFiles.FromDirectory(baseDirectory));
            await baseWorkspace.WebReadyAsync();
        }

        SymbolChange baseChange = removedLines is null ? SymbolChange.None : SymbolChange.Of(removedLines);
        return new SymbolReviewSource(inner, SymbolSource.Ready(workspace, change, baseWorkspace, baseChange), directory, baseDirectory);
    }

    /// <summary>
    /// A recorded fixture (e.g. razor-pages-app-pr) over <see cref="FixtureHead"/>, with every file of the fixture's diff
    /// part of the change and its added lines the changed lines, as the engine would mark them.
    /// </summary>
    /// <param name="withBase">Also answer the base side from <see cref="FixtureBase"/>, with the diff's removed lines marked.</param>
    /// <param name="headDirectory">The head's code in place of <see cref="FixtureHead"/> (a copy a test edited), same line numbers.</param>
    public static async Task<SymbolReviewSource> CreateForFixtureAsync(string fixtureDirectory, bool withBase = false, string? headDirectory = null)
    {
        FixtureReviewSource inner = new(fixtureDirectory);
        PullRequestRef pullRequest = new() { Owner = "contoso", Name = "shop", Number = 42 };
        Dictionary<string, IEnumerable<int>> changed = new(StringComparer.Ordinal);
        Dictionary<string, IEnumerable<int>> removed = new(StringComparer.Ordinal);
        foreach (string line in await File.ReadAllLinesAsync(Path.Combine(fixtureDirectory, "diffs.jsonl")))
        {
            if (line.Trim().Length == 0)
            {
                continue;
            }

            string path = System.Text.Json.JsonDocument.Parse(line).RootElement.GetProperty("path").GetString()!;
            FileDiff diff = await inner.GetFileDiffAsync(new GetFileDiffRequest { PullRequest = pullRequest, Path = path }, CancellationToken.None);
            changed[path] = [.. diff.Hunks.SelectMany(h => h.Lines).Where(l => l.Kind == DiffLineKind.Added).Select(l => l.NewNumber)];
            removed[path] = [.. diff.Hunks.SelectMany(h => h.Lines).Where(l => l.Kind == DiffLineKind.Removed).Select(l => l.OldNumber)];
        }

        return withBase
            ? await CreateAsync(inner, headDirectory ?? FixtureHead, changed, FixtureBase, removed)
            : await CreateAsync(inner, headDirectory ?? FixtureHead, changed);
    }

    /// <summary>The source everything but symbols goes to (the fixture, with its pending review and submissions).</summary>
    public IReviewSource Inner => inner;

    public string Description => inner.Description;

    public SymbolSource Symbols => symbols;

    // ---- symbols: the engine's own handlers over the workspace ----

    public Task<FileSymbols> GetFileSymbolsAsync(FileSymbolsRequest request, CancellationToken cancellationToken) =>
        SymbolRequests.GetFileSymbolsAsync(symbols, request, cancellationToken);

    public Task<SymbolDefinitions> GetDefinitionAsync(SymbolAtRequest request, CancellationToken cancellationToken) =>
        SymbolRequests.GetDefinitionAsync(symbols, request, cancellationToken);

    public Task<SymbolHover> GetHoverAsync(SymbolAtRequest request, CancellationToken cancellationToken) =>
        SymbolRequests.GetHoverAsync(symbols, request, cancellationToken);

    /// <summary>A test's own FindUsages stream (to hold a search open, say), in place of the engine's.</summary>
    public Func<FindUsagesRequest, CancellationToken, IAsyncEnumerable<UsagesUpdate>>? UsagesOverride { get; set; }

    public IAsyncEnumerable<UsagesUpdate> FindUsagesAsync(FindUsagesRequest request, CancellationToken cancellationToken) =>
        UsagesOverride?.Invoke(request, cancellationToken) ?? SymbolRequests.FindUsagesAsync(symbols, request, cancellationToken);

    public Task<SymbolSearchResults> SearchSymbolsAsync(SearchSymbolsRequest request, CancellationToken cancellationToken) =>
        SymbolRequests.SearchSymbolsAsync(symbols, request, cancellationToken);

    public Task<MemberLenses> GetMemberLensesAsync(MemberLensesRequest request, CancellationToken cancellationToken) =>
        SymbolRequests.GetMemberLensesAsync(symbols, request, cancellationToken);

    // ---- everything else: the inner source ----

    public IAsyncEnumerable<PullRequestEvent> WatchAsync(PullRequestRef pullRequest, bool refresh, CancellationToken cancellationToken) =>
        inner.WatchAsync(pullRequest, refresh, cancellationToken);

    public IAsyncEnumerable<PullRequestEvent> WatchAsync(WatchPullRequestRequest request, CancellationToken cancellationToken) =>
        inner.WatchAsync(request, cancellationToken);

    public Task<FileDiff> GetFileDiffAsync(GetFileDiffRequest request, CancellationToken cancellationToken) => inner.GetFileDiffAsync(request, cancellationToken);

    /// <summary>Head (and, with a base directory, base) text comes from the workspace's own directory (every file, changed or not), as the engine reads the checkout.</summary>
    public async Task<SourceFile> GetSourceFileAsync(PullRequestRef pullRequest, string path, CancellationToken cancellationToken, bool fromBase = false)
    {
        if ((fromBase ? baseDirectory : headDirectory) is { } directory && Path.Combine(directory, path) is var file && File.Exists(file))
        {
            return new SourceFile { Path = path, Text = await File.ReadAllTextAsync(file, cancellationToken), Exists = true };
        }

        return await inner.GetSourceFileAsync(pullRequest, path, cancellationToken, fromBase);
    }

    public Task<PostReviewCommentReply> PostCommentAsync(PostReviewCommentRequest request, CancellationToken cancellationToken) => inner.PostCommentAsync(request, cancellationToken);

    public Task SetFileViewedAsync(PullRequestRef pullRequest, string path, bool viewed, CancellationToken cancellationToken) =>
        inner.SetFileViewedAsync(pullRequest, path, viewed, cancellationToken);

    public Task<ReviewSettingsReply> GetReviewSettingsAsync(ReviewSettingsRequest request, CancellationToken cancellationToken) => inner.GetReviewSettingsAsync(request, cancellationToken);

    public Task<ReviewSettingsReply> UpdateReviewSettingsAsync(UpdateReviewSettingsRequest request, CancellationToken cancellationToken) =>
        inner.UpdateReviewSettingsAsync(request, cancellationToken);

    public Task<Inbox> ListInboxAsync(bool refresh, CancellationToken cancellationToken) => inner.ListInboxAsync(refresh, cancellationToken);

    public IAsyncEnumerable<Inbox> WatchInboxAsync(CancellationToken cancellationToken) => inner.WatchInboxAsync(cancellationToken);

    public Task<InboxSettings> GetInboxSettingsAsync(CancellationToken cancellationToken) => inner.GetInboxSettingsAsync(cancellationToken);

    public Task<InboxSettings> UpdateInboxSettingsAsync(InboxSettings settings, CancellationToken cancellationToken) => inner.UpdateInboxSettingsAsync(settings, cancellationToken);

    public Task<PullRequestDetails> GetPullRequestDetailsAsync(PullRequestRef pullRequest, bool refresh, CancellationToken cancellationToken) =>
        inner.GetPullRequestDetailsAsync(pullRequest, refresh, cancellationToken);

    public Task<DiffRange> GetDiffRangeAsync(GetDiffRangeRequest request, CancellationToken cancellationToken) => inner.GetDiffRangeAsync(request, cancellationToken);

    public Task<TimelineItem> PostIssueCommentAsync(PullRequestRef pullRequest, string body, CancellationToken cancellationToken) =>
        inner.PostIssueCommentAsync(pullRequest, body, cancellationToken);

    public Task<ReviewThread> ReplyToThreadAsync(PullRequestRef pullRequest, string threadId, string body, CancellationToken cancellationToken) =>
        inner.ReplyToThreadAsync(pullRequest, threadId, body, cancellationToken);

    public Task<ReviewThread> SetThreadResolvedAsync(PullRequestRef pullRequest, string threadId, bool resolved, CancellationToken cancellationToken) =>
        inner.SetThreadResolvedAsync(pullRequest, threadId, resolved, cancellationToken);

    public Task<PendingReview> GetPendingReviewAsync(PullRequestRef pullRequest, CancellationToken cancellationToken) => inner.GetPendingReviewAsync(pullRequest, cancellationToken);

    public Task<PendingReview> AddPendingCommentAsync(AddPendingCommentRequest request, CancellationToken cancellationToken) => inner.AddPendingCommentAsync(request, cancellationToken);

    public Task<PendingReview> UpdatePendingCommentAsync(PullRequestRef pullRequest, string commentId, string body, CancellationToken cancellationToken) =>
        inner.UpdatePendingCommentAsync(pullRequest, commentId, body, cancellationToken);

    public Task<PendingReview> DeletePendingCommentAsync(PullRequestRef pullRequest, string commentId, CancellationToken cancellationToken) =>
        inner.DeletePendingCommentAsync(pullRequest, commentId, cancellationToken);

    public Task<SubmitReviewReply> SubmitReviewAsync(SubmitReviewRequest request, CancellationToken cancellationToken) => inner.SubmitReviewAsync(request, cancellationToken);

    public Task<LocalBranches> ListLocalBranchesAsync(CancellationToken cancellationToken) => inner.ListLocalBranchesAsync(cancellationToken);

    public Task<MarksUpdated> SetMarkedAsync(SetMarkedRequest request, CancellationToken cancellationToken) => inner.SetMarkedAsync(request, cancellationToken);

    public Task<SinceLastLook> GetSinceLastLookAsync(PullRequestRef pullRequest, CancellationToken cancellationToken) => inner.GetSinceLastLookAsync(pullRequest, cancellationToken);

    public Task<SlicingReportReply> GetSlicingReportAsync(PullRequestRef pullRequest, CancellationToken cancellationToken) => inner.GetSlicingReportAsync(pullRequest, cancellationToken);

    public Task<ThreadChanges> GetThreadChangesAsync(PullRequestRef pullRequest, CancellationToken cancellationToken) => inner.GetThreadChangesAsync(pullRequest, cancellationToken);

    public Task<RequestReviewersReply> RequestReviewersAsync(PullRequestRef pullRequest, IReadOnlyList<string> logins, CancellationToken cancellationToken) =>
        inner.RequestReviewersAsync(pullRequest, logins, cancellationToken);

    public async ValueTask DisposeAsync()
    {
        symbols.Dispose();
        await inner.DisposeAsync();
    }
}
