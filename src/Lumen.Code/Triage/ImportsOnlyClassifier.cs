using Lumen.Domain;
using Lumen.Triage;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Lumen.Code.Triage;

/// <summary>
/// Proves a hunk only adds, removes or reorders plain <c>using Namespace;</c> directives. Aliases, <c>using static</c>
/// and <c>global using</c> are not plain: they change what a name binds to, so a change to one is never imports-only.
/// Adding or removing a plain import can also change name or extension-method resolution; only reordering is Skip.
/// </summary>
public sealed class ImportsOnlyClassifier : IHunkClassifier
{
    public HunkVerdict? Classify(HunkContext context)
    {
        if (CSharpHunkProof.For(context) is not { SameTokens: false, SameStructure: true, SameComments: true } proof)
        {
            return null;
        }

        Parts before = Split(proof.Before);
        Parts after = Split(proof.After);
        if (!CodeFingerprint.SameTokens(before.Code, after.Code) || !before.DirectivesAt.SequenceEqual(after.DirectivesAt))
        {
            return null;
        }

        List<string> added = after.Names.Except(before.Names, StringComparer.Ordinal).ToList();
        List<string> removed = before.Names.Except(after.Names, StringComparer.Ordinal).ToList();
        if (added.Count == 0 && removed.Count == 0 && !before.Imports.ToHashSet().SetEquals(after.Imports))
        {
            return new(ChangeClass.ImportsOnly, FoldKind.Open, ["usings moved to another scope", "name binding may change"]);
        }

        string reason = (added.Count, removed.Count) switch
        {
            (0, 0) => "usings reordered",
            (_, 0) => "usings added: " + string.Join(", ", added),
            (0, _) => "usings removed: " + string.Join(", ", removed),
            _ => $"usings changed: +{string.Join(", ", added)} −{string.Join(", ", removed)}",
        };
        return added.Count == 0 && removed.Count == 0
            ? new(ChangeClass.ImportsOnly, FoldKind.Mechanical, [reason])
            : new(ChangeClass.ImportsOnly, FoldKind.Open, [reason, "name binding may change"]);
    }

    private static Parts Split(CodeFingerprint fingerprint)
    {
        List<BaseNamespaceDeclarationSyntax> namespaces = fingerprint.Root.DescendantNodes().OfType<BaseNamespaceDeclarationSyntax>().ToList();
        List<SyntaxToken> code = [];
        List<Import> imports = [];
        List<int> directivesAt = [];
        int directive = 0;
        for (int i = 0; i <= fingerprint.Tokens.Count; i++)
        {
            for (; directive < fingerprint.StructureAt.Count && fingerprint.StructureAt[directive] <= i; directive++)
            {
                directivesAt.Add(code.Count);
            }

            if (i == fingerprint.Tokens.Count)
            {
                break;
            }

            SyntaxToken token = fingerprint.Tokens[i];
            if (token.Parent?.FirstAncestorOrSelf<UsingDirectiveSyntax>() is not { } import || !IsPlain(import))
            {
                code.Add(token);
            }
            else if (token == import.SemicolonToken)
            {
                int scope = import.Parent is BaseNamespaceDeclarationSyntax ns ? namespaces.IndexOf(ns) : -1;
                imports.Add(new Import(import.NamespaceOrType.ToString(), scope, directive));
            }
        }

        return new Parts(code, imports, directivesAt);
    }

    private static bool IsPlain(UsingDirectiveSyntax d) =>
        d.Alias is null && d.StaticKeyword.IsKind(SyntaxKind.None) && d.GlobalKeyword.IsKind(SyntaxKind.None) &&
        d.UnsafeKeyword.IsKind(SyntaxKind.None);

    /// <summary>A using, the namespace it is in (-1 for the file) and how many directives come before it.</summary>
    private sealed record Import(string Name, int Scope, int DirectivesBefore);

    private sealed record Parts(List<SyntaxToken> Code, List<Import> Imports, List<int> DirectivesAt)
    {
        public IEnumerable<string> Names => Imports.Select(i => i.Name);
    }
}
