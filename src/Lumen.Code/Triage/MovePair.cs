using Lumen.Domain;

namespace Lumen.Roslyn.Triage;

internal sealed record MovePair(string Key, string Name, string Title, FoldKind Fold, IReadOnlyList<string> Reasons);
