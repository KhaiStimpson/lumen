using System.Diagnostics;
using System.Globalization;
using Google.Protobuf.Collections;
using Grpc.Core;
using Lumen.Contracts;
using Lumen.Domain;
using Lumen.TestSupport;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Lumen.Engine.Tests;

/// <summary>Local branches end to end over a real named pipe: read-only on the clone, no GitHub, no posting.</summary>
public sealed class EngineLocalBranchTests : IAsyncLifetime
{
    private readonly string _pipe = $"lumen-test-{Guid.NewGuid():N}";
    private readonly string _dataDir = Path.Combine(Path.GetTempPath(), $"lumen-test-{Guid.NewGuid():N}");
    private readonly FakeGitHub _gitHub = new();
    private readonly FixtureRepository _repo = FixtureRepository.Create();
    private Microsoft.AspNetCore.Builder.WebApplication? _engine;
    private Grpc.Net.Client.GrpcChannel? _channel;

    private ReviewEngine.ReviewEngineClient Client => new(_channel!);

    public async ValueTask InitializeAsync()
    {
        _engine = EngineHost.Build(
            new EngineOptions { PipeName = _pipe, DataDirectory = _dataDir },
            services =>
            {
                services.RemoveAll<IGitHubClient>();
                services.AddSingleton<IGitHubClient>(_gitHub);
                services.RemoveAll<Lumen.Storage.ISecretStore>();
                services.AddSingleton<Lumen.Storage.ISecretStore>(new Lumen.Storage.UnavailableSecretStore());
            });
        await _engine.StartAsync();
        _channel = EngineEndpoint.CreateChannel(_pipe);
    }

    public async ValueTask DisposeAsync()
    {
        _channel?.Dispose();
        if (_engine is not null)
        {
            await _engine.StopAsync();
            await _engine.DisposeAsync();
        }

        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        _repo.Dispose();
        try
        {
            Directory.Delete(_dataDir, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    [Fact]
    public async Task AWorkingTreeOpensAgainstItsDefaultBaseWithoutGitHub()
    {
        _repo.Write("src/Shop.Web/Pages/Scratch.cshtml", "@page\n<h1>Uncommitted</h1>\n");
        string status = _repo.Git("--no-optional-locks", "status", "--porcelain");

        List<PullRequestEvent> events = await WatchAsync(new LocalBranchRef { ClonePath = _repo.Root, WorkingTree = true });

        Contracts.PullRequestSnapshot snapshot = Assert.Single(events, e => e.Snapshot is not null).Snapshot;
        Assert.Equal("local", snapshot.PullRequest.Owner);
        Assert.Equal(0, snapshot.PullRequest.Number);
        Assert.Equal("main", snapshot.Local.BaseRef);
        Assert.True(snapshot.Local.WorkingTree);
        Assert.StartsWith("local:", snapshot.TargetKey, StringComparison.Ordinal);
        Assert.Equal("local", snapshot.State);
        Assert.Contains(snapshot.Files, f => f.Path == "src/Shop.Web/Pages/Scratch.cshtml");
        Assert.Contains(snapshot.Files, f => f.Path == "src/Shop.Web/Program.cs");
        Assert.Single(events, e => e.TriageReady is not null);
        Assert.Empty(_gitHub.Posted);

        // Reading the diff works through the synthetic ref; nothing in the clone changed.
        FileDiff diff = await Client.GetFileDiffAsync(new GetFileDiffRequest { PullRequest = snapshot.PullRequest, Path = "src/Shop.Web/Pages/Scratch.cshtml" });
        Assert.Contains(diff.Hunks.SelectMany(h => h.Lines), l => l.Text.Contains("Uncommitted", StringComparison.Ordinal));
        Assert.Equal(status, _repo.Git("--no-optional-locks", "status", "--porcelain"));
    }

    [Fact]
    public async Task PostingIsRefusedForALocalBranch()
    {
        List<PullRequestEvent> events = await WatchAsync(new LocalBranchRef { ClonePath = _repo.Root, BaseRef = "main", HeadRef = FixtureRepository.HeadBranch });
        Contracts.PullRequestSnapshot snapshot = events.First(e => e.Snapshot is not null).Snapshot;
        int line = (await Client.GetFileDiffAsync(new GetFileDiffRequest { PullRequest = snapshot.PullRequest, Path = "src/Shop.Web/Program.cs" }))
            .Hunks.SelectMany(h => h.Lines).First(l => l.Kind == Contracts.DiffLineKind.Added).NewNumber;

        RpcException post = await Assert.ThrowsAsync<RpcException>(async () => await Client.PostReviewCommentAsync(new PostReviewCommentRequest
        {
            PullRequest = snapshot.PullRequest,
            Path = "src/Shop.Web/Program.cs",
            Line = line,
            Body = "hi",
        }));
        RpcException viewed = await Assert.ThrowsAsync<RpcException>(async () => await Client.SetFileViewedAsync(new SetFileViewedRequest
        {
            PullRequest = snapshot.PullRequest,
            Path = "src/Shop.Web/Program.cs",
            Viewed = true,
        }));

        Assert.Equal(StatusCode.FailedPrecondition, post.StatusCode);
        Assert.Equal(StatusCode.FailedPrecondition, viewed.StatusCode);
        Assert.Empty(_gitHub.Posted);

        // No threads on a local branch, so no thread changes; nobody to ask for a review either.
        Assert.Empty((await Client.GetThreadChangesAsync(new GetThreadChangesRequest { PullRequest = snapshot.PullRequest })).Changes);
        RpcException request = await Assert.ThrowsAsync<RpcException>(async () =>
            await Client.RequestReviewersAsync(new RequestReviewersRequest { PullRequest = snapshot.PullRequest, Logins = { "mona" } }));
        Assert.Equal(StatusCode.FailedPrecondition, request.StatusCode);
    }

    [Fact]
    public async Task OpenedLocalBranchesAreListedForTheInbox()
    {
        await WatchAsync(new LocalBranchRef { ClonePath = _repo.Root, BaseRef = "main", HeadRef = FixtureRepository.HeadBranch });

        LocalBranchItem listed = Assert.Single((await Client.ListLocalBranchesAsync(new ListLocalBranchesRequest())).Items);

        Assert.Equal(FixtureRepository.HeadBranch, listed.Ref.HeadRef);
        Assert.False(listed.Ref.WorkingTree);
        Assert.Equal("main", listed.Ref.BaseRef);
        Assert.NotNull(listed.LastOpenedAt);
    }

    [Fact]
    public async Task AMissingBaseIsExplained()
    {
        List<PullRequestEvent> events = await WatchAsync(new LocalBranchRef { ClonePath = _repo.Root, BaseRef = "nope", WorkingTree = true });

        Assert.Contains("'nope'", Assert.Single(events, e => e.Failed is not null).Failed.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task TheFixtureArrivesAsSlicesSoonAfterItsFiles()
    {
        Stopwatch stopwatch = System.Diagnostics.Stopwatch.StartNew();
        List<TimeSpan> arrivals = [];
        List<PullRequestEvent> events = await WatchAsync(
            new LocalBranchRef { ClonePath = _repo.Root, BaseRef = "main", HeadRef = FixtureRepository.HeadBranch },
            arrived: _ => arrivals.Add(stopwatch.Elapsed));

        SlicesReady ready = Assert.Single(events, e => e.SlicesReady is not null).SlicesReady;
        Assert.False(ready.FellBack, ready.FallbackReason);
        // Nine pages changed; the two that changed only themselves (Checkout, Details) are read together.
        Assert.Equal(8, ready.Slices.Count(s => s.Kind == Contracts.SliceKind.Feature));
        Assert.Contains(ready.Slices, s => s is { Kind: Contracts.SliceKind.Feature, Title: "Orders · 2 pages" });

        // Shared code arrives as named groups that say who uses them, and the pages point at the groups they use.
        List<Contracts.Slice> shared = ready.Slices.Where(s => s.Kind == Contracts.SliceKind.Shared).ToList();
        Assert.Contains(shared, s => s.Title.StartsWith("OrderService and ", StringComparison.Ordinal) && s.Caption.StartsWith("used by ", StringComparison.Ordinal));
        Assert.Contains(shared.Single(s => s.Title.StartsWith("OrderService and ", StringComparison.Ordinal)).Id, ready.Slices.Single(s => s.Title == "Orders / Edit").Uses);
        Assert.Contains(ready.Slices, s => s is { Kind: Contracts.SliceKind.Supporting, Title: "Site-wide and startup" });

        // No file is listed in two slices.
        List<string> listed = ready.Slices.SelectMany(s => s.Files).Select(f => f.Path).ToList();
        Assert.Equal(listed.Count, listed.Distinct(StringComparer.Ordinal).Count());
        Assert.Contains(ready.Slices, s => s.Kind == Contracts.SliceKind.UnlinkedUnused);
        Assert.Contains(ready.Slices, s => s.Kind == Contracts.SliceKind.MechanicalOnly);
        Contracts.Slice edit = ready.Slices.Single(s => s.SeedPath == "src/Shop.Web/Pages/Orders/Edit.cshtml");
        Assert.Equal("Orders / Edit", edit.Title);
        Assert.All(edit.Files, f => Assert.NotEmpty(f.Why));
        Assert.NotEmpty(ready.Edges);

        // Every changed file has a unit fingerprint; marks key on them.
        Contracts.PullRequestSnapshot snapshot = events.First(e => e.Snapshot is not null).Snapshot;
        Assert.All(snapshot.Files, f => Assert.Contains(ready.Units, u => u.Path == f.Path));

        // Files first, slices within the budget.
        List<PullRequestEvent.EventOneofCase> kinds = events.Select(e => e.EventCase).ToList();
        Assert.True(kinds.IndexOf(PullRequestEvent.EventOneofCase.Snapshot) < kinds.IndexOf(PullRequestEvent.EventOneofCase.SlicesReady));

        // Flags don't wait on slicing, and slicing says what it's doing so the app can show it's under way.
        Assert.True(kinds.IndexOf(PullRequestEvent.EventOneofCase.FlagsReady) < kinds.IndexOf(PullRequestEvent.EventOneofCase.SlicesReady));
        List<(PullRequestEvent e, int i)> steps = events.Select((e, i) => (e, i)).Where(x => x.e.Progress?.Stage == Review.ReviewAnalysis.SlicesStage).ToList();
        Assert.NotEmpty(steps);
        Assert.All(steps, x => Assert.True(x.i < kinds.IndexOf(PullRequestEvent.EventOneofCase.SlicesReady)));
        Assert.All(steps, x => Assert.StartsWith("Building feature slices", x.e.Progress.Message, StringComparison.Ordinal));
        Assert.Contains(steps, x => System.Text.RegularExpressions.Regex.IsMatch(x.e.Progress.Message, @"^Building feature slices: linking [\d,]+ files \(read in [\d.]+ s\)…$"));
        Assert.Contains(steps, x => System.Text.RegularExpressions.Regex.IsMatch(x.e.Progress.Message, @"^Building feature slices: grouping [\d,]+ changed files \(linked in [\d.]+ s\)…$"));

        // Soon after the files: nothing but slicing stands between them and the slices. Slicing reads and links the
        // repository while triage runs, so the slicer's own run (which includes waiting for triage) should fill the
        // wait. Both spans are wall time on the same machine over the same stretch, so a slow runner stretches them
        // alike; a hold-up before slicing starts, slicing serialised behind triage (under 0.2 on this fixture), or a
        // slow step between slicing and publishing shrinks the share. Alone the share is about 0.85-0.95; a busy runner has gone down to 0.49.
        TimeSpan filesAt = arrivals[kinds.IndexOf(PullRequestEvent.EventOneofCase.Snapshot)];
        TimeSpan slicesAt = arrivals[kinds.IndexOf(PullRequestEvent.EventOneofCase.SlicesReady)];
        TimeSpan triageAt = arrivals[kinds.IndexOf(PullRequestEvent.EventOneofCase.TriageReady)];
        TimeSpan wait = slicesAt - filesAt;
        double share = ready.DurationMs / Math.Max(1, wait.TotalMilliseconds);
        Assert.True(
            share >= MinSlicerShare,
            string.Create(CultureInfo.InvariantCulture, $"slices took {wait.TotalMilliseconds:N0} ms after the files but the slicer ran for only {ready.DurationMs:N0} ms of it ({share:P0}); triage was ready {(triageAt - filesAt).TotalMilliseconds:N0} ms after the files"));
    }

    /// <summary>The least share of the wait for slices that the slicer's own run may fill.</summary>
    private const double MinSlicerShare = 0.3;

    private TimeSpan? SnapshotAt { get; set; }

    /// <summary>
    /// Opt-in, local git only: LUMEN_SLICE_REPLAY=&lt;clone&gt;|&lt;base&gt;|&lt;head&gt; opens that branch through the engine and
    /// prints its slices, flags and timings.
    /// </summary>
    [Fact]
    public async Task ReplaysALocalBranchAndPrintsItsSlices()
    {
        if (Environment.GetEnvironmentVariable("LUMEN_SLICE_REPLAY")?.Split('|') is not [var clone, var baseRef, var headRef])
        {
            return;
        }

        Stopwatch stopwatch = System.Diagnostics.Stopwatch.StartNew();
        List<PullRequestEvent> events = await WatchAsync(new LocalBranchRef { ClonePath = clone, BaseRef = baseRef, HeadRef = headRef }, e => SnapshotAt ??= stopwatch.Elapsed);
        Assert.DoesNotContain(events, e => e.Failed is not null);
        SlicesReady ready = events.Single(e => e.SlicesReady is not null).SlicesReady;
        RepeatedField<Contracts.RedFlag> flags = events.Single(e => e.FlagsReady is not null).FlagsReady.Flags;
        int files = events.First(e => e.Snapshot is not null).Snapshot.Files.Count;
        Console.WriteLine($"REPLAY {files} files; files after {SnapshotAt!.Value.TotalMilliseconds:N0} ms, done after {stopwatch.ElapsedMilliseconds:N0} ms (slicer {ready.DurationMs} ms); fell back: {ready.FellBack} {ready.FallbackReason}");
        foreach (Contracts.Slice slice in ready.Slices)
        {
            Console.WriteLine($"REPLAY   {slice.Kind,-28} {slice.Title,-40} {slice.Files.Count,3} files");
        }

        Console.WriteLine($"REPLAY flags: {string.Join(", ", flags.GroupBy(f => f.Kind).Select(g => $"{g.Key} {g.Count()}"))}");
    }

    [Fact]
    public async Task TheFixturesPlantedFlagsArriveAndNoFoldHidesOne()
    {
        List<PullRequestEvent> events = await WatchAsync(new LocalBranchRef { ClonePath = _repo.Root, BaseRef = "main", HeadRef = FixtureRepository.HeadBranch });

        RepeatedField<Contracts.RedFlag> flags = Assert.Single(events, e => e.FlagsReady is not null).FlagsReady.Flags;
        Assert.Equal(18, flags.Count);
        Contracts.RedFlag antiforgery = Assert.Single(flags, f => f.Kind == Contracts.FlagKind.AntiforgeryOff && f.Path == "src/Shop.Web/Pages/Orders/BulkEdit.cshtml.cs");
        Assert.Equal(11, antiforgery.Line);
        Assert.Equal("BulkEditModel", antiforgery.Member);
        Assert.Matches("^f[0-9a-f]{12}$", antiforgery.Id);
        Assert.Contains(flags, f => f.Kind == Contracts.FlagKind.AuthorisationLoosened && f.Side == Contracts.DiffSide.Left && f.Line == 13);

        // Flags arrive after triage, and no fold in the triage hides one.
        TriageReady triage = Assert.Single(events, e => e.TriageReady is not null).TriageReady;
        foreach (Contracts.RedFlag flag in flags)
        {
            Assert.DoesNotContain(triage.Hunks, h => h.Path == flag.Path && h.Fold != Contracts.FoldKind.Open && (flag.Side == Contracts.DiffSide.Right
                ? h.NewStart <= flag.Line && h.NewEnd >= flag.Line
                : h.OldStart <= flag.Line && h.OldEnd >= flag.Line));
        }
    }

    [Fact]
    public async Task AChangeWithNoCodeStaysOnTheFileList()
    {
        _repo.Git("checkout", "-q", "-b", "docs-only", "main");
        _repo.Write("docs/notes.md", "# Notes\n");
        _repo.Git("add", "-A");
        _repo.Git("commit", "-q", "-m", "notes");

        List<PullRequestEvent> events = await WatchAsync(new LocalBranchRef { ClonePath = _repo.Root, BaseRef = "main", HeadRef = "docs-only" });

        SlicesReady ready = Assert.Single(events, e => e.SlicesReady is not null).SlicesReady;
        Assert.True(ready.FellBack);
        Assert.Contains("file list", ready.FallbackReason, StringComparison.Ordinal);
        Assert.Single(events, e => e.Complete is not null);
    }

    [Fact]
    public async Task CodeWithNoChangedEntryPointIsStillSlicedAndItsGroupsArriveWithTheirCaptions()
    {
        _repo.Git("checkout", "-q", "-b", "no-entry-point", "main");
        _repo.Write("docs/notes.md", "# Notes\n");
        _repo.Write("src/Shop.Web/Services/Notes.cs", "namespace Shop.Web.Services; public sealed class Notes(NoteFormat format) { public string Text() => format.Apply(\"\"); }");
        _repo.Write("src/Shop.Web/Services/NoteFormat.cs", "namespace Shop.Web.Services; public sealed class NoteFormat { public string Apply(string text) => text.Trim(); }");
        _repo.Git("add", "-A");
        _repo.Git("commit", "-q", "-m", "notes");

        List<PullRequestEvent> events = await WatchAsync(new LocalBranchRef { ClonePath = _repo.Root, BaseRef = "main", HeadRef = "no-entry-point" });

        SlicesReady ready = Assert.Single(events, e => e.SlicesReady is not null).SlicesReady;
        Assert.False(ready.FellBack);
        Contracts.Slice group = Assert.Single(ready.Slices, s => s.Kind == Contracts.SliceKind.Group);
        // The page models have a `Notes` property and a `Notes` label; neither is this class.
        Assert.Equal(("Notes and 1 more", "nothing outside this change uses it"), (group.Title, group.Caption));
        Assert.Equal(["src/Shop.Web/Services/NoteFormat.cs", "src/Shop.Web/Services/Notes.cs"], group.Files.Select(f => f.Path).Order(StringComparer.Ordinal));
        Contracts.Slice docs = Assert.Single(ready.Slices, s => s.Kind == Contracts.SliceKind.Supporting);
        Assert.Equal(("Docs", "documentation"), (docs.Title, docs.Caption));
    }

    private async Task<List<PullRequestEvent>> WatchAsync(LocalBranchRef local, Action<PullRequestEvent>? onSnapshot = null, Action<PullRequestEvent>? arrived = null)
    {
        using CancellationTokenSource cts = new(TimeSpan.FromSeconds(60));
        using AsyncServerStreamingCall<PullRequestEvent> call = Client.WatchPullRequest(new WatchPullRequestRequest { Local = local }, cancellationToken: cts.Token);
        List<PullRequestEvent> events = new();
        await foreach (PullRequestEvent evt in call.ResponseStream.ReadAllAsync(cts.Token))
        {
            if (evt.Snapshot is not null)
            {
                onSnapshot?.Invoke(evt);
            }

            events.Add(evt);
            arrived?.Invoke(evt);
            if (evt.Complete is not null || evt.Failed is not null)
            {
                break;
            }
        }

        return events;
    }
}
