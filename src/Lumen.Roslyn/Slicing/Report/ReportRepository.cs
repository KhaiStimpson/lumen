namespace Lumen.Roslyn.Slicing.Report;

public sealed record ReportRepository
{
    public int Files { get; init; }

    public int CSharpFiles { get; init; }

    public int RazorFiles { get; init; }

    public int ScriptFiles { get; init; }

    public int WebFormsFiles { get; init; }

    public IReadOnlyDictionary<string, int> ByExtension { get; init; } = new SortedDictionary<string, int>(StringComparer.Ordinal);

    public IReadOnlyDictionary<string, int> NotIndexedByExtension { get; init; } = new SortedDictionary<string, int>(StringComparer.Ordinal);
}
