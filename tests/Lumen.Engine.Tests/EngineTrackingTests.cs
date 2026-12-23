using Google.Protobuf.Collections;
using Grpc.Core;
using Lumen.Contracts;
using Lumen.Domain;
using Lumen.Engine.Review;
using Lumen.TestSupport;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Lumen.Engine.Tests;

/// <summary>
/// Tracking end to end on the fixture as a local branch: reviewed marks keyed on fingerprints, a push clearing only what
/// it changed, progress, since-my-last-look against each side's merge-base, the rewritten-history fallback and
/// Fixed / New flags.
/// </summary>
public sealed class EngineTrackingTests : IAsyncLifetime
{
    private const string EditPage = "src/Shop.Web/Pages/Orders/Edit.cshtml";
    private const string OrderService = "src/Shop.Web/Services/OrderService.cs";
    private const string Dashboard = "src/Shop.Web/Services/DashboardService.cs";

    private readonly EngineSession _engine = new();
    private readonly FakeGitHub _gitHub = new();
    private readonly FixtureRepository _repo = FixtureRepository.Create();

    private ReviewEngine.ReviewEngineClient Client => _engine.Client;

    private LocalBranchRef Branch => new() { ClonePath = _repo.Root, BaseRef = "main", HeadRef = FixtureRepository.HeadBranch };

    public async ValueTask InitializeAsync() => await _engine.StartAsync(_gitHub);

    public async ValueTask DisposeAsync()
    {
        await _engine.DisposeAsync();
        _repo.Dispose();
    }

    [Fact]
    public async Task MarkingASliceStoresFingerprintsAndAPushThatChangesOneFileClearsOnlyThatFile()
    {
        List<PullRequestEvent> first = await WatchAsync(refresh: false);
        SlicesReady slices = first.Single(e => e.SlicesReady is not null).SlicesReady;
        PullRequestRef pr = first.First(e => e.Snapshot is not null).Snapshot.PullRequest;
        Contracts.Slice edit = slices.Slices.Single(s => s.SeedPath == EditPage);
        List<Contracts.UnitFingerprint> units = slices.Units.Where(u => edit.Files.Any(f => f.Path == u.Path)).ToList();

        MarksUpdated marked = await Client.SetMarkedAsync(new SetMarkedRequest { PullRequest = pr, Marked = true, Units = { units.Select(u => u.Unit) } });

        Assert.Equal(units.Select(u => (u.Unit, u.Fingerprint)).Order(), marked.Marks.Select(m => (m.Unit, m.Fingerprint)).Order());
        Assert.Empty(marked.ViewedPaths);
        Assert.Empty(_gitHub.Viewed);
        Assert.Equal(1, (await LocalProgressAsync()).SlicesReviewed);

        // A push changes one file of the slice: its fingerprint moves on, every other mark still matches.
        string changed = edit.Files.First(f => f.Path.EndsWith(".cs", StringComparison.Ordinal)).Path;
        Commit(changed, text => text + "\n// Reviewed note: totals are recalculated on save.\n");
        List<PullRequestEvent> second = await WatchAsync(refresh: true);
        Dictionary<string, string> now = second.Single(e => e.SlicesReady is not null).SlicesReady.Units.ToDictionary(u => u.Unit, u => u.Fingerprint);
        RepeatedField<Contracts.ReviewMark> stored = second.Last(e => e.MarksUpdated is not null).MarksUpdated.Marks;

        Assert.All(stored.Where(m => units.Single(u => u.Unit == m.Unit).Path != changed), m => Assert.Equal(now[m.Unit], m.Fingerprint));
        Assert.All(stored.Where(m => units.Single(u => u.Unit == m.Unit).Path == changed), m => Assert.NotEqual(now[m.Unit], m.Fingerprint));
        Assert.Equal(0, (await LocalProgressAsync()).SlicesReviewed);

        // Clearing a mark removes it.
        MarksUpdated cleared = await Client.SetMarkedAsync(new SetMarkedRequest { PullRequest = pr, Marked = false, Units = { units[0].Unit } });
        Assert.DoesNotContain(cleared.Marks, m => m.Unit == units[0].Unit);
    }

    [Fact]
    public async Task ProgressCarriesTheFoldSplitSlicesFlagsAndPathsForTheInboxInspector()
    {
        List<PullRequestEvent> events = await WatchAsync(refresh: false);
        SlicesReady slices = events.Single(e => e.SlicesReady is not null).SlicesReady;
        RepeatedField<Contracts.RedFlag> flags = events.Single(e => e.FlagsReady is not null).FlagsReady.Flags;
        PullRequestRef pr = events.First(e => e.Snapshot is not null).Snapshot.PullRequest;

        ReviewProgress progress = await LocalProgressAsync();

        Assert.True(progress.Analysed);
        Assert.Equal(progress.ChangedLines, progress.ToReadLines + progress.MechanicalLines + progress.BoilerplateLines);
        List<Contracts.Slice> expected = slices.Slices.Where(s => s.Kind != Contracts.SliceKind.MechanicalOnly).ToList();
        Assert.Equal(expected.Select(s => (s.Id, s.Title, s.Files.Count)), progress.Slices.Select(s => (s.Id, s.Title, s.Files)));
        Assert.Equal(progress.SlicesTotal, progress.Slices.Count);
        Assert.Equal(flags.Count, progress.Flags.Count);
        Assert.Contains(progress.Flags, f => f.Kind == Contracts.FlagKind.QuerySafety && f.Path == Dashboard && f.Line > 0);
        Assert.Contains(EditPage, progress.Paths);
        Assert.DoesNotContain(progress.Slices, s => s.Reviewed);

        // Marking one slice flips only that slice's reviewed figure.
        Contracts.Slice edit = expected.Single(s => s.SeedPath == EditPage);
        IEnumerable<string> units = slices.Units.Where(u => edit.Files.Any(f => f.Path == u.Path)).Select(u => u.Unit);
        await Client.SetMarkedAsync(new SetMarkedRequest { PullRequest = pr, Marked = true, Units = { units } });
        ReviewProgress after = await LocalProgressAsync();
        Assert.Equal([edit.Id], after.Slices.Where(s => s.Reviewed).Select(s => s.Id));
        Assert.Equal(edit.Files.Count, after.Slices.Single(s => s.Id == edit.Id).Files);
    }

    [Fact]
    public async Task MarkingSomethingOutsideTheChangeIsRefused()
    {
        List<PullRequestEvent> events = await WatchAsync(refresh: false);
        PullRequestRef pr = events.First(e => e.Snapshot is not null).Snapshot.PullRequest;

        RpcException error = await Assert.ThrowsAsync<RpcException>(() => Client.SetMarkedAsync(new SetMarkedRequest { PullRequest = pr, Marked = true, Units = { "src/Nowhere.cs" } }).ResponseAsync);

        Assert.Equal(StatusCode.NotFound, error.StatusCode);
    }

    [Fact]
    public async Task SinceMyLastLookListsOnlyTheFilesThatChangedWithNewAndFixedFlags()
    {
        List<PullRequestEvent> first = await WatchAsync(refresh: false);
        PullRequestRef pr = first.First(e => e.Snapshot is not null).Snapshot.PullRequest;
        RepeatedField<Contracts.RedFlag> before = first.Single(e => e.FlagsReady is not null).FlagsReady.Flags;
        SinceLastLook none = await Client.GetSinceLastLookAsync(new GetSinceLastLookRequest { PullRequest = pr });
        Assert.Equal("You haven't looked at this change before.", none.Note);

        // One commit adds a flag in OrderService and fixes the IgnoreQueryFilters flag in DashboardService.
        Commit(OrderService, text => text.Replace("namespace Shop.Web.Services;", "namespace Shop.Web.Services;\n\n#pragma warning disable CS0168", StringComparison.Ordinal));
        Commit(Dashboard, text => text.Replace(".IgnoreQueryFilters()", "", StringComparison.Ordinal));
        List<PullRequestEvent> second = await WatchAsync(refresh: true);
        RepeatedField<Contracts.RedFlag> after = second.Single(e => e.FlagsReady is not null).FlagsReady.Flags;

        SinceLastLook since = await Client.GetSinceLastLookAsync(new GetSinceLastLookRequest { PullRequest = pr });

        Assert.False(since.HistoryRewritten);
        Assert.Equal([Dashboard, OrderService], since.Files.Select(f => f.Path).Order());
        string added = Assert.Single(since.NewFlagIds);
        Assert.Equal(Contracts.FlagKind.WarningsSilenced, after.Single(f => f.Id == added).Kind);
        Contracts.RedFlag fixedFlag = Assert.Single(since.FixedFlags);
        Assert.Equal(Contracts.FlagKind.QuerySafety, fixedFlag.Kind);
        Assert.Contains(before, f => f.Id == fixedFlag.Id);
    }

    [Fact]
    public async Task ARebaseOntoANewerBaseDoesNotFloodSinceMyLastLook()
    {
        List<PullRequestEvent> first = await WatchAsync(refresh: false);
        PullRequestRef pr = first.First(e => e.Snapshot is not null).Snapshot.PullRequest;

        // main moves on with someone else's change; the branch is rebased onto it without changing its own patch.
        _repo.Git("checkout", "-q", "main");
        _repo.Write("docs/release-notes.md", "# Release notes\n\n- Faster checkout.\n");
        _repo.Git("add", "-A");
        _repo.Git("commit", "-q", "-m", "Release notes");
        _repo.Git("checkout", "-q", FixtureRepository.HeadBranch);
        _repo.Git("rebase", "-q", "main");
        await WatchAsync(refresh: true);

        SinceLastLook since = await Client.GetSinceLastLookAsync(new GetSinceLastLookRequest { PullRequest = pr });

        Assert.NotEqual(since.OldHeadSha, since.NewHeadSha);
        Assert.False(since.HistoryRewritten);
        Assert.Empty(since.Files);
    }

    [Fact]
    public async Task WhenTheOldHeadIsGoneItComparesChangedLinesAndSaysHistoryWasRewritten()
    {
        List<PullRequestEvent> first = await WatchAsync(refresh: false);
        PullRequestRef pr = first.First(e => e.Snapshot is not null).Snapshot.PullRequest;

        // Amend the head commit and drop the old one from the clone entirely, as a force-push would.
        _repo.Write(OrderService, await File.ReadAllTextAsync(_repo.PathOf(OrderService)) + "\n// Amended.\n");
        _repo.Git("add", "-A");
        _repo.Git("commit", "-q", "--amend", "--no-edit");
        _repo.Git("reflog", "expire", "--expire=now", "--all");
        _repo.Git("gc", "-q", "--prune=now");
        await WatchAsync(refresh: true);

        SinceLastLook since = await Client.GetSinceLastLookAsync(new GetSinceLastLookRequest { PullRequest = pr });

        Assert.True(since.HistoryRewritten);
        Assert.Contains("history was rewritten", since.Note, StringComparison.Ordinal);
        Assert.Equal([OrderService], since.Files.Select(f => f.Path));
    }

    [Fact]
    public async Task SinceMyLastLookSurvivesAFileReplacedByASymlink()
    {
        List<PullRequestEvent> first = await WatchAsync(refresh: false);
        PullRequestRef pr = first.First(e => e.Snapshot is not null).Snapshot.PullRequest;

        // Written straight into the index: creating a symlink needs a privilege on Windows.
        _repo.Write("target.txt", "../elsewhere");
        string blob = _repo.Git("hash-object", "-w", "target.txt").Trim();
        File.Delete(_repo.PathOf("target.txt"));
        _repo.Git("update-index", "--cacheinfo", $"120000,{blob},{OrderService}");
        _repo.Git("commit", "-q", "-m", "Link the service");
        List<PullRequestEvent> second = await WatchAsync(refresh: true);

        SinceLastLook since = await Client.GetSinceLastLookAsync(new GetSinceLastLookRequest { PullRequest = pr });

        Assert.Single(second.First(e => e.Snapshot is not null).Snapshot.Files, f => f.Path == OrderService);
        Assert.Equal([OrderService], since.Files.Select(f => f.Path));
        Assert.Empty(since.Undone);
    }

    [Fact]
    public async Task AFileWhoseChangeWasUndoneIsListedAndSaidToBe()
    {
        List<PullRequestEvent> first = await WatchAsync(refresh: false);
        PullRequestRef pr = first.First(e => e.Snapshot is not null).Snapshot.PullRequest;
        _repo.Git("checkout", "-q", "main", "--", OrderService);
        _repo.Git("commit", "-q", "-m", "Undo the service change");
        List<PullRequestEvent> second = await WatchAsync(refresh: true);

        SinceLastLook since = await Client.GetSinceLastLookAsync(new GetSinceLastLookRequest { PullRequest = pr });

        Assert.DoesNotContain(second.First(e => e.Snapshot is not null).Snapshot.Files, f => f.Path == OrderService);
        Assert.Equal([OrderService], since.Files.Select(f => f.Path));
        ChangedFileSummary undone = Assert.Single(since.Undone);
        Assert.Equal(OrderService, undone.Path);
        Assert.True(undone.Additions + undone.Deletions > 0);
    }

    [Fact]
    public async Task ARenameSinceMyLastLookIsListedOnceUnderItsNewName()
    {
        List<PullRequestEvent> first = await WatchAsync(refresh: false);
        PullRequestRef pr = first.First(e => e.Snapshot is not null).Snapshot.PullRequest;
        const string renamed = "src/Shop.Web/Services/OrdersService.cs";
        _repo.Git("mv", OrderService, renamed);
        _repo.Git("commit", "-q", "-m", "Rename the service");
        await WatchAsync(refresh: true);

        SinceLastLook since = await Client.GetSinceLastLookAsync(new GetSinceLastLookRequest { PullRequest = pr });

        Assert.Equal([renamed], since.Files.Select(f => f.Path));
        Assert.Empty(since.Undone);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ARenameWithoutChangedLinesIsListedWhenItIsMadeAndWhenItIsUndone(bool edited)
    {
        const string before = "src/Shop.Web/Services/PaymentMethods.cs";
        const string after = "src/Shop.Web/Services/PaymentKinds.cs";
        string text = string.Concat(Enumerable.Range(0, 20).Select(i => $"// Line {i}\n"));
        _repo.Git("checkout", "-q", "main");
        CommitText(before, text);
        _repo.Git("checkout", "-q", FixtureRepository.HeadBranch);
        _repo.Git("rebase", "-q", "main");
        PullRequestRef pr = (await WatchAsync(refresh: false)).First(e => e.Snapshot is not null).Snapshot.PullRequest;

        _repo.Git("mv", before, after);
        CommitText(after, edited ? text.Replace("Line 3\n", "Line three\n", StringComparison.Ordinal) : text);
        await WatchAsync(refresh: true);
        SinceLastLook made = await Client.GetSinceLastLookAsync(new GetSinceLastLookRequest { PullRequest = pr });

        Assert.Equal([after], made.Files.Select(f => f.Path));
        Assert.Empty(made.Undone);

        _repo.Git("mv", after, before);
        CommitText(before, text);
        await WatchAsync(refresh: true);
        SinceLastLook undone = await Client.GetSinceLastLookAsync(new GetSinceLastLookRequest { PullRequest = pr });

        Assert.Equal([before], undone.Files.Select(f => f.Path));
        Assert.Equal([before], undone.Undone.Select(f => f.Path));
    }

    [Fact]
    public async Task AFileRenamedSinceMyLastLookIsNotCalledUndoneWhenItsRenameHidesItsOldChange()
    {
        const string before = "src/Shop.Web/Services/PaymentMethods.cs";
        const string after = "src/Shop.Web/Services/PaymentKinds.cs";
        string text = string.Concat(Enumerable.Range(0, 20).Select(i => $"// Line {i}\n"));
        _repo.Git("checkout", "-q", "main");
        CommitText(before, text);
        _repo.Git("checkout", "-q", FixtureRepository.HeadBranch);
        _repo.Git("rebase", "-q", "main");
        CommitText(before, string.Concat(Enumerable.Range(0, 20).Select(i => $"int changed{i};\n")));
        PullRequestRef pr = (await WatchAsync(refresh: false)).First(e => e.Snapshot is not null).Snapshot.PullRequest;
        _repo.Git("mv", before, after);
        CommitText(after, text);
        await WatchAsync(refresh: true);

        SinceLastLook since = await Client.GetSinceLastLookAsync(new GetSinceLastLookRequest { PullRequest = pr });

        Assert.Equal([after], since.Files.Select(f => f.Path));
        Assert.Empty(since.Undone);
    }

    [Fact]
    public async Task AChainOfLocalConstantsDoesNotEndTheEngine()
    {
        const string path = "src/Old/Chain.cs";
        _repo.Write("src/Old/Old.csproj", "<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup></Project>");
        _repo.Write(path, "class Chain { int M() { const int a0 = 1; " + string.Concat(Enumerable.Range(1, 1_500).Select(i => $"const int a{i} = a{i - 1} + 1; ")) + "return a1500; } }");
        _repo.Git("add", "-A");
        _repo.Git("commit", "-q", "-m", "Chain");
        PullRequestRef pr = (await WatchAsync(refresh: false)).First(e => e.Snapshot is not null).Snapshot.PullRequest;

        FileSymbols symbols = await Client.GetFileSymbolsAsync(new FileSymbolsRequest { PullRequest = pr, Path = path });

        Assert.NotNull(symbols);
    }

    private void CommitText(string path, string text)
    {
        _repo.Write(path, text);
        _repo.Git("add", "-A");
        _repo.Git("commit", "-q", "-m", "Change a file");
    }

    [Fact]
    public async Task AFileOfOneEndlessExpressionDoesNotEndTheEngine()
    {
        _repo.Write("src/Shop.Web/Services/Endless.cs", "class C { object o; object M() { return o" + string.Concat(Enumerable.Repeat("?.a", 6_000)) + "; } }");
        _repo.Write("src/Shop.Web/wwwroot/js/endless.js", string.Concat(Enumerable.Repeat("<!--\n", 6_000)));
        _repo.Git("add", "-A");
        _repo.Git("commit", "-q", "-m", "Endless");

        List<PullRequestEvent> events = await WatchAsync(refresh: false);

        Assert.False(events.Single(e => e.SlicesReady is not null).SlicesReady.FellBack);
    }

    private static readonly string[] Paths = ["Shared.cs", "A.cs", "B.cs"];

    [Fact]
    public void AFileIsViewedOnlyWhenEverySliceHoldingItIsReviewedAtItsCurrentFingerprint()
    {
        static Domain.Slice Slice(string id, params string[] paths) =>
            new(id, id, Domain.SliceKind.Feature, paths[0], [.. paths.Select((p, i) => new Domain.SliceFile(p, i, "why"))]);
        SliceResult result = new([Slice("a", "Shared.cs", "A.cs"), Slice("b", "Shared.cs", "B.cs")], []);
        Dictionary<string, Domain.UnitFingerprint> units = Paths.ToDictionary(p => p, p => new Domain.UnitFingerprint(p, p, "fp-" + p, 10), StringComparer.Ordinal);
        Domain.ReviewMark Mark(string unit, string? fingerprint = null) => new(unit, fingerprint ?? units[unit].Fingerprint, DateTimeOffset.UnixEpoch);

        // Slice a reviewed: A.cs is done, but Shared.cs still waits for slice b.
        IReadOnlyList<string> sliceA = Tracking.FilesNowReviewed(result, units, [Mark("Shared.cs"), Mark("A.cs")], ["Shared.cs", "A.cs"]);
        Assert.Equal(["A.cs"], sliceA);

        // Slice b reviewed too: Shared.cs and B.cs tick.
        IReadOnlyList<string> both = Tracking.FilesNowReviewed(result, units, [Mark("Shared.cs"), Mark("A.cs"), Mark("B.cs")], ["B.cs", "Shared.cs"]);
        Assert.Equal(["B.cs", "Shared.cs"], both.Order());

        // A mark on an old fingerprint doesn't count.
        Assert.Empty(Tracking.FilesNowReviewed(result, units, [Mark("Shared.cs"), Mark("A.cs", "stale")], ["A.cs"]));
    }

    private void Commit(string path, Func<string, string> edit)
    {
        _repo.Write(path, edit(File.ReadAllText(_repo.PathOf(path))));
        _repo.Git("add", "-A");
        _repo.Git("commit", "-q", "-m", "Follow-up to " + Path.GetFileName(path));
    }

    private async Task<ReviewProgress> LocalProgressAsync() =>
        (await Client.ListLocalBranchesAsync(new ListLocalBranchesRequest())).Items.Single().Progress;

    private async Task<List<PullRequestEvent>> WatchAsync(bool refresh)
    {
        using CancellationTokenSource cts = new(TimeSpan.FromSeconds(60));
        using AsyncServerStreamingCall<PullRequestEvent> call = Client.WatchPullRequest(new WatchPullRequestRequest { Local = Branch, Refresh = refresh }, cancellationToken: cts.Token);
        List<PullRequestEvent> events = new();
        await foreach (PullRequestEvent evt in call.ResponseStream.ReadAllAsync(cts.Token))
        {
            events.Add(evt);
            if (evt.Complete is not null || evt.Failed is not null)
            {
                break;
            }
        }

        Assert.DoesNotContain(events, e => e.Failed is not null);
        return events;
    }
}
