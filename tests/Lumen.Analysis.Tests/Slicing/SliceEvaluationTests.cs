using System.Globalization;
using System.Text;
using System.Text.Json;
using Lumen.Domain;
using Lumen.Roslyn.Slicing;
using Lumen.TestSupport;
using Xunit.Abstractions;

namespace Lumen.Analysis.Tests.Slicing;

/// <summary>
/// Phase 4's yardstick: the slicer against the fixture's answer key, written by a separate agent that never saw the
/// slicer. Reports file- and member-level precision and recall, Shared and Unlinked placement, slice sizes and the
/// share of the lines to read that sits outside feature slices. The targets are recorded in docs/overhaul.md.
/// <para>
/// The key was written when a file two slices reach was listed in both. Since slicer/4 every file has one home, so the
/// key is read that way: a file it lists in two slices is expected in a shared group, and its Unlinked files (which it
/// doubts itself for host and config files) are expected anywhere outside the feature slices and Shared.
/// </para>
/// </summary>
public sealed class SliceEvaluationTests(ITestOutputHelper output)
{
    /// <summary>Agreed targets (docs/overhaul.md, Phase 4 results). Precision and recall are file-level, micro-averaged.</summary>
    public const double TargetPrecision = 0.85;

    public const double TargetRecall = 0.85;

    public const int MaxSliceFiles = 15;

    public const double MaxUnlinkedSharedShare = 0.35;

    [Fact]
    public void SlicesMatchTheAnswerKey()
    {
        var change = FixtureChange.Value;
        var result = change.Slice();
        var report = Evaluate(result, change);
        output.WriteLine(report.Text);

        Assert.False(result.FellBack, result.FallbackReason);
        Assert.True(report.FilePrecision >= TargetPrecision, $"file precision {report.FilePrecision:P1} < {TargetPrecision:P0}");
        Assert.True(report.FileRecall >= TargetRecall, $"file recall {report.FileRecall:P1} < {TargetRecall:P0}");
        Assert.True(report.LargestSlice <= MaxSliceFiles, $"largest slice has {report.LargestSlice} files");
        Assert.True(report.UnlinkedSharedShare <= MaxUnlinkedSharedShare, $"Outside feature slices: {report.UnlinkedSharedShare:P1} of the lines to read");
    }

    [Fact]
    public void EveryChangedFileHasExactlyOneHome()
    {
        var change = FixtureChange.Value;
        var placed = change.Slice().Slices.SelectMany(s => s.Files).Select(f => f.Path).ToList();

        Assert.Equal(change.Facts.Select(f => f.Path).Order(StringComparer.Ordinal), placed.Order(StringComparer.Ordinal));
    }

    [Fact]
    public void SharedCodeIsGroupedAndNamedAndEachPagePointsAtWhatItShares()
    {
        var result = FixtureChange.Value.Slice();
        var shared = result.Slices.Where(s => s.Kind == SliceKind.Shared).ToList();

        // The order service brings its contract, repository and calculator, and its tests are read with it.
        var orders = shared.Single(s => s.Title.StartsWith("OrderService and ", StringComparison.Ordinal));
        Assert.StartsWith("used by ", orders.Caption, StringComparison.Ordinal);
        Assert.EndsWith(" slices", orders.Caption, StringComparison.Ordinal);
        Assert.Contains(orders.Files, f => f.Path.EndsWith("Data/Repositories/OrderRepository.cs", StringComparison.Ordinal) && f.Why == "`OrderService` injects `IOrderRepository` → `OrderRepository` (shared code)");
        Assert.Contains(orders.Files, f => f.Path.EndsWith("Services/OrderServiceTests.cs", StringComparison.Ordinal));

        // The partial two pages render, with its script, is one group that says who uses it.
        var lines = shared.Single(s => s.Files.Any(f => f.Path.EndsWith("_OrderLines.cshtml", StringComparison.Ordinal)));
        Assert.Equal("_OrderLines.cshtml and 1 more", lines.Title);
        Assert.StartsWith("used by Orders ", lines.Caption, StringComparison.Ordinal);

        // Edit's own script uses the partial's script too: one slice directly and shared code besides is still shared.
        Assert.Equal("used by Orders / Edit and by shared code", lines.Files.Single(f => f.Path.EndsWith("order-lines.js", StringComparison.Ordinal)).Why);

        // Checkout and Details changed only themselves (the rest of what they use is shared): one slice for the two.
        var two = result.Slices.Single(s => s.Title == "Orders · 2 pages");
        Assert.Equal(["Checkout.cshtml.cs", "Details.cshtml.cs", "Checkout.cshtml"], two.Files.Select(f => Path.GetFileName(f.Path)));
        Assert.Contains(lines.Id, two.Uses);
        var edit = result.Slices.Single(s => s.Title == "Orders / Edit");
        Assert.Contains(lines.Id, edit.Uses);
        Assert.Contains(orders.Id, edit.Uses);

        // Site-wide files and startup are not "nothing uses it".
        var site = result.Slices.Single(s => s.Title == "Site-wide and startup");
        Assert.Equal(["Program.cs", "site.css", "site.js"], site.Files.Select(f => Path.GetFileName(f.Path)));
        Assert.DoesNotContain(result.Slices.Where(s => s.Kind == SliceKind.UnlinkedUnused).SelectMany(s => s.Files), f => !f.Path.EndsWith(".cs", StringComparison.Ordinal));
    }

    [Fact]
    public void EveryChangedFileLandsSomewhereAndNoSliceMergesAcrossPossibleLinks()
    {
        var change = FixtureChange.Value;
        var result = change.Slice();
        var placed = result.Slices.SelectMany(s => s.Files).Select(f => f.Path).ToHashSet(StringComparer.Ordinal);

        Assert.All(change.Facts, f => Assert.Contains(f.Path, placed));
        Assert.DoesNotContain(result.Slices, s => s.Files.Count == 0);

        // Near-misses: the second payment gateway stays out of Checkout; the site-wide script joins no page.
        var checkout = result.Slices.Single(s => s.Files.Any(f => f.Path.EndsWith("Orders/Checkout.cshtml.cs", StringComparison.Ordinal)));
        Assert.DoesNotContain(checkout.Files, f => f.Path.EndsWith("BankTransferPaymentGateway.cs", StringComparison.Ordinal));
        Assert.Contains(checkout.PossibleLinks, l => l.To.EndsWith("BankTransferPaymentGateway.cs", StringComparison.Ordinal));
        Assert.DoesNotContain(result.Slices.Where(s => s.Kind == SliceKind.Feature).SelectMany(s => s.Files), f => f.Path.EndsWith("wwwroot/js/site.js", StringComparison.Ordinal));

        // Three EditModels, three slices.
        Assert.Equal(3, result.Slices.Count(s => s.SeedPath.EndsWith("/Edit.cshtml", StringComparison.Ordinal)));
    }

    [Fact]
    public void EveryFileSaysWhyItIsInItsSliceAndReadingOrderHolds()
    {
        var result = FixtureChange.Value.Slice();

        foreach (var slice in result.Slices)
        {
            Assert.All(slice.Files, f => Assert.False(string.IsNullOrWhiteSpace(f.Why)));
            Assert.Equal(slice.Files.OrderBy(f => f.Order).Select(f => f.Path), slice.Files.Select(f => f.Path));
        }

        var edit = result.Slices.Single(s => s.SeedPath == "src/Shop.Web/Pages/Orders/Edit.cshtml");
        Assert.Equal("Orders / Edit", edit.Title);
        Assert.Contains(edit.Files, f => f.Path.EndsWith("orders-edit.js", StringComparison.Ordinal) && f.Why == "`Edit.cshtml` loads `orders-edit.js`");
        var view = edit.Files.Single(f => f.Path.EndsWith("Edit.cshtml", StringComparison.Ordinal)).Order;
        var script = edit.Files.Single(f => f.Path.EndsWith("orders-edit.js", StringComparison.Ordinal)).Order;
        Assert.True(view < script);
    }

    [Fact]
    public void LargeSlicesSplitIntoHandlerSections()
    {
        var result = FixtureChange.Value.Slice(new SlicerOptions { SectionFiles = 3, SectionLines = 50 });
        var export = result.Slices.Single(s => s.SeedPath.EndsWith("Pages/Invoices/Export.cshtml", StringComparison.Ordinal));

        Assert.Equal(["Page", "OnPostPreview"], export.Sections);
        Assert.All(export.Files, f => Assert.False(string.IsNullOrEmpty(f.Section)));

        // The script that calls ?handler=Preview is read with that handler; what both handlers use stays with the page.
        Assert.Equal("OnPostPreview", export.Files.Single(f => f.Path.EndsWith("invoices-export.js", StringComparison.Ordinal)).Section);
        Assert.Equal("Page", export.Files.Single(f => f.Path.EndsWith("Services/InvoiceExportService.cs", StringComparison.Ordinal)).Section);

        // A page whose handlers all use the same code is not split: one heading is no split.
        var customers = result.Slices.Single(s => s.SeedPath.EndsWith("Pages/Customers/Edit.cshtml", StringComparison.Ordinal));
        Assert.Empty(customers.Sections);
    }

    // ---------------------------------------------------------------- evaluation

    public sealed record Report(double FilePrecision, double FileRecall, double MemberPrecision, double MemberRecall, int LargestSlice, double UnlinkedSharedShare, string Text);

    internal static Report Evaluate(SliceResult result, FixtureChange change)
    {
        using var key = JsonDocument.Parse(File.ReadAllText(Path.Combine(FixtureRepository.FixtureDirectory, "answer-key.json")));
        var root = key.RootElement;
        var text = new StringBuilder();
        int tp = 0, predicted = 0, expected = 0, mtp = 0, mpredicted = 0, mexpected = 0;
        var features = result.Slices.Where(s => s.Kind == SliceKind.Feature).ToList();
        var matched = new HashSet<string>(StringComparer.Ordinal);
        text.AppendLine(CultureInfo.InvariantCulture, $"{"slice",-34} {"exp",4} {"got",4} {"tp",4}  missing / extra");
        // One home per file: what the key lists in two slices is expected in a shared group.
        var inSeveral = root.GetProperty("slices").EnumerateArray().SelectMany(s => s.GetProperty("files").EnumerateArray().Select(f => f.GetString()!))
            .GroupBy(f => f, StringComparer.Ordinal).Where(g => g.Count() > 1).Select(g => g.Key).ToHashSet(StringComparer.Ordinal);
        // Pages that changed only themselves are read together by folder: the key's slices for those pages are
        // expected, together, in that one slice.
        var keyed = root.GetProperty("slices").EnumerateArray()
            .Select(slice => (Slice: slice, Seed: slice.GetProperty("seed").GetString()!))
            .Select(x => (x.Slice, Mine: features.FirstOrDefault(s => s.SeedPath == x.Seed) ?? features.FirstOrDefault(s => s.Files.Any(f => f.Path == x.Seed || f.Path == x.Seed + ".cs"))))
            .GroupBy(x => x.Mine?.Id ?? x.Slice.GetProperty("seed").GetString()!, StringComparer.Ordinal);
        foreach (var group in keyed)
        {
            var name = string.Join(" + ", group.Select(x => x.Slice.GetProperty("name").GetString()));
            var want = group.SelectMany(x => x.Slice.GetProperty("files").EnumerateArray()).Select(f => f.GetString()!).Where(f => !inSeveral.Contains(f)).ToHashSet(StringComparer.Ordinal);
            var wantMembers = group.SelectMany(x => x.Slice.GetProperty("members").EnumerateArray()).Select(f => f.GetString()!).ToHashSet(StringComparer.Ordinal);
            var mine = group.First().Mine;
            var got = mine?.Files.Select(f => f.Path).ToHashSet(StringComparer.Ordinal) ?? [];
            var gotMembers = mine?.Files.SelectMany(f => f.Members.Select(m => $"{f.Path}::{m}")).ToHashSet(StringComparer.Ordinal) ?? [];
            if (mine is not null)
            {
                matched.Add(mine.Id);
            }

            var hit = got.Intersect(want).Count();
            tp += hit;
            predicted += got.Count;
            expected += want.Count;
            mtp += gotMembers.Intersect(wantMembers).Count();
            mpredicted += gotMembers.Count;
            mexpected += wantMembers.Count;
            text.AppendLine(CultureInfo.InvariantCulture, $"{name,-34} {want.Count,4} {got.Count,4} {hit,4}  -[{Short(want.Except(got))}] +[{Short(got.Except(want))}]");
            if (Environment.GetEnvironmentVariable("LUMEN_SLICE_MEMBERS") == "1")
            {
                text.AppendLine(CultureInfo.InvariantCulture, $"    members -[{string.Join(", ", wantMembers.Except(gotMembers).Select(m => m.Split("::")[1]))}]");
                text.AppendLine(CultureInfo.InvariantCulture, $"    members +[{string.Join(", ", gotMembers.Except(wantMembers).Select(m => m.Split("::")[1]))}]");
            }
        }

        foreach (var extra in features.Where(s => !matched.Contains(s.Id)))
        {
            predicted += extra.Files.Count;
            text.AppendLine(CultureInfo.InvariantCulture, $"(extra) {extra.Title,-26} {0,4} {extra.Files.Count,4} {0,4}  +[{Short(extra.Files.Select(f => f.Path))}]");
        }

        // Shared and Unlinked count as two more "slices" each, so misplacing a file there costs precision and recall too.
        void Bucket(string name, IEnumerable<string> want, params SliceKind[] kinds)
        {
            var wantSet = want.ToHashSet(StringComparer.Ordinal);
            var got = result.Slices.Where(s => kinds.Contains(s.Kind)).SelectMany(s => s.Files).Select(f => f.Path).ToHashSet(StringComparer.Ordinal);
            var hit = got.Intersect(wantSet).Count();
            tp += hit;
            predicted += got.Count;
            expected += wantSet.Count;
            text.AppendLine(CultureInfo.InvariantCulture, $"{name,-34} {wantSet.Count,4} {got.Count,4} {hit,4}  -[{Short(wantSet.Except(got))}] +[{Short(got.Except(wantSet))}]");
        }

        Bucket("Shared groups", root.GetProperty("shared").EnumerateArray().Select(e => e.GetString()!).Concat(inSeveral), SliceKind.Shared);
        var unlinked = root.GetProperty("unlinked");
        Bucket("No changed entry point",
            unlinked.GetProperty("usedOutside").EnumerateArray().Concat(unlinked.GetProperty("nothingUses").EnumerateArray()).Select(e => e.GetString()!),
            SliceKind.UnlinkedUsed, SliceKind.UnlinkedUnused, SliceKind.Group, SliceKind.Supporting);
        Bucket("Mechanical only", root.GetProperty("mechanicalOnly").EnumerateArray().Select(e => e.GetString()!), SliceKind.MechanicalOnly);

        var precision = predicted == 0 ? 0 : (double)tp / predicted;
        var recall = expected == 0 ? 0 : (double)tp / expected;
        var memberPrecision = mpredicted == 0 ? 0 : (double)mtp / mpredicted;
        var memberRecall = mexpected == 0 ? 0 : (double)mtp / mexpected;
        var largest = features.Count == 0 ? 0 : features.Max(s => s.Files.Count);
        var open = change.Facts.ToDictionary(f => f.Path, f => f.OpenLines, StringComparer.Ordinal);
        var toRead = change.Facts.Sum(f => f.OpenLines);
        var unlinkedShared = result.Slices.Where(s => s.Kind is not (SliceKind.Feature or SliceKind.MechanicalOnly or SliceKind.Deleted))
            .SelectMany(s => s.Files).Sum(f => open.GetValueOrDefault(f.Path));
        var share = toRead == 0 ? 0 : (double)unlinkedShared / toRead;
        text.AppendLine(CultureInfo.InvariantCulture, $"File precision {precision:P1} ({tp}/{predicted}), recall {recall:P1} ({tp}/{expected})");
        text.AppendLine(CultureInfo.InvariantCulture, $"Member precision {memberPrecision:P1} ({mtp}/{mpredicted}), recall {memberRecall:P1} ({mtp}/{mexpected})");
        text.AppendLine(CultureInfo.InvariantCulture, $"Largest feature slice: {largest} files; slices: {features.Count} feature, {result.Slices.Count - features.Count} other");
        text.AppendLine(CultureInfo.InvariantCulture, $"Outside feature slices: {unlinkedShared:N0} of {toRead:N0} lines to read ({share:P1}); sliced in {result.Duration.TotalMilliseconds:N0} ms");
        return new Report(precision, recall, memberPrecision, memberRecall, largest, share, text.ToString());
    }

    private static string Short(IEnumerable<string> paths) => string.Join(", ", paths.Select(Path.GetFileName));
}
