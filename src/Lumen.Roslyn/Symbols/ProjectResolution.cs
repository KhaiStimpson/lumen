namespace Lumen.Roslyn.Symbols;

/// <summary>How one project's identifiers resolved, and how long binding its files took.</summary>
public sealed record ProjectResolution(
    WorkspaceProject Project,
    int FilesBound,
    ResolutionCounts All,
    ResolutionCounts RepositoryNamed,
    TimeSpan BindTime);
