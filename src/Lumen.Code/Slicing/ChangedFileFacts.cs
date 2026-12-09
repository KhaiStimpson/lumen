using Lumen.Domain;

namespace Lumen.Roslyn.Slicing;

/// <summary>What the slicer needs to know about one changed file.</summary>
public sealed record ChangedFileFacts(string Path, FileChangeKind Kind, IReadOnlySet<int> ChangedHeadLines, int ChangedLines, bool AllMechanical, int OpenLines);
