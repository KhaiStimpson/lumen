using Lumen.Domain;
using Lumen.Roslyn;

namespace Lumen.Analysis.Tests;

public sealed class CodeLinkFinderTests
{
    private static readonly Dictionary<string, string> Sources = new()
    {
        ["src/Shipping/IShippingProvider.cs"] = """
            namespace Shop.Shipping;
            public interface IShippingProvider { Task<Finding[]> FetchAsync(string postcode); }
            public sealed record Finding(string Field, string Value);
            """,
        ["src/Shipping/PostProvider.cs"] = """
            namespace Shop.Shipping;
            public sealed class PostProvider(HttpClient http) : IShippingProvider
            {
                public Task<Finding[]> FetchAsync(string postcode) => Task.FromResult(System.Array.Empty<Finding>());
            }
            """,
        ["src/Shipping/Ingestion.cs"] = """
            namespace Shop.Shipping;
            public sealed class Ingestion
            {
                public Ingestion(IEnumerable<IShippingProvider> providers, Contacts contacts) { }
                public void Save(Finding finding) { }
            }
            """,
        ["src/Data/Contacts.cs"] = """
            namespace Crm.Data;
            public sealed class Contacts { public void Update() { var options = new Options(); } }
            """,
        ["src/Web/ContactPage.cs"] = """
            namespace Crm.Web;
            public sealed class ContactPage { public void Load(Ingestion ingestion) => ingestion.Save(null!); }
            """,
        ["src/Data/Options.cs"] = "namespace Crm.Data; public sealed class Options { }",
        ["src/Other/Options.cs"] = "namespace Crm.Other; public sealed class Options { }",
        ["src/Third/Options.cs"] = "namespace Crm.Third; public sealed class Options { }",
        ["tests/Crm.Tests/IngestionTests.cs"] = """
            namespace Crm.Tests;
            public sealed class IngestionTests
            {
                [Fact] public void Saves() => new Ingestion([new PostProvider(new HttpClient())], new Contacts()).Save(new Finding("a", "b"));
            }
            """,
    };

    private static IReadOnlyList<FileLink> Links => CodeLinkFinder.Find(Sources);

    private static LinkKind? Kind(string from, string to) =>
        Links.FirstOrDefault(l => l.From.EndsWith(from, StringComparison.Ordinal) && l.To.EndsWith(to, StringComparison.Ordinal))?.Kind;

    [Fact]
    public void AnImplementationLinksToItsInterface()
    {
        Assert.Equal(LinkKind.Implements, Kind("PostProvider.cs", "IShippingProvider.cs"));
    }

    [Fact]
    public void ConstructorParametersAreDependenciesEvenInsideGenerics()
    {
        Assert.Equal(LinkKind.DependsOn, Kind("Ingestion.cs", "IShippingProvider.cs"));
        Assert.Equal(LinkKind.DependsOn, Kind("Ingestion.cs", "Contacts.cs"));
    }

    [Fact]
    public void ANamedTypeElsewhereIsAReference()
    {
        Assert.Equal(LinkKind.References, Kind("ContactPage.cs", "Ingestion.cs"));

        // One way only: the interface doesn't use what implements or consumes it.
        Assert.Null(Kind("IShippingProvider.cs", "Ingestion.cs"));
        Assert.Null(Kind("IShippingProvider.cs", "PostProvider.cs"));
    }

    [Fact]
    public void ATestFilesLinksAreWhatItTests()
    {
        Assert.Equal(LinkKind.Tests, Kind("IngestionTests.cs", "Ingestion.cs"));
        Assert.Equal(LinkKind.Tests, Kind("IngestionTests.cs", "PostProvider.cs"));
        Assert.DoesNotContain(Links, l => l.To.StartsWith("tests/", StringComparison.Ordinal));
    }

    [Fact]
    public void ANameDeclaredInTooManyFilesLinksNothingAndFilesNeverLinkToThemselves()
    {
        Assert.DoesNotContain(Links, l => l.To.EndsWith("Options.cs", StringComparison.Ordinal));
        Assert.DoesNotContain(Links, l => l.From == l.To);
        Assert.Equal(Links.Count, Links.DistinctBy(l => (l.From, l.To)).Count());
    }
}
