namespace Lumen.Roslyn.Symbols;

/// <summary>Where to look for reference assemblies and packages; the defaults are this machine's.</summary>
public sealed record CodeWorkspaceOptions
{
    public ReferenceLocator References { get; init; } = ReferenceLocator.Default;

    /// <summary>Files larger than this (about 2 MB) are generated or bundled: left out of the workspace.</summary>
    public int MaxFileChars { get; init; } = 2_000_000;
}
