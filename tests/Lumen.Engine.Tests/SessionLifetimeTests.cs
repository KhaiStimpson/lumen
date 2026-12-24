using System.Runtime.CompilerServices;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Grpc.Core;
using Lumen.Code.Symbols;
using Lumen.Contracts;
using Lumen.Domain;
using Lumen.Engine.Sessions;
using Lumen.Engine.Symbols;
using Lumen.TestSupport;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Lumen.Engine.Tests;

/// <summary>What reviews nobody is looking at let go of, and that every call still answers afterwards.</summary>
public sealed class SessionLifetimeTests : IAsyncLifetime
{
    private const string ExportService = "src/Shop.Web/Services/InvoiceExportService.cs";
    private const string EditModel = "src/Shop.Web/Pages/Orders/Edit.cshtml.cs";
    private const string EditView = "src/Shop.Web/Pages/Orders/Edit.cshtml";
    private const int ReviewsKept = 3;
    private static readonly TimeSpan CodeGone = new SessionLifetime().KeepCodeFor + TimeSpan.FromSeconds(1);
    private static readonly TimeSpan ReviewGone = new SessionLifetime().KeepReviewFor + TimeSpan.FromSeconds(1);

    private readonly EngineSession _engine = new();
    private readonly ShiftedTime _time = new();
    private readonly Lazy<FixtureRepository> _repo = new(() => FixtureRepository.Create());

    private ReviewEngine.ReviewEngineClient Client => _engine.Client;

    private PullRequestSessionManager Sessions => _engine.Services.GetRequiredService<PullRequestSessionManager>();

    private WatchPullRequestRequest Local => new() { Local = new LocalBranchRef { ClonePath = _repo.Value.Root, BaseRef = "main", HeadRef = FixtureRepository.HeadBranch } };

    // Looked at only when a test says so.
    public async ValueTask InitializeAsync() => await StartAsync(TimeSpan.FromDays(1));

    public async ValueTask DisposeAsync()
    {
        await _engine.DisposeAsync();
        if (_repo.IsValueCreated)
        {
            _repo.Value.Dispose();
        }
    }

    [Fact]
    public async Task AReviewThatWasLeftLetsItsCodeGoAndEveryCallStillAnswersTheSame()
    {
        PullRequestRef pr = await OpenAndLeaveAsync(Local);
        IReadOnlyList<string> before = await AnswersAsync(pr);
        (WeakReference head, WeakReference @base) = Workspaces(pr);
        Assert.True(head.IsAlive && @base.IsAlive);

        Sessions.ReleaseIdle();
        Assert.True(IsLoaded(pr), "It was left only just now.");

        _time.Advance(CodeGone);
        Sessions.ReleaseIdle();

        Assert.False(IsLoaded(pr));
        Assert.NotNull(Sessions.Find(Key(pr)));
        await CollectedAsync(head);
        await CollectedAsync(@base);
        Assert.Equal(before, await AnswersAsync(pr));
        Assert.True(IsLoaded(pr));
    }

    [Fact]
    public async Task TheSlicingReportIsTheSameAfterTheCodeWasLetGo()
    {
        PullRequestRef pr = await OpenAndLeaveAsync(Local);
        SlicingReportReply before = await Client.GetSlicingReportAsync(new GetSlicingReportRequest { PullRequest = pr });
        _time.Advance(CodeGone);
        Sessions.ReleaseIdle();

        SlicingReportReply after = await Client.GetSlicingReportAsync(new GetSlicingReportRequest { PullRequest = pr });

        Assert.True(after.Passed, $"{after.LeakField}: {after.LeakToken} {after.LeakProblem}");
        Assert.Contains("\"Ready\"", after.Text, StringComparison.Ordinal);
        Assert.Equal(Figures(before.Text), Figures(after.Text));
    }

    [Fact]
    public async Task AWatchedReviewKeepsItsHeadHoweverLongItIsOpenAndOnlyAnUnusedBaseGoes()
    {
        using CancellationTokenSource cts = new(TimeSpan.FromSeconds(90));
        using AsyncServerStreamingCall<PullRequestEvent> watch = Client.WatchPullRequest(Local, cancellationToken: cts.Token);
        PullRequestRef pr = await UntilReadyAsync(watch, cts.Token);
        IReadOnlyList<string> before = await AnswersAsync(pr);
        PullRequestSession session = Sessions.Find(Key(pr))!;
        CodeWorkspace? head = await session.Symbols!.Completion;

        _time.Advance(TimeSpan.FromMinutes(9));
        Sessions.ReleaseIdle();
        Assert.NotNull(session.Symbols.BaseCompletion);

        _time.Advance(TimeSpan.FromHours(12));
        Sessions.ReleaseIdle();

        Assert.Same(session, Sessions.Find(Key(pr)));
        Assert.Same(head, await session.Symbols.Completion);
        Assert.Null(session.Symbols.BaseCompletion);
        Assert.Equal(before, await AnswersAsync(pr));

        // Still attached: a mark made now reaches the watcher.
        await Client.SetMarkedAsync(new SetMarkedRequest { PullRequest = pr, Units = { EditModel }, Marked = true });
        while (await watch.ResponseStream.MoveNext(cts.Token))
        {
            if (watch.ResponseStream.Current.MarksUpdated is { Marks.Count: > 0 })
            {
                return;
            }
        }

        Assert.Fail("The watch ended.");
    }

    [Fact]
    public async Task AWatchedReviewKeepsItsWorkspacesButNotWhatOldQuestionsCompiled()
    {
        using CancellationTokenSource cts = new(TimeSpan.FromSeconds(90));
        using AsyncServerStreamingCall<PullRequestEvent> watch = Client.WatchPullRequest(Local, cancellationToken: cts.Token);
        PullRequestRef pr = await UntilReadyAsync(watch, cts.Token);
        IReadOnlyList<string> before = await AnswersAsync(pr);
        SymbolSource symbols = Sessions.Find(Key(pr))!.Symbols!;
        CodeWorkspace head = (await symbols.Completion)!;
        CodeWorkspace @base = (await symbols.BaseCompletion!)!;
        await head.WebReadyAsync(cts.Token);
        await @base.WebReadyAsync(cts.Token);
        (WeakReference compiledHead, WeakReference compiledBase) = Workspaces(pr);

        _time.Advance(new SessionLifetime().KeepCompiledFor + TimeSpan.FromSeconds(1));
        Sessions.ReleaseIdle();

        await CollectedAsync(compiledHead);
        await CollectedAsync(compiledBase);
        Assert.Same(head, await symbols.Completion);
        Assert.Same(@base, await symbols.BaseCompletion!);
        Assert.Equal(before, await AnswersAsync(pr));
    }

    [Fact]
    public async Task OnlyTheReviewJustLeftKeepsItsCode()
    {
        PullRequestRef first = await OpenAndLeaveAsync(PullRequest(1));
        PullRequestRef second = await OpenAndLeaveAsync(PullRequest(2));
        PullRequestRef third = await OpenAndLeaveAsync(PullRequest(3));

        Assert.False(IsLoaded(first), "Opening the third let the first go.");
        Assert.True(IsLoaded(second) && IsLoaded(third));

        Sessions.ReleaseIdle();

        Assert.False(IsLoaded(second));
        Assert.True(IsLoaded(third));
    }

    [Fact]
    public async Task GoingBackToAReviewLoadsItsSymbolsAgainWithoutBeingAsked()
    {
        PullRequestRef pr = await OpenAndLeaveAsync(Local);
        _time.Advance(CodeGone);
        Sessions.ReleaseIdle();

        using CancellationTokenSource cts = new(TimeSpan.FromSeconds(90));
        using AsyncServerStreamingCall<PullRequestEvent> watch = Client.WatchPullRequest(Local, cancellationToken: cts.Token);
        await UntilReadyAsync(watch, cts.Token);

        Assert.NotNull(await Sessions.Find(Key(pr))!.Symbols!.Completion.WaitAsync(cts.Token));
    }

    [Fact]
    public async Task AReviewLeftForHoursIsClosedAndStartsAgainForAnyCall()
    {
        PullRequestRef pr = await OpenAndLeaveAsync(Local);
        IReadOnlyList<string> before = await AnswersAsync(pr);
        _time.Advance(ReviewGone);
        Sessions.ReleaseIdle();
        Assert.Null(Sessions.Find(Key(pr)));

        // At once: they all wait for the one load.
        Task<IReadOnlyList<string>> answers = AnswersAsync(pr);
        Task<MarksUpdated> mark = Client.SetMarkedAsync(new SetMarkedRequest { PullRequest = pr, Units = { EditModel }, Marked = true }).ResponseAsync;
        Task<SlicingReportReply> report = Client.GetSlicingReportAsync(new GetSlicingReportRequest { PullRequest = pr }).ResponseAsync;

        Assert.Equal(before, await answers);
        Assert.Equal(EditModel, Assert.Single((await mark).Marks).Unit);
        Assert.True((await report).Passed);
    }

    [Fact]
    public async Task AClosedPullRequestStillTakesCommentsAndReviews()
    {
        PullRequestRef pr = await OpenAndLeaveAsync(PullRequest(42));
        _time.Advance(ReviewGone);
        Sessions.ReleaseIdle();
        Assert.Null(Sessions.Find(Key(pr)));

        Contracts.PendingReview pending = await Client.AddPendingCommentAsync(new AddPendingCommentRequest { PullRequest = pr, Path = WorkerScenario.NewWorkerPath, Line = 3, Body = "Why a worker?" });
        Assert.Single(pending.Comments);
        SubmitReviewReply submitted = await Client.SubmitReviewAsync(new SubmitReviewRequest { PullRequest = pr, Event = Contracts.ReviewEvent.Comment, Body = "One question." });

        Assert.Equal(WorkerScenario.HeadSha, submitted.HeadSha);
    }

    [Fact]
    public async Task ACallAboutAClosedReviewThatHasChangedSinceIsRefusedUntilItIsOpened()
    {
        PullRequestRef pr = await OpenAndLeaveAsync(Local);
        _time.Advance(ReviewGone);
        Sessions.ReleaseIdle();
        _repo.Value.Git("checkout", "-q", FixtureRepository.HeadBranch);
        _repo.Value.Git("commit", "-q", "--allow-empty", "-m", "Another commit");
        SetMarkedRequest mark = new() { PullRequest = pr, Units = { EditModel }, Marked = true };

        for (int attempt = 0; attempt < 2; attempt++)
        {
            RpcException error = await Assert.ThrowsAsync<RpcException>(async () => await Client.SetMarkedAsync(mark));
            Assert.Equal(StatusCode.FailedPrecondition, error.StatusCode);
            Assert.Contains("has changed since", error.Status.Detail, StringComparison.Ordinal);
        }

        await OpenAndLeaveAsync(Local);
        Assert.Single((await Client.SetMarkedAsync(mark)).Marks);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ACommitOnlyARefusedCallLoadedIsStillNewWhenTheReviewIsOpened(bool letGoAgain)
    {
        PullRequestRef pr = await OpenAndLeaveAsync(Local);
        string seen = _repo.Value.HeadSha;
        _time.Advance(ReviewGone);
        Sessions.ReleaseIdle();
        _repo.Value.Git("checkout", "-q", FixtureRepository.HeadBranch);
        _repo.Value.Git("commit", "-q", "--allow-empty", "-m", "Another commit");
        SetMarkedRequest mark = new() { PullRequest = pr, Units = { EditModel }, Marked = true };
        await Assert.ThrowsAsync<RpcException>(async () => await Client.SetMarkedAsync(mark));
        await UntilAsync(() => Sessions.Find(Key(pr)) is { IsFinished: true });
        if (letGoAgain)
        {
            _time.Advance(ReviewGone);
            Sessions.ReleaseIdle();
            Assert.Null(Sessions.Find(Key(pr)));
            await Assert.ThrowsAsync<RpcException>(async () => await Client.SetMarkedAsync(mark));
        }

        await OpenAndLeaveAsync(Local);
        SinceLastLook since = await Client.GetSinceLastLookAsync(new GetSinceLastLookRequest { PullRequest = pr });
        Assert.Equal(seen, since.OldHeadSha);

        // Opened now, so it is the last look from here on.
        IPullRequestVisitStore visits = _engine.Services.GetRequiredService<IPullRequestVisitStore>();
        ReviewTarget target = Sessions.Find(Key(pr))!.Target;
        string? opened = null;
        for (int i = 0; i < 100 && opened != since.NewHeadSha; i++)
        {
            await Task.Delay(50);
            opened = (await visits.GetVisitAsync(target, CancellationToken.None))?.LastOpenedHead;
        }

        Assert.Equal(since.NewHeadSha, opened);
    }

    [Fact]
    public async Task AWatchCountsFromItsFirstReadUntilItIsDisposed()
    {
        PullRequestRef pr = await OpenAndLeaveAsync(PullRequest(42));
        IAsyncEnumerator<PullRequestEvent> unread = Sessions.Watch(new PullRequestTarget(Key(pr)), refresh: false, CancellationToken.None).GetAsyncEnumerator();
        await unread.DisposeAsync();
        Assert.Equal(0, Sessions.Find(Key(pr))!.SubscriberCount);

        await using (IAsyncEnumerator<PullRequestEvent> events = Sessions.Watch(new PullRequestTarget(Key(pr)), refresh: false, CancellationToken.None).GetAsyncEnumerator())
        {
            Assert.True(await events.MoveNextAsync());
            _time.Advance(ReviewGone);
            Sessions.ReleaseIdle();
            Assert.Equal(1, Sessions.Find(Key(pr))!.SubscriberCount);
        }

        _time.Advance(ReviewGone);
        Sessions.ReleaseIdle();
        Assert.Null(Sessions.Find(Key(pr)));
    }

    [Fact]
    public async Task ClosingAReviewDoesNotCountAsALookAtItsChanges()
    {
        PullRequestRef pr = await OpenAndLeaveAsync(Local);
        string first = _repo.Value.HeadSha;
        _repo.Value.Git("checkout", "-q", FixtureRepository.HeadBranch);
        _repo.Value.Git("commit", "-q", "--allow-empty", "-m", "Another commit");
        WatchPullRequestRequest refresh = Local;
        refresh.Refresh = true;
        await OpenAndLeaveAsync(refresh);
        SinceLastLook before = await Client.GetSinceLastLookAsync(new GetSinceLastLookRequest { PullRequest = pr });
        Assert.Equal(first, before.OldHeadSha);

        _time.Advance(ReviewGone);
        Sessions.ReleaseIdle();
        Assert.Null(Sessions.Find(Key(pr)));
        await OpenAndLeaveAsync(Local);

        Assert.Equal(before, await Client.GetSinceLastLookAsync(new GetSinceLastLookRequest { PullRequest = pr }));
    }

    [Fact]
    public async Task OnlySoManyReviewsStayLoaded()
    {
        List<PullRequestRef> opened = [];
        for (int number = 1; number <= ReviewsKept + 2; number++)
        {
            opened.Add(await OpenAndLeaveAsync(PullRequest(number)));
        }

        Sessions.ReleaseIdle();

        Assert.Equal(opened.Skip(2), opened.Where(pr => Sessions.Find(Key(pr)) is not null));
    }

    [Fact]
    public async Task TheEngineLetsGoOnItsOwn()
    {
        await using EngineSession engine = new();
        await engine.StartAsync(workspace: engine.WorkerWorkspace(), configure: services => Configure(services, TimeSpan.FromMilliseconds(20)));
        using CancellationTokenSource cts = new(TimeSpan.FromSeconds(60));
        using (AsyncServerStreamingCall<PullRequestEvent> watch = engine.Client.WatchPullRequest(PullRequest(42), cancellationToken: cts.Token))
        {
            await UntilReadyAsync(watch, cts.Token);
        }

        PullRequestSessionManager sessions = engine.Services.GetRequiredService<PullRequestSessionManager>();
        PullRequestKey key = new(new RepositoryRef("acme", "billing"), 42);
        await UntilAsync(() => sessions.Find(key)!.SubscriberCount == 0);
        _time.Advance(ReviewGone);

        await UntilAsync(() => sessions.Find(key) is null);
    }

    [Fact]
    public async Task OnlyTheLastOfEachStateIsReplayed()
    {
        PullRequestSession session = new(new PullRequestTarget(new PullRequestKey(new RepositoryRef("acme", "billing"), 42)), _time);
        for (int i = 1; i <= 50; i++)
        {
            session.Publish(new PullRequestEvent { ChecksUpdated = new ChecksUpdated { HeadSha = $"{i}" } });
            session.Publish(new PullRequestEvent { FileViewed = new FileViewed { Path = $"{i}.cs", Viewed = true } });
        }

        session.Publish(new PullRequestEvent { Progress = new AnalysisProgress { Stage = "symbols" } }, replay: false);
        session.Publish(new PullRequestEvent { Complete = new AnalysisComplete() });

        List<PullRequestEvent> replayed = [];
        await foreach (PullRequestEvent evt in session.SubscribeAsync(CancellationToken.None))
        {
            replayed.Add(evt);
            if (evt.Complete is not null)
            {
                break;
            }
        }

        session.Dispose();
        Assert.Equal("50", Assert.Single(replayed, e => e.ChecksUpdated is not null).ChecksUpdated.HeadSha);
        Assert.Equal(50, replayed.Count(e => e.FileViewed is not null));
        Assert.DoesNotContain(replayed, e => e.Progress is not null);
    }

    private async Task StartAsync(TimeSpan checkEvery) =>
        await _engine.StartAsync(workspace: _engine.WorkerWorkspace(), configure: services => Configure(services, checkEvery));

    private void Configure(IServiceCollection services, TimeSpan checkEvery)
    {
        services.Replace(ServiceDescriptor.Singleton<TimeProvider>(_time));
        services.Replace(ServiceDescriptor.Singleton(new SessionLifetime { CheckEvery = checkEvery, ReviewsKept = ReviewsKept }));
    }

    private static WatchPullRequestRequest PullRequest(int number) => new() { PullRequest = new PullRequestRef { Owner = "acme", Name = "billing", Number = number } };

    private static PullRequestKey Key(PullRequestRef pr) => new(new RepositoryRef(pr.Owner, pr.Name), pr.Number);

    private bool IsLoaded(PullRequestRef pr)
    {
        Task<CodeWorkspace?> completion = Sessions.Find(Key(pr))!.Symbols!.Completion;
        return completion.IsCompletedSuccessfully && completion.Result is not null;
    }

    /// <summary>The workspaces themselves, held by nothing here.</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private (WeakReference Head, WeakReference Base) Workspaces(PullRequestRef pr)
    {
        PullRequestSession session = Sessions.Find(Key(pr))!;
        return (new WeakReference(session.Symbols!.Completion.Result!.Solution), new WeakReference(session.Symbols.BaseCompletion!.Result!.Solution));
    }

    private static async Task CollectedAsync(WeakReference reference) =>
        await UntilAsync(() =>
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
            return !reference.IsAlive;
        });

    private static async Task UntilAsync(Func<bool> condition)
    {
        for (int i = 0; i < 600 && !condition(); i++)
        {
            await Task.Delay(50);
        }

        Assert.True(condition());
    }

    /// <summary>One answer of each kind, in words, from both sides.</summary>
    private async Task<IReadOnlyList<string>> AnswersAsync(PullRequestRef pr)
    {
        List<UsagesUpdate> usages = [];
        using (AsyncServerStreamingCall<UsagesUpdate> call = Client.FindUsages(new FindUsagesRequest { PullRequest = pr, Path = "src/Shop.Web/Services/IInvoiceExportService.cs", Line = 5, Column = 20 }))
        {
            await foreach (UsagesUpdate update in call.ResponseStream.ReadAllAsync())
            {
                usages.Add(update);
            }
        }

        SymbolAtRequest at = new() { PullRequest = pr, Path = ExportService, Line = 61, Column = 40 };
        return
        [
            $"{await Client.GetFileSymbolsAsync(new FileSymbolsRequest { PullRequest = pr, Path = ExportService })}",
            $"{await Client.GetFileSymbolsAsync(new FileSymbolsRequest { PullRequest = pr, Path = EditView })}",
            $"{await Client.GetFileSymbolsAsync(new FileSymbolsRequest { PullRequest = pr, Path = EditModel, Side = CodeSide.Base })}",
            $"{await Client.GetDefinitionAsync(at)}",
            $"{await Client.GetHoverAsync(at)}",
            $"{await Client.SearchSymbolsAsync(new SearchSymbolsRequest { PullRequest = pr, Query = "GetOrder" })}",
            $"{await Client.GetMemberLensesAsync(new MemberLensesRequest { PullRequest = pr, Path = ExportService })}",
            $"{usages[^1]}",
            $"{await Client.GetFileDiffAsync(new GetFileDiffRequest { PullRequest = pr, Path = EditModel })}",
            $"{await Client.GetFileDiffAsync(new GetFileDiffRequest { PullRequest = pr, Path = EditModel, IgnoreWhitespace = true })}",
            $"{await Client.GetDiffRangeAsync(new GetDiffRangeRequest { PullRequest = pr, Range = new CommitRange { FromSha = _repo.Value.BaseSha, ToSha = _repo.Value.HeadSha } })}",
            $"{await Client.GetSourceFileAsync(new GetSourceFileRequest { PullRequest = pr, Path = EditModel })}",
            $"{await Client.GetSinceLastLookAsync(new GetSinceLastLookRequest { PullRequest = pr })}",
            $"{await Client.GetThreadChangesAsync(new GetThreadChangesRequest { PullRequest = pr })}",
        ];
    }

    /// <summary>Every figure in a report but the times, without the names: those are drawn anew for each report.</summary>
    private static List<string> Figures(string report)
    {
        List<string> figures = [];
        Read("", JsonNode.Parse(report));
        return [.. figures.Order(StringComparer.Ordinal)];

        void Read(string name, JsonNode? node)
        {
            switch (node)
            {
                case JsonObject fields:
                    foreach ((string field, JsonNode? value) in fields.Where(f => !f.Key.EndsWith("Ms", StringComparison.Ordinal)))
                    {
                        Read($"{name}.{field}", value);
                    }

                    break;
                case JsonArray items:
                    figures.Add($"{name}: {items.Count} items");
                    foreach (JsonNode? item in items)
                    {
                        Read(name, item);
                    }

                    break;
                default:
                    figures.Add($"{name}: {Regex.Replace($"{node}", @"\b[A-Za-z]\d+\b", "name")}");
                    break;
            }
        }
    }

    /// <summary>Watches until the analysis and the symbols are done, then stops, as the app does when a review is left.</summary>
    private async Task<PullRequestRef> OpenAndLeaveAsync(WatchPullRequestRequest request)
    {
        using CancellationTokenSource cts = new(TimeSpan.FromSeconds(90));
        PullRequestRef pr;
        using (AsyncServerStreamingCall<PullRequestEvent> watch = Client.WatchPullRequest(request, cancellationToken: cts.Token))
        {
            pr = await UntilReadyAsync(watch, cts.Token);
        }

        await UntilAsync(() => Sessions.Find(Key(pr)) is { SubscriberCount: 0, IsFinished: true });
        return pr;
    }

    private static async Task<PullRequestRef> UntilReadyAsync(AsyncServerStreamingCall<PullRequestEvent> watch, CancellationToken cancellationToken)
    {
        PullRequestRef? pr = null;
        bool complete = false, symbols = false;
        while ((!complete || !symbols) && await watch.ResponseStream.MoveNext(cancellationToken))
        {
            PullRequestEvent evt = watch.ResponseStream.Current;
            Assert.Null(evt.Failed);
            pr ??= evt.Snapshot?.PullRequest;
            complete |= evt.Complete is not null;
            symbols |= evt.SymbolsReady is not null;
        }

        return pr!;
    }
}
