using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Media;
using AvaloniaEdit.Rendering;
using Lumen.App.Diff;
using Lumen.App.Diff.Symbols;
using Lumen.App.ViewModels;
using Lumen.App.Views;
using Lumen.Contracts;

namespace Lumen.App.Tests;

/// <summary>
/// Views, scripts, stylesheets and the base side through the navigation UI, with real engine answers, and the hover card's classified signature.
/// </summary>
public sealed class MarkupAndBaseTests
{
    private const string OrdersEdit = "src/Shop.Web/Pages/Orders/Edit.cshtml";
    private const string OrdersEditScript = "src/Shop.Web/wwwroot/js/pages/orders-edit.js";
    private const string SiteCss = "src/Shop.Web/wwwroot/css/site.css";
    private const string Cart = "src/Shop.Web/Services/CartService.cs";

    private static async Task GoToAsync(NavigationSession session, string word, int nth = 1)
    {
        await session.CaretOnAsync(word, nth);
        await session.PressAsync(PhysicalKey.F12);
        await Fixture.PumpAsync(20);
    }

    private static async Task BackToAsync(NavigationSession session, string path)
    {
        PullRequestViewModel pr = session.PullRequest;
        await pr.GoBackAsync();
        await Fixture.WaitUntilAsync(() => pr.ShownPath == path);
        await session.WaitForSymbolsAsync(path);
        await Fixture.PumpAsync(10);
    }

    [AvaloniaFact]
    public async Task HoverSignaturesAreClassifiedByTheEngine()
    {
        await using NavigationSession session = await NavigationSession.OpenAsync();
        PullRequestViewModel pr = session.PullRequest;
        await session.CaretOnAsync("GetInvoicesForPeriodAsync");
        await pr.ShowHoverAtCaretAsync();
        HoverCardViewModel hover = pr.Hover!;

        // Roslyn's display parts, not a guess from the words: the method, its types and its parameters each in their colour.
        Assert.Contains(hover.Signature, r => r.Text == "GetInvoicesForPeriodAsync" && r.Token == SyntaxToken.Method);
        Assert.Contains(hover.Signature, r => r.Text == "InvoiceService" && r.Token == SyntaxToken.Type);
        Assert.Contains(hover.Signature, r => r.Text.Trim() == "bool" && r.Token == SyntaxToken.Keyword);
        Assert.Contains(hover.Signature, r => r.Text == "from" && r.Token == SyntaxToken.Parameter);
        Assert.Equal(hover.SignatureText, string.Concat(hover.Signature.Select(r => r.Text)));
    }

    [AvaloniaFact]
    public async Task RazorLinksGoToThePartialTheTagHelperTheHandlerTheScriptAndTheModel()
    {
        await using NavigationSession session = await NavigationSession.OpenAsync(OrdersEdit, width: 1280);
        PullRequestViewModel pr = session.PullRequest;
        pr.ShowFullFile = true;
        await Fixture.PumpAsync(20);

        // A view's C# is classified (the view's own positions) and TextMate keeps the markup.
        Assert.NotEmpty(pr.CurrentSymbols.Head!.Classifications);
        Assert.Contains(pr.CurrentSymbols.Head.Navigable, n => n.Kind == NavigationKind.Link);
        await session.CaretOnAsync("Number");
        session.Capture("C1-razor-csharp.png");

        await session.CaretOnAsync("_OrderLines");
        await pr.ShowHoverAtCaretAsync();
        Assert.True(pr.Hover!.HasLinkReason);
        Assert.True(pr.Hover.HasPreview);
        session.Capture("C2-hover-link.png");
        pr.HideHover();

        await GoToAsync(session, "_OrderLines");
        Assert.Equal("src/Shop.Web/Pages/Shared/_OrderLines.cshtml", pr.ShownPath);
        Assert.NotNull(pr.DefinitionNote);
        await BackToAsync(session, OrdersEdit);

        await GoToAsync(session, "currency");
        Assert.Equal("src/Shop.Web/TagHelpers/CurrencyInputTagHelper.cs", pr.ShownPath);
        await BackToAsync(session, OrdersEdit);

        await GoToAsync(session, "Save");
        Assert.Equal("src/Shop.Web/Pages/Orders/Edit.cshtml.cs", pr.ShownPath);
        Assert.Contains("OnPostSaveAsync", session.Editor.TextView.Document!.GetText(session.Editor.TextView.Document.GetLineByNumber(session.Editor.CaretPosition.Line)), StringComparison.Ordinal);
        await BackToAsync(session, OrdersEdit);

        await GoToAsync(session, "orders");
        Assert.Equal(OrdersEditScript, pr.ShownPath);
        await BackToAsync(session, OrdersEdit);

        // @Model.Order.Number is C#: it goes to the property.
        await GoToAsync(session, "Number");
        Assert.Equal("src/Shop.Web/Data/Entities/Order.cs", pr.ShownPath);
    }

    [AvaloniaFact]
    public async Task ScriptsGoToTheHandlerTheElementAndTheirOwnNames()
    {
        await using NavigationSession session = await NavigationSession.OpenAsync(OrdersEditScript, width: 1280);
        PullRequestViewModel pr = session.PullRequest;
        pr.ShowFullFile = true;
        await Fixture.PumpAsync(20);
        session.Capture("C3-script-navigation.png");

        await GoToAsync(session, "handler");
        Assert.Equal("src/Shop.Web/Pages/Orders/Edit.cshtml.cs", pr.ShownPath);
        await BackToAsync(session, OrdersEditScript);

        await GoToAsync(session, "showErrors", nth: 2);
        Assert.Equal(OrdersEditScript, pr.ShownPath);
        Assert.Equal(session.Find("showErrors").Line, session.Editor.CaretFilePosition!.Value.Line);

        // `#order-total` goes to the element declaring the id in the view that loads the script.
        await BackToAsync(session, OrdersEditScript);
        NavigableSpan selector = pr.CurrentSymbols.Head!.Navigable.First(n => n.Kind == NavigationKind.Link && n.Reason.Contains("order-total", StringComparison.Ordinal));
        await pr.GoToDefinitionAsync(session.Editor.SymbolAt(new FilePosition(LineSide.Right, selector.Line, selector.Column))!);
        await Fixture.PumpAsync(20);
        Assert.Equal(OrdersEdit, pr.ShownPath);
    }

    [AvaloniaFact]
    public async Task StylesheetSelectorsGoToTheMarkupDeclaringThem()
    {
        await using NavigationSession session = await NavigationSession.OpenAsync(SiteCss, width: 1280);
        PullRequestViewModel pr = session.PullRequest;
        pr.ShowFullFile = true;
        await Fixture.PumpAsync(20);
        Assert.Contains(pr.CurrentSymbols.Head!.Navigable, n => n.Kind == NavigationKind.Link);
        session.Capture("C4-style-links.png");

        NavigableSpan link = pr.CurrentSymbols.Head.Navigable.First(n => n.Kind == NavigationKind.Link && n.Reason.Contains('#', StringComparison.Ordinal));
        SymbolPointer at = session.Editor.SymbolAt(new FilePosition(LineSide.Right, link.Line, link.Column))!;
        await pr.GoToDefinitionAsync(at);
        await Fixture.PumpAsync(20);
        Assert.True(pr.ShownPath!.EndsWith(".cshtml", StringComparison.Ordinal) || pr.DefinitionPicker is not null);
    }

    [AvaloniaFact]
    public async Task RemovedLinesHaveColoursDefinitionsHoverAndUsagesFromTheBase()
    {
        await using NavigationSession session = await NavigationSession.OpenAsync(Cart, withBase: true, width: 1280);
        PullRequestViewModel pr = session.PullRequest;
        await Fixture.WaitUntilAsync(() => pr.CurrentSymbols.IsReady(LineSide.Left), TimeSpan.FromSeconds(60));

        // The rewrite is behind a mechanical fold (reformatted); open it to read the removed lines.
        pr.ToggleFileFolds();
        await Fixture.PumpAsync(10);

        // A removed line: `var cart = GetCart();` on base line 22.
        FilePosition call = new(LineSide.Left, 22, 15);
        Assert.Equal(SyntaxToken.Method, SyntaxToken.For(pr.CurrentSymbols.ClassificationsOn(LineSide.Left, 22).First(c => c.Column == 15).Classification));
        Assert.True(session.Editor.Diff!.Shows(LineSide.Left, 22), session.Editor.Diff.Path + " " + session.Editor.Diff.Rows.Count + " " + string.Join(",", session.Editor.Diff.Rows.Take(12).Select(r => $"{r.Kind}:{r.OldNumber}/{r.NewNumber}")));
        SymbolPointer at = session.Editor.SymbolAt(call)!;
        Assert.NotNull(at.Span);

        await pr.ShowHoverAsync(at, quiet: false);
        Assert.True(pr.Hover is not null, pr.Toast + " span " + at.Span + " pos " + at.Position);
        Assert.Contains("GetCart", pr.Hover!.SignatureText, StringComparison.Ordinal);
        pr.HideHover();

        // Usages of a base-side symbol are the base's.
        await pr.FindUsagesAsync(pr.SymbolRequestAt(Cart, call), UsageSearch.References);
        Assert.All(pr.References!.Rows, r => Assert.Equal(CodeSide.Base, r.Location.Side));
        Assert.Contains(pr.References.Rows, r => r.IsDefinition && r.Line == 15);
        pr.CloseReferencesPanel();

        // F12 lands on the removed declaration (base line 15) in the diff.
        await pr.GoToDefinitionAsync(at);
        await Fixture.PumpAsync(20);
        Assert.Equal(Cart, pr.ShownPath);
        Assert.Equal(new FilePosition(LineSide.Left, 15, 14), session.Editor.CaretFilePosition!.Value with { Column = 14 });
        session.Capture("C5-base-side-navigation.png");

        // In split view the base side answers on the left.
        pr.ToggleSplitView();
        await Fixture.PumpAsync(20);
        DiffEditor left = session.View.SplitEditor.Left;
        Assert.NotNull(left.SymbolAt(call));

        // A base location outside the change opens as a base-side source view that says so.
        pr.ToggleSplitView();
        await pr.NavigateToAsync(new SymbolLocation { Path = "src/Shop.Web/Data/Entities/Customer.cs", Side = CodeSide.Base, Line = 5, Column = 13, Length = 8, SymbolName = "Customer" });
        await Fixture.PumpAsync(20);
        Assert.Equal(LineSide.Left, pr.Source!.Side);
        Assert.StartsWith("The base side", pr.SourceBanner, StringComparison.Ordinal);
        Assert.StartsWith("Base", pr.SourcePill, StringComparison.Ordinal);
    }

    [AvaloniaFact]
    public async Task GoingBackToABaseSideSourceViewShowsTheBaseSideAgain()
    {
        await using NavigationSession session = await NavigationSession.OpenAsync(withBase: true);
        PullRequestViewModel pr = session.PullRequest;
        await pr.OpenSourceAsync("src/Shop.Web/Data/Entities/Customer.cs", LineSide.Left);
        await Fixture.PumpAsync(20);
        await session.SelectAsync(NavigationSession.InvoiceService);

        await pr.GoBackAsync();

        Assert.Equal(LineSide.Left, pr.Source?.Side);
    }

    [AvaloniaFact]
    public async Task TheStatusLineShowsTheBaseWorkspaceLoadingAndThenSettles()
    {
        await using NavigationSession session = await NavigationSession.OpenAsync();
        PullRequestViewModel pr = session.PullRequest;
        await pr.ApplyAsync(new PullRequestEvent { Progress = new AnalysisProgress { Stage = PullRequestViewModel.SymbolsStage, Message = "Loading base symbols: reading 61 C# files and 2 project files…" } });
        Assert.True(pr.IsLoadingSymbols);
        Assert.StartsWith("Loading base symbols", pr.SymbolsStatusLabel, StringComparison.Ordinal);
        await pr.ApplyAsync(new PullRequestEvent { Progress = new AnalysisProgress { Stage = PullRequestViewModel.SymbolsStage, Message = "Base symbols ready: 61 files in 2 projects (0.3 s)." } });
        Assert.False(pr.IsLoadingSymbols);
    }

    [AvaloniaFact]
    public async Task PeekFitsTheNarrowSideOfTheSplitViewAt1280()
    {
        await using NavigationSession session = await NavigationSession.OpenAsync(width: 1280);
        PullRequestViewModel pr = session.PullRequest;

        // At 1280 the inspector docks (the sheet starts below 1200); split view reads side by side with it closed (I).
        pr.IsRightPaneOpen = false;
        pr.ToggleSplitView();
        await Fixture.PumpAsync(20);
        DiffEditor right = session.View.SplitEditor.Right;
        await session.CaretOnAsync("GetInvoicesForPeriodAsync", editor: right);
        await pr.PeekDefinitionAtCaretAsync();
        await Fixture.WaitUntilAsync(() => session.View.SplitEditor.CardFor(PeekViewModel.CardId) is { Bounds.Width: > 0 });
        await Fixture.PumpAsync(10);
        Control card = session.View.SplitEditor.CardFor(PeekViewModel.CardId)!;
        Assert.True(card.Bounds.Width <= right.TextView.Bounds.Width, $"card {card.Bounds.Width} side {right.TextView.Bounds.Width}");
        session.Capture("C6-peek-definition-split.png");
    }

    [AvaloniaFact]
    public async Task GetDefinitionOnALinkListsEveryTarget()
    {
        await using NavigationSession session = await NavigationSession.OpenAsync(OrdersEdit);
        SymbolDefinitions symbols = await session.Source.GetDefinitionAsync(
            session.PullRequest.SymbolRequestAt(OrdersEdit, session.PullRequest.CurrentSymbols.Head!.Navigable.First(n => n.Kind == NavigationKind.Link && n.Reason.Contains("partial", StringComparison.OrdinalIgnoreCase)) is var link
                ? new FilePosition(LineSide.Right, link.Line, link.Column)
                : default),
            CancellationToken.None);
        Assert.Equal(SymbolStatus.Ready, symbols.Status);
        Assert.Contains(symbols.Definitions, d => d.Location.Path.EndsWith("_OrderLines.cshtml", StringComparison.Ordinal));
    }
}
