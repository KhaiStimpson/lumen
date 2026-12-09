using Microsoft.CodeAnalysis;

namespace Lumen.Roslyn.Symbols;

/// <summary>One project as it went into the workspace: what was read, what was found, and anything that fell back.</summary>
public sealed record WorkspaceProject
{
    public required ProjectId Id { get; init; }

    public required ProjectFile File { get; init; }

    public int Documents { get; init; }

    public int ProjectReferences { get; init; }

    public IReadOnlyList<string> PackagesFound { get; init; } = [];

    public IReadOnlyList<string> PackagesMissing { get; init; } = [];

    /// <summary>Packages present only in another version than asked for (that version was used).</summary>
    public IReadOnlyList<string> PackagesOtherVersion { get; init; } = [];

    public int AssembliesFound { get; init; }

    public IReadOnlyList<string> AssembliesMissing { get; init; } = [];

    public IReadOnlyList<string> Notes { get; init; } = [];

    /// <summary>The project for .cs files no project file claims.</summary>
    public bool IsFallback { get; init; }
}
