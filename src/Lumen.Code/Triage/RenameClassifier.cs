using System.Text.RegularExpressions;
using Lumen.Analysis;
using Lumen.Domain;
using Microsoft.CodeAnalysis;

namespace Lumen.Roslyn.Triage;

/// <summary>
/// Proves a hunk is a pure rename: base and base-plus-hunk are the same token stream under one consistent,
/// one-to-one identifier map; the old name is gone from head (no partial rename); the new name was not in base
/// (no capture); and every declaration of the old name, found in the pull request, is of a kind whose name does
/// not leak (locals, lambda and private-method parameters, private members, types). Renaming a public member,
/// a record property or an enum member changes serialised names, binding and callers, so it is left reviewable.
/// </summary>
public sealed class RenameClassifier : IHunkClassifier
{
    public HunkVerdict? Classify(HunkContext context)
    {
        if (CSharpHunkProof.For(context) is not { SameTokens: false, SameStructure: true } proof ||
            IdentifierMap.Between(proof.Before.Tokens, proof.After.Tokens) is not { Count: > 0 } map ||
            !CommentsFollowMap(proof, map))
        {
            return null;
        }

        RenameIndex index = RenameIndex.For(context);
        foreach ((string from, string to) in map)
        {
            if (!index.IsSafeRename(context.File.Path, from, to))
            {
                return null;
            }
        }

        string title = string.Join(", ", map.OrderBy(p => p.Key, StringComparer.Ordinal).Select(p => $"`{p.Key}`→`{p.Value}`"));
        string key = "rename:" + string.Join("|", map.OrderBy(p => p.Key, StringComparer.Ordinal).Select(p => $"{p.Key}>{p.Value}"));
        return new(ChangeClass.Rename, FoldKind.Mechanical, ["pure rename " + title], new GroupClaim(key, "Renamed " + title));
    }

    /// <summary>Comments may change only by the same renames (a <c>cref</c> or a mention of the old name).</summary>
    private static bool CommentsFollowMap(CSharpHunkProof proof, IReadOnlyDictionary<string, string> map)
    {
        if (proof.SameComments)
        {
            return true;
        }

        IEnumerable<string> renamed = proof.Before.Comments.Select(c => map.Aggregate(c, (text, p) => Regex.Replace(text, $@"\b{Regex.Escape(p.Key)}\b", p.Value)));
        return renamed.SequenceEqual(proof.After.Comments, StringComparer.Ordinal);
    }
}
