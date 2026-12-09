using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace Lumen.Roslyn.Triage;

/// <summary>The identifier map that turns one token stream into another, if one exists.</summary>
public static class IdentifierMap
{
    /// <summary>
    /// Null unless the streams align token for token, every difference is identifier-for-identifier, and the map is
    /// consistent and one-to-one. It says nothing about names left unchanged; callers check partial renames and captures.
    /// </summary>
    public static IReadOnlyDictionary<string, string>? Between(IReadOnlyList<SyntaxToken> before, IReadOnlyList<SyntaxToken> after)
    {
        if (before.Count != after.Count)
        {
            return null;
        }

        Dictionary<string, string> map = new(StringComparer.Ordinal);
        Dictionary<string, string> reverse = new(StringComparer.Ordinal);
        for (int i = 0; i < before.Count; i++)
        {
            (SyntaxToken a, SyntaxToken b) = (before[i], after[i]);
            if (CodeFingerprint.SameToken(a, b))
            {
                continue;
            }

            if (!a.IsKind(SyntaxKind.IdentifierToken) || !b.IsKind(SyntaxKind.IdentifierToken) ||
                !Bind(map, a.ValueText, b.ValueText) || !Bind(reverse, b.ValueText, a.ValueText))
            {
                return null;
            }
        }

        // Partial renames and captures are judged on the real head and base (RenameIndex), not here: a rename that
        // spans several hunks is necessarily partial when one hunk is applied on its own.
        return map;
    }

    private static bool Bind(Dictionary<string, string> map, string from, string to) =>
        map.TryGetValue(from, out string? existing) ? existing == to : map.TryAdd(from, to);
}
