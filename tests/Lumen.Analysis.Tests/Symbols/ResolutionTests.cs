using System.Text.Json.Nodes;
using Lumen.Analysis.Tests.Slicing;
using Lumen.Roslyn.Slicing.Report;
using Lumen.Roslyn.Symbols;
using Lumen.TestSupport;

namespace Lumen.Analysis.Tests.Symbols;

/// <summary>
/// How well symbols resolve on the fixture (a floor, so a regression shows), and the anonymized report's symbol section.
/// </summary>
public sealed class ResolutionTests
{
    private static readonly Lazy<Task<ResolutionSurvey>> Survey = new(async () =>
    {
        SymbolQueries queries = await SymbolQueryTests.QueriesAsync();
        return await ResolutionSurvey.RunAsync(queries.Workspace, TimeSpan.FromMinutes(5));
    });

    [Fact]
    public async Task TheFixtureResolvesAboveTheFloor()
    {
        ResolutionSurvey survey = await Survey.Value;

        Assert.False(survey.Sampled);
        Assert.Equal(2, survey.Projects.Count);
        Assert.All(survey.Projects, p => Assert.Empty(p.Project.PackagesMissing));

        // Measured at 100% (and 0.0% unresolved overall) when this test was written: a floor with a little room.
        Assert.True(survey.RepositoryNamed.ResolvedShare >= 0.99, $"repository names resolved: {survey.RepositoryNamed.ResolvedShare:P1}; lost: {string.Join(", ", survey.TopUnresolved.Keys)}");
        Assert.True(survey.All.UnresolvedShare <= 0.01, $"unresolved: {survey.All.UnresolvedShare:P1}; lost: {string.Join(", ", survey.TopUnresolved.Keys)}");
        Assert.True(survey.RepositoryNamed.SourceShare >= 0.9, $"repository names to source: {survey.RepositoryNamed.SourceShare:P1}");
    }

    [Fact]
    public async Task TheReportCarriesSymbolFiguresAndStillNamesNothing()
    {
        ResolutionSurvey survey = await Survey.Value;
        SlicingReportInput input = new SlicingReportInput(FixtureChange.Value.Graph, FixtureChange.Value.Facts, FixtureChange.Value.Slice())
        {
            Target = "LocalBranch",
            Symbols = survey,
            SymbolsStatus = "Ready",
        };

        SlicingReportExport export = SlicingReportWriter.Export(input, ["contoso", "shop", FixtureRepository.HeadBranch], new Random(3));

        Assert.True(export.Passed, export.Leak?.ToString());
        JsonNode symbols = JsonNode.Parse(export.Text)!["symbols"]!;
        Assert.Equal("Ready", (string?)symbols["status"]);
        Assert.Equal(2, (int)symbols["projects"]!);
        JsonArray projects = symbols["projectList"]!.AsArray();
        Assert.Equal(["P1", "P2"], projects.Select(p => (string?)p!["project"]).Order().ToList());
        Assert.Contains(projects, p => (string?)p!["kind"] == "Web" && (string?)p["framework"] == "NetCore" && (string?)p["frameworkVersion"] == "10.0");
        Assert.True((double)symbols["repositoryNamed"]!["sourcePercent"]! > 90);
        Assert.Contains(JsonNode.Parse(export.Text)!["summary"]!.AsArray(), l => ((string?)l)!.StartsWith("Symbols: 2 projects", StringComparison.Ordinal));
        foreach (string name in new[] { "Shop.Web", "Shop", "Contoso", "Invoice" })
        {
            Assert.DoesNotContain(name, export.Text, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void AReportWithoutSymbolsSaysWhy()
    {
        SlicingReportInput input = new SlicingReportInput(FixtureChange.Value.Graph, FixtureChange.Value.Facts, FixtureChange.Value.Slice()) { SymbolsStatus = "NotAvailable" };

        SlicingReportExport export = SlicingReportWriter.Export(input, [], new Random(3));

        Assert.True(export.Passed, export.Leak?.ToString());
        Assert.Equal("NotAvailable", (string?)JsonNode.Parse(export.Text)!["symbols"]!["status"]);
    }
}
