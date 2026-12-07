using Lumen.App.Services;
using Lumen.Contracts;

namespace Lumen.App.Tests;

/// <summary>Symbol calls through IReviewSource: fixtures say "not available"; the decorator answers from real code.</summary>
public sealed class SymbolReviewSourceTests
{
    private static readonly PullRequestRef Pr = new() { Owner = "local", Name = "shop", Number = 0 };

    private static string RazorFixture => Path.Combine(AppContext.BaseDirectory, "fixtures", "razor-pages-app-pr");

    [Fact]
    public async Task AFixtureAloneHasNoSymbolsAndSaysSo()
    {
        await using var source = new FixtureReviewSource(RazorFixture);
        IReviewSource review = source;

        var definition = await review.GetDefinitionAsync(new SymbolAtRequest { PullRequest = Pr, Path = "src/Shop.Web/Program.cs", Line = 1, Column = 0 }, CancellationToken.None);
        var usages = new List<UsagesUpdate>();
        await foreach (var update in review.FindUsagesAsync(new FindUsagesRequest { PullRequest = Pr, Path = "src/Shop.Web/Program.cs" }, CancellationToken.None))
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
        await using var source = await SymbolReviewSource.CreateAsync(
            new FixtureReviewSource(RazorFixture),
            SymbolReviewSource.FixtureHead,
            new Dictionary<string, IEnumerable<int>> { ["src/Shop.Web/Services/InvoiceService.cs"] = [28] });
        IReviewSource review = source;

        var definition = await review.GetDefinitionAsync(
            new SymbolAtRequest { PullRequest = Pr, Path = "src/Shop.Web/Services/InvoiceExportService.cs", Line = 61, Column = 40 },
            CancellationToken.None);

        var location = Assert.Single(definition.Definitions).Location;
        Assert.Equal(("src/Shop.Web/Services/InvoiceService.cs", 28), (location.Path, location.Line));
        Assert.True(location.OnChangedLine);

        var hover = await review.GetHoverAsync(new SymbolAtRequest { PullRequest = Pr, Path = "src/Shop.Web/Services/InvoiceExportService.cs", Line = 61, Column = 40 }, CancellationToken.None);
        Assert.Contains("GetInvoicesForPeriodAsync", hover.Signature, StringComparison.Ordinal);

        // Everything else still comes from the fixture.
        Assert.Equal(new FixtureReviewSource(RazorFixture).Description, review.Description);
    }
}
