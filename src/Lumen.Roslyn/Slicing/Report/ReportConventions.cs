namespace Lumen.Roslyn.Slicing.Report;

/// <summary>The repository's conventions as counts: they decide which link rules matter.</summary>
public sealed record ReportConventions
{
    public int Pages { get; init; }

    /// <summary>Pages whose <c>@page</c> directive has a route template.</summary>
    public int PagesWithRouteTemplate { get; init; }

    public int PageModels { get; init; }

    public int Areas { get; init; }

    public int Partials { get; init; }

    public int Layouts { get; init; }

    public int ViewImports { get; init; }

    public int ViewStarts { get; init; }

    public int ViewComponentClasses { get; init; }

    public int ViewComponentViews { get; init; }

    public int TagHelperClasses { get; init; }

    public int OtherViews { get; init; }

    public int Controllers { get; init; }

    public int MinimalApiRoutes { get; init; }

    public int HostedServices { get; init; }

    public int DbContexts { get; init; }

    public int Interfaces { get; init; }

    public int TestFiles { get; init; }

    public int WebFormsPages { get; init; }

    public int WebFormsControls { get; init; }

    public int WebFormsMasters { get; init; }

    public ReportScriptLoading Scripts { get; init; } = new();

    public ReportInjection Injection { get; init; } = new();

    /// <summary>Element ids by how many views declare each one ("1", "2", "3", "4-10", "11-100", "101+").</summary>
    public IReadOnlyDictionary<string, int> IdsByDeclaringViews { get; init; } = new SortedDictionary<string, int>(StringComparer.Ordinal);
}
