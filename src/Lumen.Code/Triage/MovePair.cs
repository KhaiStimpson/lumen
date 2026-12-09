using Lumen.Domain;

namespace Lumen.Code.Triage;

internal sealed record MovePair(string Key, string Name, string Title, FoldKind Fold, IReadOnlyList<string> Reasons);
