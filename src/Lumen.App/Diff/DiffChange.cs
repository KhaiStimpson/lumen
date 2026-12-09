namespace Lumen.App.Diff;

/// <summary>
/// A run of changed rows (document lines <see cref="StartLine"/>..<see cref="EndLine"/>, 1-based). Cards inside the run
/// don't split it. <see cref="Fillers"/> counts split-view rows where the other side has the line.
/// </summary>
public sealed record DiffChange(int StartLine, int EndLine, int Added, int Removed, int Fillers);
