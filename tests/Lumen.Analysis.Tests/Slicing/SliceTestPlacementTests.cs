using Lumen.Domain;
using Lumen.Roslyn.Slicing;

namespace Lumen.Analysis.Tests.Slicing;

/// <summary>Where changed tests land: with the code they test, never in a slice of their own beside real pages.</summary>
public sealed class SliceTestPlacementTests
{
    private static readonly (string Path, string Text)[] Repository =
    [
        ("Pages/Contact/Index.cshtml", "@page\n@model Crm.Pages.Contact.IndexModel\n<h1>Contact</h1>"),
        ("Pages/Contact/Index.cshtml.cs", "using Crm.Services; namespace Crm.Pages.Contact; public class IndexModel(ContactService contacts) : PageModel { public void OnGet() { } }"),
        ("Services/ContactService.cs", "namespace Crm.Services; public sealed class ContactService { public int Count() => 1; }"),
        ("Translators/AppHeaderTranslator.cs", "namespace Crm.Translators; public sealed class AppHeaderTranslator { public string Translate() => \"\"; }"),
        ("tests/Crm.Tests/ContactServiceTests.cs", "using Crm.Services; using Xunit; namespace Crm.Tests; public class ContactServiceTests { [Fact] public void Counts() => Assert.Equal(1, new ContactService().Count()); }"),
        ("tests/Crm.Tests/AppHeaderTranslatorTests.cs", "using Crm.Translators; using Xunit; namespace Crm.Tests; public class AppHeaderTranslatorTests { [Fact] public void Translates() => Assert.Equal(\"\", new AppHeaderTranslator().Translate()); }"),
    ];

    private static SliceResult Slice(params string[] changed)
    {
        LinkGraph graph = LinkResolver.Build(RepositoryIndex.Build(Repository.Select(f => new KeyValuePair<string, string>(f.Path, f.Text))));
        List<ChangedFileFacts> facts = changed.Select(p => new ChangedFileFacts(p, FileChangeKind.Added, new HashSet<int> { 1 }, 5, false, 5)).ToList();
        return Slicer.Slice(graph, facts);
    }

    [Fact]
    public void ATestOfCodeNoPageReachesSitsBesideThatCodeNotInASliceOfItsOwn()
    {
        SliceResult result = Slice(
            "Pages/Contact/Index.cshtml", "Pages/Contact/Index.cshtml.cs", "Services/ContactService.cs",
            "Translators/AppHeaderTranslator.cs", "tests/Crm.Tests/ContactServiceTests.cs", "tests/Crm.Tests/AppHeaderTranslatorTests.cs");

        Assert.DoesNotContain(result.Slices, s => s.Title.StartsWith("Tests / ", StringComparison.Ordinal));

        Slice page = Assert.Single(result.Slices, s => s.Kind == SliceKind.Feature);
        Assert.Contains(page.Files, f => f.Path == "tests/Crm.Tests/ContactServiceTests.cs");

        Slice translator = Assert.Single(result.Slices, s => s.Files.Any(f => f.Path == "Translators/AppHeaderTranslator.cs"));
        SliceFile test = Assert.Single(translator.Files, f => f.Path == "tests/Crm.Tests/AppHeaderTranslatorTests.cs");
        Assert.Contains("tests `AppHeaderTranslator`", test.Why, StringComparison.Ordinal);
    }

    [Fact]
    public void AChangeWithNoEntryPointKeepsTheTestBesideItsCodeAndListsNoFileTwice()
    {
        SliceResult result = Slice("Translators/AppHeaderTranslator.cs", "tests/Crm.Tests/AppHeaderTranslatorTests.cs");

        // No slice per test class any more: the translator, and its test beside it.
        Slice slice = Assert.Single(result.Slices);
        Assert.Equal(SliceKind.UnlinkedUnused, slice.Kind);
        Assert.Equal(["Translators/AppHeaderTranslator.cs", "tests/Crm.Tests/AppHeaderTranslatorTests.cs"], slice.Files.Select(f => f.Path));
        Assert.DoesNotContain(result.Slices, s => s.Seed == SeedKind.TestOnly);
    }
}
