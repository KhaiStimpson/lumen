using Lumen.Domain;
using Lumen.Triage;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;

namespace Lumen.Code.Triage;

/// <summary>
/// A signature change and the call-site edits that only apply it. The declaration hunk stays reviewable (a behaviour
/// change, with the change in words); call sites that do nothing but follow it are grouped so they can be cleared
/// together. Without a semantic model a call site cannot be proven to target this member, so call sites are Skim,
/// never Skip. Handles: a renamed member whose rename leaks (public member, enum member), and one parameter added,
/// removed or renamed on a method or constructor whose name is declared once in the pull request.
/// </summary>
public sealed class RippleClassifier : IHunkClassifier
{
    public HunkVerdict? Classify(HunkContext context)
    {
        if (CSharpHunkProof.For(context) is not { SameTokens: false, SameStructure: true } proof)
        {
            return null;
        }

        SignatureIndex index = SignatureIndex.For(context);
        return DeclarationChange(proof, index) ?? RenamedCallSites(context, proof, index) ?? ParameterCallSites(proof, index);
    }

    /// <summary>The hunk that changes a signature: still a behaviour change, but it says what changed and how far it reaches.</summary>
    private static HunkVerdict? DeclarationChange(CSharpHunkProof proof, SignatureIndex index)
    {
        List<string> reasons = new();
        foreach (ParameterChange change in index.ParameterChanges.Values)
        {
            if (DeclarationsOf(proof.Before.Root, change.Name).Select(ParameterText).FirstOrDefault() is { } before &&
                DeclarationsOf(proof.After.Root, change.Name).Select(ParameterText).FirstOrDefault() is { } after &&
                before != after)
            {
                reasons.Add($"changes the signature of `{change.Name}`: {change.Description}");
            }
        }

        foreach ((string from, string to) in DifferingIdentifiers(proof).Where(d => d.IsDeclaration).Select(d => (d.From, d.To)))
        {
            if (index.MemberRenames.TryGetValue(from, out string? renamedTo) && renamedTo == to)
            {
                reasons.Add($"renames `{from}`→`{to}`, which callers and serialised names can see");
            }
        }

        return reasons.Count == 0 ? null : new(ChangeClass.BehaviourChange, FoldKind.Open, reasons.Distinct().ToList());
    }

    private static HunkVerdict? RenamedCallSites(HunkContext context, CSharpHunkProof proof, SignatureIndex index)
    {
        if (IdentifierMap.Between(proof.Before.Tokens, proof.After.Tokens) is not { Count: > 0 } map ||
            !proof.SameComments ||
            DifferingIdentifiers(proof).Any(d => d.IsDeclaration))
        {
            return null;
        }

        foreach ((string from, string to) in map)
        {
            if (!index.MemberRenames.TryGetValue(from, out string? renamedTo) || renamedTo != to ||
                index.StillUsed(from) || CSharpHunkProof.Identifiers(context, isBase: true)?.Contains(to) == true)
            {
                return null;
            }
        }

        string names = string.Join(", ", map.OrderBy(p => p.Key, StringComparer.Ordinal).Select(p => $"`{p.Key}`→`{p.Value}`"));
        string key = "ripple:rename:" + string.Join("|", map.OrderBy(p => p.Key, StringComparer.Ordinal).Select(p => $"{p.Key}>{p.Value}"));
        return new(ChangeClass.Ripple, FoldKind.Open, [$"only follows the rename {names}"], new GroupClaim(key, $"Call sites follow the rename {names}"));
    }

    private static HunkVerdict? ParameterCallSites(CSharpHunkProof proof, SignatureIndex index)
    {
        if (!proof.SameComments)
        {
            return null;
        }

        foreach (ParameterChange change in index.ParameterChanges.Values)
        {
            List<SyntaxNode> before = CallsOf(proof.Before.Root, change);
            List<SyntaxNode> after = CallsOf(proof.After.Root, change);
            // Everything outside the calls' argument lists must be untouched (the declaration hunk was claimed above).
            if (before.Count == 0 || before.Count != after.Count ||
                !CodeFingerprint.SameTokens(Outside(proof.Before, before), Outside(proof.After, after)))
            {
                continue;
            }

            List<(List<string> Before, List<string> After)> pairs = before.Zip(after).Select(p => (Before: Arguments(p.First), After: Arguments(p.Second))).ToList();
            if (pairs.All(p => p.Before.SequenceEqual(p.After)) || !pairs.All(p => p.Before.SequenceEqual(p.After) || change.Applies(p.Before, p.After)))
            {
                continue;
            }

            return new(
                ChangeClass.Ripple,
                FoldKind.Open,
                [$"only follows the new signature of `{change.Name}` ({change.Description})"],
                new GroupClaim("ripple:signature:" + change.Name, $"Call sites follow the new signature of `{change.Name}`"));
        }

        return null;
    }

    private static List<(string From, string To, bool IsDeclaration)> DifferingIdentifiers(CSharpHunkProof proof)
    {
        List<(string, string, bool)> result = new();
        if (proof.Before.Tokens.Count != proof.After.Tokens.Count)
        {
            return result;
        }

        for (int i = 0; i < proof.Before.Tokens.Count; i++)
        {
            (SyntaxToken a, SyntaxToken b) = (proof.Before.Tokens[i], proof.After.Tokens[i]);
            if (!CodeFingerprint.SameToken(a, b) && a.IsKind(SyntaxKind.IdentifierToken) && b.IsKind(SyntaxKind.IdentifierToken))
            {
                result.Add((a.ValueText, b.ValueText, SignatureIndex.IsDeclarationIdentifier(a)));
            }
        }

        return result;
    }

    internal static IEnumerable<BaseMethodDeclarationSyntax> DeclarationsOf(SyntaxNode root, string name) =>
        root.DescendantNodes().OfType<BaseMethodDeclarationSyntax>().Where(m => m switch
        {
            MethodDeclarationSyntax md => md.Identifier.ValueText == name,
            ConstructorDeclarationSyntax cd => cd.Identifier.ValueText == name,
            _ => false,
        });

    internal static string ParameterText(BaseMethodDeclarationSyntax m) => CodeFingerprint.Normalise(m.ParameterList.ToString());

    /// <summary>Invocations of the method (by name) or object creations of the type, in document order.</summary>
    private static List<SyntaxNode> CallsOf(SyntaxNode root, ParameterChange change) =>
        root.DescendantNodes().Where(n => n switch
        {
            InvocationExpressionSyntax i => !change.IsConstructor && NameOf(i.Expression) == change.Name,
            ObjectCreationExpressionSyntax o => change.IsConstructor && NameOf(o.Type) == change.Name,
            ConstructorInitializerSyntax => false,
            _ => false,
        }).ToList();

    private static string? NameOf(SyntaxNode expression) => expression switch
    {
        IdentifierNameSyntax id => id.Identifier.ValueText,
        GenericNameSyntax g => g.Identifier.ValueText,
        MemberAccessExpressionSyntax ma => NameOf(ma.Name),
        QualifiedNameSyntax q => NameOf(q.Right),
        MemberBindingExpressionSyntax mb => NameOf(mb.Name),
        _ => null,
    };

    private static ArgumentListSyntax? ArgumentListOf(SyntaxNode call) => call switch
    {
        InvocationExpressionSyntax i => i.ArgumentList,
        ObjectCreationExpressionSyntax o => o.ArgumentList,
        _ => null,
    };

    private static List<string> Arguments(SyntaxNode call) =>
        ArgumentListOf(call)?.Arguments.Select(a => string.Join(" ", a.DescendantTokens().Select(t => t.Text))).ToList() ?? [];

    /// <summary>Every token not inside the argument list of one of <paramref name="calls"/>.</summary>
    private static List<SyntaxToken> Outside(CodeFingerprint fingerprint, List<SyntaxNode> calls)
    {
        List<TextSpan> spans = calls.Select(ArgumentListOf).OfType<ArgumentListSyntax>().Select(a => a.Span).ToList();
        return fingerprint.Tokens.Where(t => !spans.Any(s => s.Contains(t.Span))).ToList();
    }
}
