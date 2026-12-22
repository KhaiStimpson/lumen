using System.Text.Json.Nodes;
using Google.Protobuf.Collections;
using Grpc.Core;
using Lumen.Contracts;
using Lumen.Domain;
using Lumen.TestSupport;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Lumen.Engine.Tests;

/// <summary>
/// Symbols end to end through the gRPC service: a local branch, a working tree with
/// uncommitted code, and a pull request, over a real named pipe.
/// </summary>
public sealed class EngineSymbolsTests : IAsyncLifetime
{
    private const string ExportService = "src/Shop.Web/Services/InvoiceExportService.cs";
    private const string InvoiceService = "src/Shop.Web/Services/InvoiceService.cs";
    private static readonly PullRequestRef Pr = new() { Owner = "acme", Name = "billing", Number = 42 };

    private readonly EngineSession _engine = new();
    private readonly Lazy<FixtureRepository> _repo = new(() => FixtureRepository.Create());

    private ReviewEngine.ReviewEngineClient Client => _engine.Client;

    public async ValueTask InitializeAsync() => await _engine.StartAsync(workspace: _engine.WorkerWorkspace());

    public async ValueTask DisposeAsync()
    {
        await _engine.DisposeAsync();
        if (_repo.IsValueCreated)
        {
            _repo.Value.Dispose();
        }
    }

    [Fact]
    public async Task TypeScriptIsAnsweredOnBothSidesAndSaysWhatASearchMayMiss()
    {
        FixtureRepository repo = _repo.Value;
        repo.Git("checkout", "-q", FixtureRepository.HeadBranch);
        Directory.CreateDirectory(Path.Combine(repo.Root, "web"));
        Commit("stock.ts", "export interface Stock {\n  count: number;\n}\nexport const read = (stock: Stock) => stock.count;\n");
        repo.Git("branch", "stock-base");
        Commit("stock.ts", "export interface Stock {\n  id: string;\n  count: number;\n}\nexport const read = (stock: Stock) => stock.count;\n");

        (PullRequestRef pr, _) = await OpenAsync(new WatchPullRequestRequest { Local = new LocalBranchRef { ClonePath = repo.Root, BaseRef = "stock-base", HeadRef = FixtureRepository.HeadBranch } });

        SymbolAtRequest atHead = At(pr, "web/stock.ts", 5, 45);
        SymbolLocation head = Assert.Single((await Client.GetDefinitionAsync(atHead)).Definitions).Location;
        SymbolLocation old = Assert.Single((await Client.GetDefinitionAsync(new SymbolAtRequest(atHead) { Side = CodeSide.Base, Line = 4 })).Definitions).Location;
        Assert.Equal(("count", 3, CodeSide.Head, CodeSymbolKind.Property), (head.SymbolName, head.Line, head.Side, head.SymbolKind));
        Assert.Equal(("count", 2, CodeSide.Base), (old.SymbolName, old.Line, old.Side));

        FileSymbols file = await Client.GetFileSymbolsAsync(new FileSymbolsRequest { PullRequest = pr, Path = "web/stock.ts" });
        Assert.Equal((SymbolStatus.Ready, "Stock id count read"), (file.Status, string.Join(' ', file.Outline.Select(o => o.Name))));

        using AsyncServerStreamingCall<UsagesUpdate> call = Client.FindUsages(new FindUsagesRequest { PullRequest = pr, Path = "web/stock.ts", Line = 3, Column = 3 });
        List<UsagesUpdate> updates = [];
        await foreach (UsagesUpdate update in call.ResponseStream.ReadAllAsync())
        {
            updates.Add(update);
        }

        Assert.Equal([3, 5], updates[^1].FinalUsages.Select(u => u.Location.Line).Order());
        Assert.Contains("types aren't worked out", updates[^1].StatusMessage, StringComparison.Ordinal);

        void Commit(string name, string text)
        {
            File.WriteAllText(Path.Combine(repo.Root, "web", name), text);
            repo.Git("add", "-A");
            repo.Git("commit", "-q", "-m", "Change stock");
        }
    }

    [Fact]
    public async Task ALocalBranchAnswersEverySymbolCall()
    {
        (PullRequestRef pr, List<PullRequestEvent> events) = await OpenAsync(new WatchPullRequestRequest { Local = new LocalBranchRef { ClonePath = _repo.Value.Root, BaseRef = "main", HeadRef = FixtureRepository.HeadBranch } });

        // Loaded under its own stage, after the snapshot, without failing anything.
        SymbolsReady ready = Assert.Single(events, e => e.SymbolsReady is not null).SymbolsReady;
        Assert.Equal(SymbolStatus.Ready, ready.Status);
        Assert.Equal(2, ready.Projects);
        Assert.Equal(67, ready.Files);
        Assert.Equal(0, ready.PackagesMissing);
        Assert.Contains(events, e => e.Progress is { Stage: "symbols" } p && p.Message.StartsWith("Loading symbols", StringComparison.Ordinal));
        Assert.True(events.FindIndex(e => e.Snapshot is not null) < events.FindIndex(e => e.Progress is { Stage: "symbols" }));

        SymbolDefinitions definition = await Client.GetDefinitionAsync(At(pr, ExportService, 61, 40));
        Assert.Equal(SymbolStatus.Ready, definition.Status);
        SymbolLocation location = Assert.Single(definition.Definitions).Location;
        Assert.Equal((InvoiceService, 28, 31, CodeSide.Head), (location.Path, location.Line, location.Column, location.Side));
        Assert.True(location.InChange);
        Assert.True(location.OnChangedLine);
        Assert.Equal(CodeSymbolKind.Method, location.SymbolKind);

        SymbolHover hover = await Client.GetHoverAsync(At(pr, ExportService, 64, 22));
        Assert.Equal(SymbolStatus.Ready, hover.Status);
        Assert.Equal("extension method", hover.KindLabel);
        Assert.True(hover.InMetadata);
        Assert.NotEmpty(hover.Summary);

        // The signature comes in classified runs (Roslyn's display parts) that spell it exactly.
        Assert.Equal(hover.Signature, string.Concat(hover.SignatureParts.Select(p => p.Text)));
        Assert.Contains(hover.SignatureParts, p => p.Classification == "extension method name");
        Assert.Contains(hover.SignatureParts, p => p.Classification == "keyword");

        List<UsagesUpdate> references = await UsagesAsync(pr, "src/Shop.Web/Services/IInvoiceExportService.cs", 5, 20, UsageSearch.References);
        Assert.Equal("interface Shop.Web.Services.IInvoiceExportService", references[0].Symbol);
        UsagesUpdate last = references[^1];
        Assert.True(last.Done);
        Assert.Equal(5, last.FinalUsages.Count);
        Assert.Equal(UsageKind.Definition, last.FinalUsages[0].Kind);
        Assert.Equal(4, references.SelectMany(r => r.Usages).Count());

        RepeatedField<SymbolUsage> callers = (await UsagesAsync(pr, InvoiceService, 28, 35, UsageSearch.Callers))[^1].FinalUsages;
        Assert.Equal(UsageKind.Call, Assert.Single(callers).Kind);

        SymbolSearchResults search = await Client.SearchSymbolsAsync(new SearchSymbolsRequest { PullRequest = pr, Query = "GIFP" });
        Assert.Equal(InvoiceService, Assert.Single(search.Results).Path);

        MemberLenses lenses = await Client.GetMemberLensesAsync(new MemberLensesRequest { PullRequest = pr, Path = InvoiceService });
        Assert.Equal(SymbolStatus.Ready, lenses.Status);
        Assert.Contains(lenses.Lenses, l => l.Name == "GetInvoicesForPeriodAsync" && l.References == 1);

        FileSymbols file = await Client.GetFileSymbolsAsync(new FileSymbolsRequest { PullRequest = pr, Path = ExportService });
        Assert.Equal(SymbolStatus.Ready, file.Status);
        Assert.Equal("Shop.Web", file.Project);
        Assert.Contains(file.Navigable, n => n.Line == 61 && n.Kind == NavigationKind.Source && n.Target.Path == InvoiceService);
        Assert.Contains(file.Navigable, n => n.Kind == NavigationKind.Metadata && n.Assembly.Length > 0 && n.Target is null);
        Assert.NotEmpty(file.Classifications);
        Assert.NotEmpty(file.Outline);
        Assert.NotEmpty(file.Folds);
    }

    [Fact]
    public async Task OtherFilesMissingFilesAndEmptyPositionsSayWhyInsteadOfFailing()
    {
        (PullRequestRef pr, List<PullRequestEvent> _) = await OpenAsync(new WatchPullRequestRequest { Local = new LocalBranchRef { ClonePath = _repo.Value.Root, BaseRef = "main", HeadRef = FixtureRepository.HeadBranch } });

        FileSymbols readme = await Client.GetFileSymbolsAsync(new FileSymbolsRequest { PullRequest = pr, Path = "README.md" });
        Assert.Equal(SymbolStatus.UnsupportedFile, readme.Status);
        Assert.Equal("No symbols for this kind of file.", readme.StatusMessage);

        FileSymbols missing = await Client.GetFileSymbolsAsync(new FileSymbolsRequest { PullRequest = pr, Path = "src/Shop.Web/Pages/Missing.cshtml" });
        Assert.Equal(SymbolStatus.NotAvailable, missing.Status);
        Assert.Contains("isn't in the head's code", missing.StatusMessage, StringComparison.Ordinal);

        // Only at the merge-base: ExportService arrived with the change.
        SymbolDefinitions notAtBase = await Client.GetDefinitionAsync(new SymbolAtRequest { PullRequest = pr, Path = ExportService, Side = CodeSide.Base, Line = 61, Column = 40 });
        Assert.Equal(SymbolStatus.NotAvailable, notAtBase.Status);
        Assert.Contains("isn't in the base's code", notAtBase.StatusMessage, StringComparison.Ordinal);

        SymbolHover whitespace = await Client.GetHoverAsync(At(pr, ExportService, 60, 0));
        Assert.Equal(SymbolStatus.NoSymbol, whitespace.Status);

        List<UsagesUpdate> usages = await UsagesAsync(pr, "README.md", 1, 0, UsageSearch.References);
        Assert.Equal(SymbolStatus.UnsupportedFile, Assert.Single(usages).Status);
    }

    [Fact]
    public async Task TheBaseSideIsBuiltOnTheFirstBaseRequestAndAnswersLikeHead()
    {
        WatchPullRequestRequest request = new() { Local = new LocalBranchRef { ClonePath = _repo.Value.Root, BaseRef = "main", HeadRef = FixtureRepository.HeadBranch } };
        (PullRequestRef pr, List<PullRequestEvent> events) = await OpenAsync(request);
        Assert.DoesNotContain(events, e => e.Progress is { Stage: "symbols" } p && p.Message.Contains("base", StringComparison.OrdinalIgnoreCase));

        // Base line 28 calls GetOrder, which the change renamed: its definition is the base's interface, on the base side.
        const string editModel = "src/Shop.Web/Pages/Orders/Edit.cshtml.cs";
        SymbolDefinitions definition = await Client.GetDefinitionAsync(new SymbolAtRequest { PullRequest = pr, Path = editModel, Side = CodeSide.Base, Line = 28, Column = 42 });
        Assert.Equal(SymbolStatus.Ready, definition.Status);
        SymbolLocation location = Assert.Single(definition.Definitions).Location;
        Assert.Equal(("src/Shop.Web/Services/IOrderService.cs", CodeSide.Base, "GetOrder(int, CancellationToken)"), (location.Path, location.Side, location.SymbolName));

        RepeatedField<SymbolUsage> usages = (await UsagesAsync(pr, location.Path, location.Line, location.Column, UsageSearch.References, CodeSide.Base))[^1].FinalUsages;
        SymbolUsage removed = Assert.Single(usages, u => u.Location.Path == editModel && u.Location.Line == 28);
        Assert.True(removed.Location.OnChangedLine);
        Assert.Equal(CodeSide.Base, removed.Location.Side);

        FileSymbols view = await Client.GetFileSymbolsAsync(new FileSymbolsRequest { PullRequest = pr, Path = "src/Shop.Web/Pages/Orders/Edit.cshtml", Side = CodeSide.Base });
        Assert.Equal(SymbolStatus.Ready, view.Status);
        Assert.Contains(view.Navigable, n => n.Kind == NavigationKind.Link && n.Target.Side == CodeSide.Base);

        SymbolSearchResults search = await Client.SearchSymbolsAsync(new SearchSymbolsRequest { PullRequest = pr, Query = "GetOrder", Side = CodeSide.Base });
        Assert.Contains(search.Results, r => r.Path == "src/Shop.Web/Services/IOrderService.cs" && r.Side == CodeSide.Base);

        // Its progress came under the symbols stage (events are replayed to a new watcher).
        List<PullRequestEvent> replayed = await EventsUntilAsync(request, e => e.Progress is { Stage: "symbols" } p && p.Message.StartsWith("Base symbols ready", StringComparison.Ordinal));
        Assert.Contains(replayed, e => e.Progress is { Stage: "symbols" } p && p.Message.StartsWith("Loading base symbols", StringComparison.Ordinal));
    }

    [Fact]
    public async Task ViewsScriptsAndStylesheetsAnswerThroughTheSameRpcs()
    {
        (PullRequestRef pr, List<PullRequestEvent> _) = await OpenAsync(new WatchPullRequestRequest { Local = new LocalBranchRef { ClonePath = _repo.Value.Root, BaseRef = "main", HeadRef = FixtureRepository.HeadBranch } });
        const string view = "src/Shop.Web/Pages/Orders/Edit.cshtml";
        const string editModel = "src/Shop.Web/Pages/Orders/Edit.cshtml.cs";

        FileSymbols file = await Client.GetFileSymbolsAsync(new FileSymbolsRequest { PullRequest = pr, Path = view });
        Assert.Equal(SymbolStatus.Ready, file.Status);
        Assert.Equal("Shop.Web", file.Project);
        NavigableSpan handler = Assert.Single(file.Navigable, n => n.Kind == NavigationKind.Link && n.Target.Path == editModel && n.Target.SymbolKind == CodeSymbolKind.Method);
        Assert.Contains("posts to handler `Save`", handler.Reason, StringComparison.Ordinal);
        Assert.Contains(file.Navigable, n => n.Kind == NavigationKind.Source && n.Target.Path == editModel && n.Target.SymbolName == "Order");
        Assert.Contains(file.Classifications, c => c.Classification == "property name");
        Assert.Contains(file.Outline, o => o.Name == "Scripts" && o.Kind == CodeSymbolKind.Section);
        Assert.NotEmpty(file.Folds);

        SymbolHover hover = await Client.GetHoverAsync(At(pr, view, handler.Line, handler.Column + 1));
        Assert.Equal(SymbolStatus.Ready, hover.Status);
        Assert.Contains("OnPostSaveAsync", hover.Signature, StringComparison.Ordinal);
        Assert.Contains("posts to handler `Save`", hover.LinkReason, StringComparison.Ordinal);
        Assert.Contains("OnPostSaveAsync", hover.Preview, StringComparison.Ordinal);
        Assert.Contains(hover.SignatureParts, p => p.Text == "OnPostSaveAsync" && p.Classification == "method name");

        RepeatedField<SymbolUsage> usages = (await UsagesAsync(pr, editModel, handler.Target.Line, handler.Target.Column + 1, UsageSearch.References))[^1].FinalUsages;
        Assert.Contains(usages, u => u.Kind == UsageKind.Request && u.Location.Path == view);
        Assert.Contains(usages, u => u.Kind == UsageKind.Request && u.Location.Path == "src/Shop.Web/wwwroot/js/pages/orders-edit.js");

        FileSymbols script = await Client.GetFileSymbolsAsync(new FileSymbolsRequest { PullRequest = pr, Path = "src/Shop.Web/wwwroot/js/partials/order-lines.js" });
        Assert.Equal(SymbolStatus.Ready, script.Status);
        Assert.Contains(script.Outline, o => o.Name == "render");
        FileSymbols style = await Client.GetFileSymbolsAsync(new FileSymbolsRequest { PullRequest = pr, Path = "src/Shop.Web/wwwroot/css/site.css" });
        Assert.Equal(SymbolStatus.Ready, style.Status);
        Assert.Contains(style.Navigable, n => n.Kind == NavigationKind.Link && n.Target.SymbolKind == CodeSymbolKind.Element);

        MemberLenses lenses = await Client.GetMemberLensesAsync(new MemberLensesRequest { PullRequest = pr, Path = view });
        Assert.Equal(SymbolStatus.Ready, lenses.Status);
        Assert.Empty(lenses.Lenses);
    }

    [Fact]
    public async Task APullRequestsBaseSideReadsTheMergeBase()
    {
        (PullRequestRef pr, List<PullRequestEvent> _) = await OpenAsync(new WatchPullRequestRequest { PullRequest = Pr });

        // ": BackgroundService" in a worker that was there before the change.
        SymbolDefinitions existing = await Client.GetDefinitionAsync(new SymbolAtRequest { PullRequest = pr, Path = WorkerScenario.ExistingWorkerPath, Side = CodeSide.Base, Line = 3, Column = 36 });
        Assert.Equal(SymbolStatus.Ready, existing.Status);
        Assert.True(Assert.Single(existing.Definitions).InMetadata);

        FileSymbols added = await Client.GetFileSymbolsAsync(new FileSymbolsRequest { PullRequest = pr, Path = WorkerScenario.NewWorkerPath, Side = CodeSide.Base });
        Assert.Equal(SymbolStatus.NotAvailable, added.Status);
        Assert.Contains("isn't in the base's code", added.StatusMessage, StringComparison.Ordinal);
    }

    [Fact]
    public async Task CancellingAUsageSearchStopsIt()
    {
        (PullRequestRef pr, List<PullRequestEvent> _) = await OpenAsync(new WatchPullRequestRequest { Local = new LocalBranchRef { ClonePath = _repo.Value.Root, BaseRef = "main", HeadRef = FixtureRepository.HeadBranch } });
        using CancellationTokenSource cts = new();
        using AsyncServerStreamingCall<UsagesUpdate> call = Client.FindUsages(new FindUsagesRequest { PullRequest = pr, Path = ExportService, Line = 61, Column = 40 }, cancellationToken: cts.Token);

        await cts.CancelAsync();
        RpcException error = await Assert.ThrowsAsync<RpcException>(async () =>
        {
            await foreach (UsagesUpdate _ in call.ResponseStream.ReadAllAsync(CancellationToken.None))
            {
            }
        });

        Assert.Equal(StatusCode.Cancelled, error.StatusCode);
    }

    [Fact]
    public async Task AWorkingTreesUncommittedCodeNavigates()
    {
        _repo.Value.Write("src/Shop.Web/Services/Scratch.cs", "namespace Shop.Web.Services;\n\npublic class Scratch(InvoiceService invoices)\n{\n    public object Use() => invoices.GetInvoicesForPeriodAsync(default, default, false);\n}\n");
        (PullRequestRef pr, List<PullRequestEvent> _) = await OpenAsync(new WatchPullRequestRequest { Local = new LocalBranchRef { ClonePath = _repo.Value.Root, BaseRef = "main", WorkingTree = true } });

        SymbolDefinitions definition = await Client.GetDefinitionAsync(At(pr, "src/Shop.Web/Services/Scratch.cs", 5, 40));
        Assert.Equal(InvoiceService, Assert.Single(definition.Definitions).Location.Path);

        RepeatedField<SymbolUsage> callers = (await UsagesAsync(pr, InvoiceService, 28, 35, UsageSearch.Callers))[^1].FinalUsages;
        SymbolUsage fromScratch = Assert.Single(callers, c => c.Location.Path == "src/Shop.Web/Services/Scratch.cs");
        Assert.True(fromScratch.Location.InChange);
        Assert.True(fromScratch.Location.OnChangedLine);
    }

    [Fact]
    public async Task APullRequestWithoutProjectFilesReadsItsCodeInTheFallbackProject()
    {
        (PullRequestRef pr, List<PullRequestEvent> events) = await OpenAsync(new WatchPullRequestRequest { PullRequest = Pr });
        Assert.Equal(SymbolStatus.Ready, Assert.Single(events, e => e.SymbolsReady is not null).SymbolsReady.Status);

        // "_context = context;" goes to the field the change added; ": BackgroundService" to the framework.
        SymbolDefinitions definition = await Client.GetDefinitionAsync(At(pr, WorkerScenario.NewWorkerPath, 9, 10));
        SymbolLocation location = Assert.Single(definition.Definitions).Location;
        Assert.Equal((WorkerScenario.NewWorkerPath, 5), (location.Path, location.Line));
        Assert.True(location.InChange);
        SymbolDefinition framework = Assert.Single((await Client.GetDefinitionAsync(At(pr, WorkerScenario.NewWorkerPath, 3, 45))).Definitions);
        Assert.True(framework.InMetadata);
        Assert.StartsWith("Microsoft.Extensions.Hosting.Abstractions", framework.Assembly, StringComparison.Ordinal);

        FileSymbols file = await Client.GetFileSymbolsAsync(new FileSymbolsRequest { PullRequest = pr, Path = WorkerScenario.NewWorkerPath });
        Assert.Equal("(files outside any project)", file.Project);
        Assert.Contains(file.Navigable, n => n.Reason == "BackgroundService" && n.Kind == NavigationKind.Metadata);
    }

    [Fact]
    public async Task TheSlicingReportCarriesSymbolFigures()
    {
        (PullRequestRef pr, List<PullRequestEvent> _) = await OpenAsync(new WatchPullRequestRequest { Local = new LocalBranchRef { ClonePath = _repo.Value.Root, BaseRef = "main", HeadRef = FixtureRepository.HeadBranch } });

        SlicingReportReply reply = await Client.GetSlicingReportAsync(new GetSlicingReportRequest { PullRequest = pr });

        Assert.True(reply.Passed, $"{reply.LeakField}: {reply.LeakToken} {reply.LeakProblem}");
        JsonNode symbols = JsonNode.Parse(reply.Text)!["symbols"]!;
        Assert.Equal("Ready", (string?)symbols["status"]);
        Assert.Equal(2, symbols["projectList"]!.AsArray().Count);
        Assert.True((double)symbols["repositoryNamed"]!["unresolvedPercent"]! <= 1.0);

        JsonNode markup = symbols["markup"]!;
        Assert.Equal("Ready", (string?)markup["status"]);
        Assert.Equal(21, (int)markup["viewsProjected"]!);
        Assert.Contains(markup["links"]!.AsArray(), l => (string?)l!["kind"] == "Handler" && (int)l["resolved"]! == 6);
        Assert.True((double)markup["razorIdentifiers"]!["unresolvedPercent"]! <= 1.0);
    }

    private static SymbolAtRequest At(PullRequestRef pr, string path, int line, int column) => new() { PullRequest = pr, Path = path, Line = line, Column = column };

    private async Task<List<UsagesUpdate>> UsagesAsync(PullRequestRef pr, string path, int line, int column, UsageSearch search, CodeSide side = CodeSide.Head)
    {
        using CancellationTokenSource cts = new(TimeSpan.FromSeconds(60));
        using AsyncServerStreamingCall<UsagesUpdate> call = Client.FindUsages(new FindUsagesRequest { PullRequest = pr, Path = path, Line = line, Column = column, Search = search, Side = side }, cancellationToken: cts.Token);
        List<UsagesUpdate> updates = new();
        await foreach (UsagesUpdate update in call.ResponseStream.ReadAllAsync(cts.Token))
        {
            updates.Add(update);
        }

        return updates;
    }

    /// <summary>Watches (events are replayed to a new watcher) until an event matches.</summary>
    private async Task<List<PullRequestEvent>> EventsUntilAsync(WatchPullRequestRequest request, Func<PullRequestEvent, bool> until)
    {
        using CancellationTokenSource cts = new(TimeSpan.FromSeconds(60));
        using AsyncServerStreamingCall<PullRequestEvent> call = Client.WatchPullRequest(request, cancellationToken: cts.Token);
        List<PullRequestEvent> events = new();
        await foreach (PullRequestEvent evt in call.ResponseStream.ReadAllAsync(cts.Token))
        {
            events.Add(evt);
            if (until(evt))
            {
                break;
            }
        }

        return events;
    }

    /// <summary>Watches until the analysis is complete and the symbols are ready (either can come first).</summary>
    private async Task<(PullRequestRef Pr, List<PullRequestEvent> Events)> OpenAsync(WatchPullRequestRequest request)
    {
        using CancellationTokenSource cts = new(TimeSpan.FromSeconds(90));
        using AsyncServerStreamingCall<PullRequestEvent> call = Client.WatchPullRequest(request, cancellationToken: cts.Token);
        List<PullRequestEvent> events = new();
        await foreach (PullRequestEvent evt in call.ResponseStream.ReadAllAsync(cts.Token))
        {
            events.Add(evt);
            if (evt.Failed is not null || (events.Any(e => e.Complete is not null) && events.Any(e => e.SymbolsReady is not null)))
            {
                break;
            }
        }

        Assert.DoesNotContain(events, e => e.Failed is not null);
        return (events.First(e => e.Snapshot is not null).Snapshot.PullRequest, events);
    }
}
