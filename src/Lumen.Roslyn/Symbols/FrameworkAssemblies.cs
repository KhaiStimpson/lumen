namespace Lumen.Roslyn.Symbols;

/// <summary>Reference assemblies chosen for one project: their paths, simple names, and a note when a fallback was used.</summary>
public sealed record FrameworkAssemblies(IReadOnlyList<string> Paths, string? Note)
{
    public static readonly FrameworkAssemblies None = new([], "no reference assemblies were found");

    public IReadOnlySet<string> Names { get; } = Paths.Select(Path.GetFileNameWithoutExtension).OfType<string>().ToHashSet(StringComparer.OrdinalIgnoreCase);
}
