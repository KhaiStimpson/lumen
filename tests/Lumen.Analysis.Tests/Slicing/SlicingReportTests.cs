using System.Text.Json;
using System.Text.Json.Nodes;
using Lumen.Domain;
using Lumen.Roslyn.Slicing;
using Lumen.Roslyn.Slicing.Report;

namespace Lumen.Analysis.Tests.Slicing;

/// <summary>The anonymized slicing report on the Razor Pages fixture: what it says, what it never says, and its leak check.</summary>
public sealed class SlicingReportTests
{
    private static readonly string[] TargetNames = ["contoso", "shop", "AI change", "agent", "main", Lumen.TestSupport.FixtureRepository.HeadBranch];

    private static SlicingReportInput Input(SliceResult? result = null) =>
        new(FixtureChange.Value.Graph, FixtureChange.Value.Facts, result ?? FixtureChange.Value.Slice())
        {
            Target = "PullRequest",
            Times = new SliceRunTimes { Index = TimeSpan.FromMilliseconds(120), Links = TimeSpan.FromMilliseconds(80), Slicing = TimeSpan.FromMilliseconds(40), Total = TimeSpan.FromMilliseconds(240) },
            ViewTexts = ViewTexts(),
        };

    private static Dictionary<string, string> ViewTexts()
    {
        string head = Path.Combine(Lumen.TestSupport.FixtureRepository.FixtureDirectory, "head");
        return FixtureChange.Value.Graph.Index.Razor.Keys.ToDictionary(p => p, p => File.ReadAllText(Path.Combine(head, p)), StringComparer.Ordinal);
    }

    private static (SlicingReportExport Export, JsonNode Json) Export(int seed = 7, SliceResult? result = null)
    {
        SlicingReportExport export = SlicingReportWriter.Export(Input(result), TargetNames, new Random(seed));
        Assert.True(export.Passed, export.Leak?.ToString());
        return (export, JsonNode.Parse(export.Text)!);
    }

    [Fact]
    public void TheFixtureReportPassesTheLeakCheck()
    {
        (SlicingReportExport export, JsonNode json) = Export();
        Assert.Equal(SlicingReport.FormatName, (string?)json["format"]);
        Assert.Equal("PullRequest", (string?)json["target"]);
        Assert.False((bool)json["outcome"]!["fellBack"]!);
        File.WriteAllText(Path.Combine(Path.GetTempPath(), "lumen-slicing-report-fixture.json"), export.Text);
    }

    [Fact]
    public void NoNameFromTheFixtureAppears()
    {
        (SlicingReportExport export, JsonNode _) = Export();
        string text = export.Text;

        // Every changed path's file and folder names, and the names the fixture is built around.
        List<string> names = FixtureChange.Value.Facts.SelectMany(f => f.Path.Split('/'))
            .Select(s => s.Split('.')[0])
            .Where(s => s.Length > 3 && ReportAllowlist.Folder(s) is null && ReportAllowlist.FileName(s) is null)
            .Concat(["Contoso", "Invoice", "Customer", "Orders", "BulkEdit", "Checkout", "Shop", "Export", "Notes", "Dashboard", "PaymentGateway", "OrderService"])
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        Assert.NotEmpty(names);
        foreach (string name in names)
        {
            Assert.DoesNotContain(name, text, StringComparison.OrdinalIgnoreCase);
        }

        // No backticks (the slicer's reasons quote names in them) and no reason text.
        Assert.DoesNotContain("`", text, StringComparison.Ordinal);
        Assert.DoesNotContain(" injects ", text, StringComparison.Ordinal);
        Assert.DoesNotContain(" uses ", text, StringComparison.Ordinal);
    }

    [Fact]
    public void EveryChangedFileIsAccountedForUnderAStandIn()
    {
        (SlicingReportExport _, JsonNode json) = Export();
        List<ChangedFileFacts> facts = FixtureChange.Value.Facts;
        Assert.Equal(facts.Count, (int)json["change"]!["files"]!);
        Assert.Equal(facts.Sum(f => f.OpenLines), (int)json["change"]!["openLines"]!);

        List<string> files = json["slices"]!.AsArray().SelectMany(s => s!["files"]!.AsArray()).Select(f => (string)f!["file"]!).ToList();
        Assert.All(files, f => Assert.Matches("^F[0-9]+$", f));
        Assert.Equal(FixtureChange.Value.Slice().Slices.SelectMany(s => s.Files).Select(f => f.Path).Distinct().Count(), files.Distinct().Count());
        Assert.All(json["slices"]!.AsArray(), s => Assert.Matches("^S[0-9]+$", (string)s!["slice"]!));
    }

    [Fact]
    public void FilesSayWhyTheyAreThereAsAKind()
    {
        (SlicingReportExport _, JsonNode json) = Export();
        HashSet<string> vias = json["slices"]!.AsArray().SelectMany(s => s!["files"]!.AsArray()).Select(f => (string)f!["via"]!).ToHashSet();
        HashSet<string> allowed = Enum.GetNames<EdgeKind>().Concat([
            "Seed", "TestSeed", "Reached", "UsedBySlices", "UsedBySliceAndShared", "UsedByShared", "ReachedFromUnchanged", "UsedByUnchanged", "NothingUses",
            "Unreached", "Startup", "SiteWide", "Supporting", "Deleted", "Mechanical", "Other",
        ]).ToHashSet();
        Assert.Subset(allowed, vias);
        Assert.Contains("Seed", vias);
        Assert.Contains(nameof(EdgeKind.Injects), vias);
        Assert.Contains(nameof(EdgeKind.Script), vias);
        Assert.DoesNotContain("Other", vias);

        // What slicer/4 says about its groups comes through as classes, never as its words.
        Assert.Contains("UsedBySlices", vias);
        Assert.Contains("UsedBySliceAndShared", vias);
        Assert.Contains("ReachedFromUnchanged", vias);
        Assert.Contains("NothingUses", vias);
        Assert.Contains("Startup", vias);
    }

    [Fact]
    public void SharedGroupsSayHowManySlicesUseThemAndSupportingGroupsSayWhichTheyAre()
    {
        (SlicingReportExport _, JsonNode json) = Export();
        List<JsonNode> slices = json["slices"]!.AsArray().Select(s => s!).ToList();

        List<JsonNode> shared = slices.Where(s => (string)s["kind"]! == nameof(SliceKind.Shared)).ToList();
        Assert.NotEmpty(shared);
        Assert.All(shared, s => Assert.True((int)s["usedBy"]! >= 2));
        Assert.All(shared, s => Assert.Equal("UsedBySlices", (string)s["caption"]!));

        // A page points at the shared groups it uses by their stand-ins, and the counts agree.
        List<string> uses = slices.SelectMany(s => s["uses"]!.AsArray().Select(u => (string)u!)).ToList();
        Assert.NotEmpty(uses);
        Assert.All(uses, u => Assert.Matches("^S[0-9]+$", u));
        Assert.All(shared, s => Assert.Equal(uses.Count(u => u == (string)s["slice"]!), (int)s["usedBy"]!));

        List<(string Kind, string Group)> groups = slices.Select(s => (Kind: (string)s["kind"]!, Group: (string)s["group"]!)).ToList();
        Assert.Contains((nameof(SliceKind.Supporting), "SiteWide"), groups);
        Assert.Contains((nameof(SliceKind.Supporting), "BuildAndConfig"), groups);
        Assert.Contains((nameof(SliceKind.Feature), "PagesTogether"), groups);
        Assert.All(groups.Where(g => g.Kind == nameof(SliceKind.Supporting)), g => Assert.NotEqual("Other", g.Group));

        // No file is in two slices any more, and the summary says so.
        Assert.Equal(0, (int)json["diagnostics"]!["repeatedFiles"]!);
    }

    [Fact]
    public void ConventionsAreCounted()
    {
        (SlicingReportExport _, JsonNode json) = Export();
        JsonNode conventions = json["conventions"]!;
        RepositoryIndex index = FixtureChange.Value.Graph.Index;
        Assert.Equal(index.Razor.Values.Count(v => v.PageRoute is not null), (int)conventions["pages"]!);
        Assert.Equal(1, (int)conventions["areas"]!);
        Assert.True((int)conventions["partials"]! >= 2);
        Assert.True((int)conventions["layouts"]! >= 1);
        Assert.True((int)conventions["scripts"]!["tagInPage"]! + (int)conventions["scripts"]!["afterSectionScripts"]! > 0);
        Assert.True((int)conventions["scripts"]!["viewsWithSectionScripts"]! > 0);
        Assert.True((int)conventions["injection"]!["interface"]! > 0);
        Assert.True((int)conventions["injection"]!["class"]! > 0);
        Assert.NotNull(conventions["injection"]!["interfacesByImplementations"]!["1"]);
        Assert.True((int)json["links"]!["byKind"]!["Injects"]! > 0);
        Assert.NotNull(json["links"]!["possibleByReason"]!["SeveralImplementations"]);
    }

    [Fact]
    public void DiagnosticsMatchTheSlicesInTheReport()
    {
        (SlicingReportExport _, JsonNode json) = Export();
        JsonArray slices = json["slices"]!.AsArray();
        JsonNode diagnostics = json["diagnostics"]!;
        List<JsonNode?> features = slices.Where(s => (string?)s!["kind"] == "Feature").ToList();
        Assert.Equal(features.Count, (int)diagnostics["featureSlices"]!);
        Assert.Equal(features.Count(s => (int)s!["fileCount"]! == 1), (int)diagnostics["oneFileSlices"]!);

        List<IGrouping<string, string>> placements = slices.SelectMany(s => s!["files"]!.AsArray().Select(f => (string)f!["file"]!)).GroupBy(f => f).Where(g => g.Count() > 1).ToList();
        Assert.Equal(placements.Count, (int)diagnostics["repeatedFiles"]!);
        foreach (JsonNode? file in slices.SelectMany(s => s!["files"]!.AsArray()).Where(f => placements.Any(p => p.Key == (string)f!["file"]!)))
        {
            Assert.NotEmpty(file!["alsoIn"]!.AsArray());
        }

        double share = (double)diagnostics["outsideFeatureShare"]!;
        Assert.InRange(share, 0, 1);
        Assert.NotEmpty(json["summary"]!.AsArray());
        Assert.NotEmpty(json["edges"]!.AsArray());
    }

    [Fact]
    public void StandInsChangeFromReportToReport()
    {
        JsonNode first = Export(seed: 1).Json;
        JsonNode second = Export(seed: 2).Json;
        List<string> firstOrder = first["slices"]!.AsArray().SelectMany(s => s!["files"]!.AsArray()).Select(f => (string)f!["file"]!).ToList();
        List<string> secondOrder = second["slices"]!.AsArray().SelectMany(s => s!["files"]!.AsArray()).Select(f => (string)f!["file"]!).ToList();
        Assert.NotEqual(firstOrder, secondOrder);

        // The numbers don't move.
        Assert.Equal(first["change"]!.ToJsonString(), second["change"]!.ToJsonString());
        Assert.Equal(first["conventions"]!.ToJsonString(), second["conventions"]!.ToJsonString());
        Assert.Equal((int)first["diagnostics"]!["repeatedOpenLines"]!, (int)second["diagnostics"]!["repeatedOpenLines"]!);
    }

    [Fact]
    public void AFallbackIsReportedByItsClassOnly()
    {
        SliceResult fellBack = SliceResult.Fallback("No changed page, controller, endpoint, hosted service, middleware or filter: showing the file list.", TimeSpan.FromSeconds(1));
        (SlicingReportExport export, JsonNode json) = Export(result: fellBack);
        Assert.True((bool)json["outcome"]!["fellBack"]!);
        Assert.Equal("NoEntryPoint", (string?)json["outcome"]!["fallbackClass"]);
        Assert.Empty(json["slices"]!.AsArray());
        Assert.DoesNotContain("controller, endpoint", export.Text, StringComparison.Ordinal);
    }

    // ---------------------------------------------------------------- the leak check

    [Fact]
    public void APlantedFileNameIsCaughtAndItsFieldNamed()
    {
        SlicingReportInput input = Input();
        BuiltReport built = SlicingReportBuilder.Build(input, new Random(3));
        List<ReportSlice> slices = built.Report.Slices.ToList();
        List<ReportSliceFile> files = slices[0].Files.ToList();
        files[0] = files[0] with { Folder = files[0].Folder + "/Invoices" };
        slices[0] = slices[0] with { Files = files };
        string leaked = SlicingReportWriter.Serialize(built.Report with { Slices = slices });

        ReportLeak? leak = ReportLeakCheck.Check(leaked, Tokens(input), built.StandIns);

        Assert.NotNull(leak);
        Assert.Equal("$.slices[0].files[0].folder", leak.Field);
        Assert.Equal("Invoices", leak.Token);
        Assert.Contains("folder name", leak.Problem, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("OnPostPreviewAsync", "member name")]
    [InlineData("ExportModel", "type name")]
    [InlineData("contoso", "repository")]
    [InlineData("Shop.Web.Pages.Invoices", "")]
    public void PlantedNamesAreCaughtWherever(string planted, string what)
    {
        SlicingReportInput input = Input();
        BuiltReport built = SlicingReportBuilder.Build(input, new Random(3));
        string leaked = SlicingReportWriter.Serialize(built.Report with { Summary = [.. built.Report.Summary, "open " + planted] });

        ReportLeak? leak = ReportLeakCheck.Check(leaked, Tokens(input), built.StandIns);

        Assert.NotNull(leak);
        Assert.StartsWith("$.summary[", leak.Field, StringComparison.Ordinal);
        Assert.Contains(what, leak.Problem, StringComparison.Ordinal);
    }

    [Fact]
    public void AWordNoIndexSawIsCaughtToo()
    {
        SlicingReportInput input = Input();
        BuiltReport built = SlicingReportBuilder.Build(input, new Random(3));
        string leaked = SlicingReportWriter.Serialize(built.Report with { Summary = ["open Zanzibar lines"] });

        ReportLeak? leak = ReportLeakCheck.Check(leaked, Tokens(input), built.StandIns);

        Assert.NotNull(leak);
        Assert.Equal("Zanzibar", leak.Token);
        Assert.Contains("neither a report word", leak.Problem, StringComparison.Ordinal);
    }

    [Fact]
    public void TheTargetIsOnlyEverItsKind()
    {
        SlicingReportExport export = SlicingReportWriter.Export(Input() with { Target = "Invoices" }, TargetNames, new Random(1));
        Assert.True(export.Passed);
        Assert.Equal("LocalBranch", (string?)JsonNode.Parse(export.Text)!["target"]);
    }

    [Fact]
    public void UnknownSliceFieldsAreReducedToStandIns()
    {
        // A later slicer may add fields (a group heading, an "also in" pointer); they come through as stand-ins and numbers.
        ProbeFile probe = new ProbeFile("src/Shop.Web/Pages/Invoices/Export.cshtml", 3, "page `Invoices/Export`") { GroupHeading = "Invoices", AlsoIn = ["src/Shop.Web/Pages/Invoices/Index.cshtml"], Weight = 3, Kind = SliceKind.Shared };
        HashSet<string> known = new HashSet<string>(StringComparer.Ordinal) { "Path", "Order", "Why", "EqualityContract" };
        Dictionary<string, string> standIns = new Dictionary<string, string>(StringComparer.Ordinal);
        string StandIn(string text) => standIns.TryGetValue(text, out string? s) ? s : standIns[text] = $"V{standIns.Count + 1}";

        SortedDictionary<string, object> extra = SlicingReportBuilder.ExtraFields(probe, known, StandIn);

        Assert.Equal(["alsoIn", "groupHeading", "kind", "weight"], extra.Keys);
        Assert.Equal(3, extra["weight"]);
        Assert.Equal("Shared", extra["kind"]);
        Assert.Equal("V1", extra["groupHeading"]);
        Assert.Equal(["V2"], (List<string>)extra["alsoIn"]);
    }

    private static Dictionary<string, string> Tokens(SlicingReportInput input) =>
        ReportLeakCheck.RepositoryTokens(input.Graph.Index, input.Facts.Select(f => f.Path), input.Result, TargetNames);

    /// <summary>A slice file with fields a later slicer might add.</summary>
    private sealed record ProbeFile(string Path, int Order, string Why)
    {
        public string GroupHeading { get; init; } = "";

        public IReadOnlyList<string> AlsoIn { get; init; } = [];

        public int Weight { get; init; }

        public SliceKind Kind { get; init; }
    }

    [Fact]
    public void TheReportRoundTripsAsJson()
    {
        (SlicingReportExport export, JsonNode _) = Export();
        JsonElement report = JsonSerializer.Deserialize<JsonElement>(export.Text);
        Assert.Equal(JsonValueKind.Object, report.ValueKind);
    }
}
