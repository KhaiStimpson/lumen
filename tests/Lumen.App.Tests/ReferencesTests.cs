using System.Runtime.CompilerServices;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Lumen.App.Diff;
using Lumen.App.ViewModels;
using Lumen.App.Views;
using Lumen.Contracts;

namespace Lumen.App.Tests;

/// <summary>Find all references, go to implementation, callers, bases and F8 in the real window.</summary>
public sealed class ReferencesTests
{
    private const string Checkout = "src/Shop.Web/Pages/Orders/Checkout.cshtml.cs";
    private const string OrderEntity = "src/Shop.Web/Data/Entities/Order.cs";
    private const string BankTransfer = "src/Shop.Web/Services/BankTransferPaymentGateway.cs";

    [AvaloniaFact]
    public async Task ShiftF12ListsReferencesByFileChangedFirstAndTheFinalListReplacesTheStream()
    {
        await using NavigationSession session = await NavigationSession.OpenAsync(OrderEntity);
        PullRequestViewModel pr = session.PullRequest;
        pr.ShowFullFile = true;
        await Fixture.PumpAsync(20);
        await session.CaretOnAsync("Order");

        await session.PressAsync(PhysicalKey.F12, RawInputModifiers.Shift);
        ReferencesViewModel panel = pr.References!;
        await Fixture.WaitUntilAsync(() => !panel.IsSearching, TimeSpan.FromSeconds(30));
        await Fixture.PumpAsync(10);

        Assert.Equal("References", panel.Heading);
        Assert.Equal("class Shop.Web.Data.Entities.Order", panel.Symbol);
        Assert.False(panel.IsStreamed);
        Assert.Matches(@"^\d+ references?, \d+ outside this change$", panel.Summary);
        Assert.True(panel.Count >= 10 && panel.OutsideCount > 0 && panel.InChangeCount > 0, panel.Summary + " " + panel.Message + " " + string.Join(" | ", panel.Rows.Select(r => $"{r.Usage.Kind} {r.Path}:{r.Line}")));

        // Definitions first, then changed files, each file's place in the change written out.
        Assert.True(panel.Rows[0].IsDefinition, string.Join(" | ", panel.Rows.Select(r => $"{r.Usage.Kind} {r.Path}:{r.Line} {r.InChange}")));
        Assert.Equal("definition", panel.Rows[0].KindLabel);
        List<ReferenceGroupViewModel> groups = panel.Groups.ToList();
        Assert.All(groups, g => Assert.True(g.ChangeLabel is "in this change" or "outside this change"));
        int firstOutside = groups.FindIndex(g => !g.InChange);
        Assert.True(firstOutside < 0 || groups.Skip(firstOutside).All(g => !g.InChange || g.Rows.Any(r => r.IsDefinition)));
        ReferenceRowViewModel call = panel.Rows.First(r => !r.IsDefinition);
        Assert.Equal("Order", call.Name);
        Assert.True(call.HasEnclosing);
        Assert.Contains(groups, g => !g.InChange);
        Assert.True(Avalonia.Controls.ControlExtensions.FindControl<ReferencesView>(session.View, "ReferencesHost")!.IsEffectivelyVisible);
        session.Capture("A1-find-references.png");

        // The filter: outside this change only.
        panel.Filter = ReferenceFilter.Outside;
        Assert.All(panel.Visible, r => Assert.False(r.InChange));
        panel.Filter = ReferenceFilter.InChange;
        Assert.All(panel.Visible, r => Assert.True(r.InChange));
        panel.Filter = ReferenceFilter.All;

        // Arrows move without going anywhere; Enter goes and the panel stays.
        Assert.True(session.View.FindControl<ReferencesView>("ReferencesHost")!.IsKeyboardFocusWithin);
        await session.PressAsync(PhysicalKey.ArrowDown);
        ReferenceRowViewModel target = panel.Selected!;
        Assert.Same(panel.Visible[1], target);
        int backBefore = pr.History.Back.Count;
        await session.PressAsync(PhysicalKey.Enter);
        await Fixture.PumpAsync(20);
        Assert.Same(panel, pr.References);
        Assert.Equal(target.Path, pr.ShownPath);
        Assert.Equal(backBefore + 1, pr.History.Back.Count);

        // F8 steps to the next result; F8 back onto the same result adds no history.
        await session.PressAsync(PhysicalKey.F8);
        await Fixture.PumpAsync(20);
        Assert.Same(panel.Visible[2 % panel.Visible.Count], panel.Opened);
        int afterStep = pr.History.Back.Count;
        await session.PressAsync(PhysicalKey.F8, RawInputModifiers.Shift);
        await Fixture.PumpAsync(20);
        Assert.Same(panel.Visible[1], panel.Opened);
        Assert.Equal(afterStep + 1, pr.History.Back.Count);
        await panel.OpenAsync(panel.Opened);
        Assert.Equal(afterStep + 1, pr.History.Back.Count);

        // A new search replaces the old one; Esc closes the panel and hands the keyboard back.
        session.View.FindControl<ReferencesView>("ReferencesHost")!.FocusList();
        await session.PressAsync(PhysicalKey.Escape);
        Assert.Null(pr.References);
    }

    [AvaloniaFact]
    public void AFinishedSearchSaysWhatItMayHaveMissedAndStillThatItFoundNothing()
    {
        ReferencesViewModel panel = new(UsageSearch.References, "total", _ => Task.CompletedTask, _ => { }, CancellationToken.None);

        panel.Apply(new UsagesUpdate { Status = SymbolStatus.Ready, StatusMessage = "Types aren't worked out.", Done = true });

        Assert.Equal(("Types aren't worked out.", "No references found.", false), (panel.Note, panel.EmptyLabel, panel.HasMessage));
    }

    [AvaloniaFact]
    public async Task ResultsStreamWithProgressAndCancelKeepsWhatWasFound()
    {
        await using NavigationSession session = await NavigationSession.OpenAsync(NavigationSession.InvoiceService);
        PullRequestViewModel pr = session.PullRequest;
        TaskCompletionSource gate = new();
        session.Source.UsagesOverride = (request, ct) => SlowStream(gate.Task, ct);
        await session.CaretOnAsync("GetInvoicesForPeriodAsync");
        Task search = pr.FindAllReferencesAtCaretAsync();
        await Fixture.WaitUntilAsync(() => pr.References is { Rows.Count: 2 });
        ReferencesViewModel panel = pr.References!;

        Assert.True(panel.IsSearching);
        Assert.True(panel.IsStreamed);
        Assert.Equal("Searching… searched 3 of 12 files", panel.ProgressLabel);
        Assert.True(session.View.FindControl<ReferencesView>("ReferencesHost")!.FindControl<TextBlock>("ReferencesStreaming")!.IsEffectivelyVisible);
        session.Capture("A2-find-references-streaming.png");

        panel.Cancel();
        await search;
        Assert.False(panel.IsSearching);
        Assert.Equal(2, panel.Rows.Count);
        Assert.StartsWith("Stopped", panel.Message, StringComparison.Ordinal);
        gate.TrySetResult();
    }

    [AvaloniaFact]
    public async Task ClosingThePanelDuringASearchEndsItQuietly()
    {
        await using NavigationSession session = await NavigationSession.OpenAsync(NavigationSession.InvoiceService);
        PullRequestViewModel pr = session.PullRequest;
        TaskCompletionSource never = new();
        session.Source.UsagesOverride = (request, ct) => SlowStream(never.Task, ct);
        await session.CaretOnAsync("GetInvoicesForPeriodAsync");
        Task search = pr.FindAllReferencesAtCaretAsync();
        await Fixture.WaitUntilAsync(() => pr.References is { Rows.Count: 2 });

        pr.CloseReferencesPanel();
        await search;

        Assert.Null(pr.References);
    }

    [AvaloniaFact]
    public async Task ANewSearchStopsACallerSearchThatHasNotAnsweredYet()
    {
        await using NavigationSession session = await NavigationSession.OpenAsync(NavigationSession.InvoiceService);
        PullRequestViewModel pr = session.PullRequest;
        TaskCompletionSource gate = new();
        session.Source.UsagesOverride = (request, ct) => request.Search == UsageSearch.Callers ? SlowStream(gate.Task, ct) : SlowStream(Task.CompletedTask, ct);
        await session.CaretOnAsync("GetInvoicesForPeriodAsync");

        Task callers = pr.FindCallersAtCaretAsync();
        await pr.FindAllReferencesAtCaretAsync();
        gate.TrySetResult();
        await callers;

        Assert.Equal(UsageSearch.References, pr.References!.Search);
    }

    private static async IAsyncEnumerable<UsagesUpdate> SlowStream(Task gate, [EnumeratorCancellation] CancellationToken ct)
    {
        yield return new UsagesUpdate { Status = SymbolStatus.Ready, Symbol = "Task<List<Invoice>> InvoiceService.GetInvoicesForPeriodAsync(…)", SymbolKind = CodeSymbolKind.Method };
        UsagesUpdate update = new() { Status = SymbolStatus.Ready, SearchedDocuments = 3, TotalDocuments = 12 };
        update.Usages.Add(Usage(NavigationSession.InvoiceService, 28, inChange: true, UsageKind.Definition));
        update.Usages.Add(Usage(NavigationSession.ExportService, 40, inChange: true, UsageKind.Reference));
        yield return update;
        await gate.WaitAsync(ct);
    }

    internal static SymbolUsage Usage(string path, int line, bool inChange, UsageKind kind, string enclosing = "Caller()") => new()
    {
        Kind = kind,
        Enclosing = enclosing,
        Location = new SymbolLocation
        {
            Path = path,
            Line = line,
            Column = 4,
            Length = 25,
            LineText = "    GetInvoicesForPeriodAsync(from, to);",
            SymbolName = "GetInvoicesForPeriodAsync",
            InChange = inChange,
        },
    };

    [AvaloniaFact]
    public async Task CtrlF12WithSeveralImplementationsListsThemAndWithOneGoesStraightThere()
    {
        await using NavigationSession session = await NavigationSession.OpenAsync(Checkout);
        PullRequestViewModel pr = session.PullRequest;
        pr.ShowFullFile = true;
        await Fixture.PumpAsync(20);

        await session.CaretOnAsync("IPaymentGateway");
        await session.PressAsync(PhysicalKey.F12, RawInputModifiers.Control);
        await Fixture.WaitUntilAsync(() => pr.References is { IsSearching: false }, TimeSpan.FromSeconds(30));
        ReferencesViewModel panel = pr.References!;
        Assert.Equal("Implementations", panel.Heading);
        Assert.Equal(["BankTransferPaymentGateway.cs", "CardPaymentGateway.cs"], panel.Groups.Select(g => g.FileName).Order());
        Assert.All(panel.Rows, r => Assert.Equal("implementation", r.KindLabel));
        Assert.Matches(@"^2 implementations, \d outside this change$", panel.Summary);
        session.Capture("A3-go-to-implementation.png");

        // Alt+Home on a class with one base goes straight to it.
        await session.SelectAsync(BankTransfer);
        await Fixture.PumpAsync(20);
        pr.CloseReferencesPanel();
        await session.CaretOnAsync("BankTransferPaymentGateway");
        await session.PressAsync(PhysicalKey.Home, RawInputModifiers.Alt);
        await Fixture.WaitUntilAsync(() => pr.ShownPath == "src/Shop.Web/Services/IPaymentGateway.cs", TimeSpan.FromSeconds(30));
        Assert.Null(pr.References);
        Assert.True(pr.IsSourceView);
    }

    [AvaloniaFact]
    public async Task CallersListTheCallSitesWithTheCallingMember()
    {
        await using NavigationSession session = await NavigationSession.OpenAsync(NavigationSession.InvoiceService);
        PullRequestViewModel pr = session.PullRequest;
        await session.CaretOnAsync("GetInvoicesForPeriodAsync");

        // Ctrl+K, Ctrl+T: Visual Studio's call hierarchy chord.
        await session.PressChordAsync(PhysicalKey.K, RawInputModifiers.Control, PhysicalKey.T, RawInputModifiers.Control);
        await Fixture.WaitUntilAsync(() => !session.ViewModel.Palette.IsOpen && (pr.References is { IsSearching: false } || pr.ShownPath != NavigationSession.InvoiceService), TimeSpan.FromSeconds(30));

        if (pr.References is { } panel)
        {
            Assert.Equal("Callers", panel.Heading);
            Assert.All(panel.Rows, r => Assert.Equal("call", r.KindLabel));
            Assert.All(panel.Rows, r => Assert.True(r.HasEnclosing));
            session.Capture("A4-callers.png");
        }
        else
        {
            Assert.Equal(NavigationSession.ExportService, pr.ShownPath);
        }
    }

    [AvaloniaFact]
    public async Task FindReferencesOnAPageHandlerListsTheFormAndTheAjaxCallThatReachIt()
    {
        await using NavigationSession session = await NavigationSession.OpenAsync("src/Shop.Web/Pages/Orders/Edit.cshtml.cs");
        PullRequestViewModel pr = session.PullRequest;
        await session.CaretOnAsync("OnPostSaveAsync");

        await pr.FindAllReferencesAtCaretAsync();
        ReferencesViewModel panel = pr.References!;
        Assert.False(panel.IsSearching);
        List<ReferenceRowViewModel> request = panel.Rows.Where(r => r.Usage.Kind == UsageKind.Request).ToList();
        Assert.Contains(request, r => r.Path.EndsWith("Orders/Edit.cshtml", StringComparison.Ordinal) && r.KindLabel == "posts to");
        Assert.Contains(request, r => r.Path.EndsWith("orders-edit.js", StringComparison.Ordinal));
        Assert.All(request, r => Assert.True(r.HasEnclosing));
        session.Capture("A5-handler-usages-from-markup.png");

        // Going to the form says why in words.
        await panel.OpenAsync(request.First(r => r.Path.EndsWith(".cshtml", StringComparison.Ordinal)));
        await Fixture.PumpAsync(20);
        Assert.EndsWith("Orders/Edit.cshtml", pr.ShownPath, StringComparison.Ordinal);
        Assert.Contains("Save", pr.DefinitionNote, StringComparison.Ordinal);
    }

    [AvaloniaFact]
    public void UsageKindsReadAsWords()
    {
        Assert.Equal("renders", UsageLabels.For(new SymbolUsage { Kind = UsageKind.Render }));
        Assert.Equal("posts to", UsageLabels.For(new SymbolUsage { Kind = UsageKind.Request, Enclosing = "`Edit.cshtml` posts to handler `Save` on page `Orders/Edit`" }));
        Assert.Equal("calls", UsageLabels.For(new SymbolUsage { Kind = UsageKind.Request, Enclosing = "`orders-edit.js` calls `?handler=Save`" }));
        Assert.Equal("model of", UsageLabels.For(new SymbolUsage { Kind = UsageKind.ViewModel }));
        Assert.Equal("used as tag helper", UsageLabels.For(new SymbolUsage { Kind = UsageKind.TagHelper }));
        Assert.Equal("selects", UsageLabels.For(new SymbolUsage { Kind = UsageKind.Selector }));
        Assert.Equal("loads", UsageLabels.For(new SymbolUsage { Kind = UsageKind.Load }));
        ReferenceRowViewModel row = new(Usage("a.cs", 3, inChange: false, UsageKind.Reference));
        Assert.Equal(("", "GetInvoicesForPeriodAsync", "(from, to);"), (row.Before, row.Name, row.After));
    }
}
