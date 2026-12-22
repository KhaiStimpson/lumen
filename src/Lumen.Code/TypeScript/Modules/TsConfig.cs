namespace Lumen.Code.TypeScript.Modules;

/// <summary>What a tsconfig.json says about finding modules, with what it extends taken in. Paths are the repository's.</summary>
/// <param name="BaseUrl">The folder bare specifiers are looked up in, or null.</param>
/// <param name="References">The configs of the projects it is made of, in order.</param>
internal sealed record TsConfig(string? BaseUrl, IReadOnlyList<PathAlias> Paths, IReadOnlyList<string> References)
{
    public static TsConfig Empty { get; } = new(null, [], []);
}
