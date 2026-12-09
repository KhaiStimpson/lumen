namespace Lumen.Roslyn.Symbols;

/// <summary>Progress while a workspace is built, for the app's status line.</summary>
public sealed record CodeWorkspaceProgress(string Step, int Files, int Projects, int PackagesFound, int PackagesMissing);
