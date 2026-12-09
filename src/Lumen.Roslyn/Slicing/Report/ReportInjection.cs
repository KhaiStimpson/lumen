namespace Lumen.Roslyn.Slicing.Report;

public sealed record ReportInjection
{
    public int Class { get; init; }

    public int Interface { get; init; }

    /// <summary><c>IEnumerable&lt;T&gt;</c>, <c>Lazy&lt;T&gt;</c>, <c>IOptions&lt;T&gt;</c> and the like.</summary>
    public int Wrapped { get; init; }

    /// <summary>Types the repository does not declare (framework or packages).</summary>
    public int External { get; init; }

    public int FromServices { get; init; }

    public int RazorInject { get; init; }

    /// <summary>Interfaces declared in the repository, by how many implementations they have ("0", "1", "2", "3", "4+").</summary>
    public IReadOnlyDictionary<string, int> InterfacesByImplementations { get; init; } = new SortedDictionary<string, int>(StringComparer.Ordinal);
}
