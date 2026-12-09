namespace Lumen.Roslyn.Slicing;

/// <summary>
/// A bundling or compile config that ties sources to outputs: <c>bundleconfig.json</c> (BundlerMinifier) and
/// <c>compilerconfig.json</c> (WebCompiler). Paths are relative to the config's folder, as the tools read them.
/// </summary>
public sealed record BuildConfigFile(string Path)
{
    public IReadOnlyList<BuildOutput> Outputs { get; init; } = [];
}
