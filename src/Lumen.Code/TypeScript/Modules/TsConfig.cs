namespace Lumen.Code.TypeScript.Modules;

/// <summary>What a tsconfig.json says about finding modules, with what it extends taken in. Paths are the repository's.</summary>
/// <param name="BaseUrl">The folder bare specifiers are looked up in, or null.</param>
/// <param name="Roots">The files it covers and the folders it covers files of.</param>
/// <param name="References">The configs of the projects it is made of, in order.</param>
internal sealed record TsConfig(string? BaseUrl, IReadOnlyList<PathAlias> Paths, IReadOnlyList<string> Roots, IReadOnlyList<string> References)
{
    /// <summary>Whether the file is one of the project's, as far as its folders tell.</summary>
    public bool Covers(string path) => Roots.Any(r => r.Length == 0 || path == r || (path.Length > r.Length && path[r.Length] == '/' && path.StartsWith(r, StringComparison.Ordinal)));
}
