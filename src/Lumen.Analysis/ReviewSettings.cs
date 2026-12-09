namespace Lumen.Analysis;

/// <summary>
/// The review settings in force for one repository: the global defaults with that repository's overrides applied.
/// Resolved once when an analysis starts, so a run never sees a half-applied change.
/// </summary>
public sealed record ReviewSettings
{
    public static readonly ReviewSettings Default = new();

    /// <summary>Path patterns treated as mechanical (collapsed, never analysed), on top of the built-in rules.</summary>
    public IReadOnlyList<string> MechanicalPaths { get; init; } = [];

    /// <summary>Path patterns whose changes never raise a red flag.</summary>
    public IReadOnlyList<string> SkippedPaths { get; init; } = [];

    public bool IsSkipped(string path) => PathPattern.MatchesAny(SkippedPaths, path);
}
