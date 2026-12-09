using Lumen.Domain;
using Lumen.Roslyn.Slicing;

namespace Lumen.Analysis.Tests.Slicing;

/// <summary>Every file a change deletes sits in one Deleted slice, so the reviewer confirms the removals in one place.</summary>
public sealed class SliceDeletedFilesTests
{
    // The repository at head: the deleted files are gone from it.
    private static readonly (string Path, string Text)[] Repository =
    [
        ("Pages/Contact/Index.cshtml", "@page\n@model Crm.Pages.Contact.IndexModel\n<h1>Contact</h1>"),
        ("Pages/Contact/Index.cshtml.cs", "using Crm.Services; namespace Crm.Pages.Contact; public class IndexModel(ContactService contacts) : PageModel { public void OnGet() { } }"),
        ("Services/ContactService.cs", "namespace Crm.Services; public sealed class ContactService { public int Count() => 1; }"),
        ("Services/CustomerDirectory.cs", "namespace Crm.Services; public sealed class CustomerDirectory { }"),
    ];

    private static readonly string[] Deleted =
    [
        "Services/LegacyContactService.cs",
        "Pages/Contact/Old.cshtml",
        "Pages/Contact/Old.cshtml.cs",
        "tests/Crm.Tests/LegacyContactServiceTests.cs",
        "wwwroot/js/legacy.js",
    ];

    private static SliceResult Slice(IEnumerable<string> modified, IEnumerable<string> deleted, IEnumerable<string>? renamed = null, bool deletedMechanical = false)
    {
        LinkGraph graph = LinkResolver.Build(RepositoryIndex.Build(Repository.Select(f => new KeyValuePair<string, string>(f.Path, f.Text))));
        List<ChangedFileFacts> facts = modified.Select(p => new ChangedFileFacts(p, FileChangeKind.Modified, new HashSet<int> { 1 }, 5, false, 5))
            .Concat((renamed ?? []).Select(p => new ChangedFileFacts(p, FileChangeKind.Renamed, new HashSet<int>(), 0, true, 0)))
            .Concat(deleted.Select(p => new ChangedFileFacts(p, FileChangeKind.Deleted, new HashSet<int>(), 20, deletedMechanical, deletedMechanical ? 0 : 20)))
            .ToList();
        return Slicer.Slice(graph, facts);
    }

    [Fact]
    public void EveryDeletedFileIsInOneDeletedSliceAndNowhereElse()
    {
        SliceResult result = Slice(["Pages/Contact/Index.cshtml", "Pages/Contact/Index.cshtml.cs", "Services/ContactService.cs"], Deleted);

        Slice deleted = Assert.Single(result.Slices, s => s.Kind == SliceKind.Deleted);
        Assert.Equal(Deleted.Order(StringComparer.Ordinal), deleted.Files.Select(f => f.Path).Order(StringComparer.Ordinal));
        Assert.All(deleted.Files, f => Assert.Equal("removed in this change", f.Why));
        Assert.All(result.Slices.Where(s => s.Kind != SliceKind.Deleted), s => Assert.DoesNotContain(s.Files, f => Deleted.Contains(f.Path)));

        // A deleted test is a deletion first: it stays out of Tests slices and every other slice.
        Assert.Contains(deleted.Files, f => f.Path == "tests/Crm.Tests/LegacyContactServiceTests.cs");
        Assert.DoesNotContain(result.Slices.Where(s => s.Kind != SliceKind.Deleted), s => s.Files.Any(f => TestPaths.IsTest(f.Path)));
    }

    [Fact]
    public void ItsIdIsStableSoReviewedMarksAndUrlsSurviveAReanalysis()
    {
        SliceResult result = Slice(["Pages/Contact/Index.cshtml"], Deleted);

        Slice deleted = Assert.Single(result.Slices, s => s.Kind == SliceKind.Deleted);
        Assert.Equal(Domain.Slice.IdFor(SliceKind.Deleted, "deleted"), deleted.Id);
        Assert.Equal("Deleted files", deleted.Title);
    }

    [Fact]
    public void ADeletionProvenMechanicalIsStillListedAsADeletion()
    {
        SliceResult result = Slice(["Pages/Contact/Index.cshtml"], ["Services/LegacyContactService.cs"], deletedMechanical: true);

        Assert.Contains(Assert.Single(result.Slices, s => s.Kind == SliceKind.Deleted).Files, f => f.Path == "Services/LegacyContactService.cs");
        Assert.DoesNotContain(result.Slices, s => s.Kind == SliceKind.MechanicalOnly);
    }

    [Fact]
    public void ARenameIsNotADeletion()
    {
        SliceResult result = Slice(["Pages/Contact/Index.cshtml"], [], renamed: ["Services/CustomerDirectory.cs"]);

        Assert.DoesNotContain(result.Slices, s => s.Kind == SliceKind.Deleted);
        Assert.Contains(result.Slices, s => s.Files.Any(f => f.Path == "Services/CustomerDirectory.cs"));
    }

    [Fact]
    public void NoDeletionsMeansNoDeletedSlice()
    {
        SliceResult result = Slice(["Pages/Contact/Index.cshtml", "Services/ContactService.cs"], []);

        Assert.DoesNotContain(result.Slices, s => s.Kind == SliceKind.Deleted);
    }

    [Fact]
    public void AServiceWithNoChangedPageIsStillSlicedBesideTheDeletions()
    {
        // Only a service changed and a test was deleted: no entry point, but the service says which page reaches it.
        SliceResult result = Slice(["Services/ContactService.cs"], ["tests/Crm.Tests/LegacyContactServiceTests.cs"]);

        Assert.False(result.FellBack);
        Assert.Equal([SliceKind.UnlinkedUsed, SliceKind.Deleted], result.Slices.Select(s => s.Kind));
        Assert.Equal("reached from page `Contact/Index`, unchanged", result.Slices[0].Files.Single().Why);
    }
}
