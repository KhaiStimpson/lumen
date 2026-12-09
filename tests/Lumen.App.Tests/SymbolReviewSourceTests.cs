using Lumen.App.Services;
using Lumen.Contracts;

#pragma warning disable CA2000 // Test sources hold only in-memory fixture data (their DisposeAsync is a no-op) and the window and view models live for one test.

namespace Lumen.App.Tests;

/// <summary>Symbol calls through IReviewSource: fixtures say "not available"; the decorator answers from real code.</summary>
public sealed class SymbolReviewSourceTests
{
    private static readonly PullRequestRef Pr = new() { Owner = "local", Name = "shop", Number = 0 };

    private static string RazorFixture => Path.Combine(AppContext.BaseDirectory, "fixtures", "razor-pages-app-pr");

    [Fact]
    public async Task AFixtureAloneHasNoSymbolsAndSaysSo()
    {
        await using FixtureReviewSource source = new(RazorFixture);
        IReviewSource review = source;

        SymbolDefinitions definition = await review.GetDefinitionAsync(new SymbolAtRequest { PullRequest = Pr, Path = "src/Shop.Web/Program.cs", Line = 1, Column = 0 }, CancellationToken.None);
        List<UsagesUpdate> usages = new();
        await foreach (UsagesUpdate update in review.FindUsagesAsync(new FindUsagesRequest { PullRequest = Pr, Path = "src/Shop.Web/Program.cs" }, CancellationToken.None))
        {
            usages.Add(update);
        }

        Assert.Equal(SymbolStatus.NotAvailable, definition.Status);
        Assert.Equal(IReviewSource.NoSymbolsMessage, definition.StatusMessage);
        Assert.True(Assert.Single(usages).Done);
    }

    [Fact]
    public async Task TheDecoratorAnswersFromTheFixturesCode()
    {
        await using SymbolReviewSource source = await SymbolReviewSource.CreateAsync(
            new FixtureReviewSource(RazorFixture),
            SymbolReviewSource.FixtureHead,
            new Dictionary<string, IEnumerable<int>> { ["src/Shop.Web/Services/InvoiceService.cs"] = [28] });
        IReviewSource review = source;

        SymbolDefinitions definition = await review.GetDefinitionAsync(
            new SymbolAtRequest { PullRequest = Pr, Path = "src/Shop.Web/Services/InvoiceExportService.cs", Line = 61, Column = 40 },
            CancellationToken.None);

        SymbolLocation location = Assert.Single(definition.Definitions).Location;
        Assert.Equal(("src/Shop.Web/Services/InvoiceService.cs", 28), (location.Path, location.Line));
        Assert.True(location.OnChangedLine);

        SymbolHover hover = await review.GetHoverAsync(new SymbolAtRequest { PullRequest = Pr, Path = "src/Shop.Web/Services/InvoiceExportService.cs", Line = 61, Column = 40 }, CancellationToken.None);
        Assert.Contains("GetInvoicesForPeriodAsync", hover.Signature, StringComparison.Ordinal);

        // Everything else still comes from the fixture.
        await using FixtureReviewSource fixture = new(RazorFixture);
        Assert.Equal(fixture.Description, review.Description);
    }

    [Fact]
    public async Task TheDecoratorAnswersViewsAndTheBaseSideWhenGivenOne()
    {
        await using SymbolReviewSource source = await SymbolReviewSource.CreateAsync(
            new FixtureReviewSource(RazorFixture),
            SymbolReviewSource.FixtureHead,
            baseDirectory: SymbolReviewSource.FixtureBase,
            removedLines: new Dictionary<string, IEnumerable<int>> { ["src/Shop.Web/Pages/Orders/Edit.cshtml.cs"] = [28] });
        IReviewSource review = source;

        FileSymbols view = await review.GetFileSymbolsAsync(new FileSymbolsRequest { PullRequest = Pr, Path = "src/Shop.Web/Pages/Orders/Edit.cshtml" }, CancellationToken.None);
        Assert.Equal(SymbolStatus.Ready, view.Status);
        Assert.Contains(view.Navigable, n => n.Kind == NavigationKind.Link && n.Target.Path == "src/Shop.Web/Pages/Shared/_OrderLines.cshtml");

        // Base line 28 calls GetOrder, which the change renamed; the answer stays on the base side.
        SymbolDefinitions definition = await review.GetDefinitionAsync(
            new SymbolAtRequest { PullRequest = Pr, Path = "src/Shop.Web/Pages/Orders/Edit.cshtml.cs", Side = CodeSide.Base, Line = 28, Column = 42 },
            CancellationToken.None);
        SymbolLocation location = Assert.Single(definition.Definitions).Location;
        Assert.Equal(("src/Shop.Web/Services/IOrderService.cs", CodeSide.Base), (location.Path, location.Side));
    }
}
