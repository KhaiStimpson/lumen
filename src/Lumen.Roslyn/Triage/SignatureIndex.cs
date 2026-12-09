using Lumen.Analysis;
using Lumen.Domain;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Lumen.Roslyn.Triage;

/// <summary>Signature changes across the pull request: leaky member renames and single-parameter changes.</summary>
internal sealed class SignatureIndex
{
    private readonly Dictionary<string, HashSet<string>> _headIdentifiers = new(StringComparer.Ordinal);
    private readonly Dictionary<string, HashSet<string>> _baseIdentifiers = new(StringComparer.Ordinal);

    private SignatureIndex(HunkContext context)
    {
        Dictionary<string, int> declaredNames = new(StringComparer.Ordinal);
        Dictionary<string, CodeFingerprint> bases = new(StringComparer.Ordinal);
        Dictionary<string, CodeFingerprint> heads = new(StringComparer.Ordinal);
        foreach (string path in context.Sources.Paths.Where(CSharpHunkProof.IsCSharp))
        {
            if (context.Sources.Base(path) is { } b && context.Workspace.GetOrAdd("fingerprint:base:" + path, () => CodeFingerprint.Of(b)) is { } before)
            {
                bases[path] = before;
                _baseIdentifiers[path] = before.Tokens.Where(t => t.IsKind(SyntaxKind.IdentifierToken)).Select(t => t.ValueText).ToHashSet(StringComparer.Ordinal);
                foreach (BaseMethodDeclarationSyntax m in before.Root.DescendantNodes().OfType<BaseMethodDeclarationSyntax>())
                {
                    if (NameOf(m) is { } n)
                    {
                        declaredNames[n] = declaredNames.GetValueOrDefault(n) + 1;
                    }
                }
            }

            if (context.Sources.Head(path) is { } h && context.Workspace.GetOrAdd("fingerprint:head:" + path, () => CodeFingerprint.Of(h)) is { } after)
            {
                heads[path] = after;
                _headIdentifiers[path] = after.Tokens.Where(t => t.IsKind(SyntaxKind.IdentifierToken)).Select(t => t.ValueText).ToHashSet(StringComparer.Ordinal);
            }
        }

        // Parameter changes: a method or constructor declared once, in a file present on both sides.
        foreach ((string path, CodeFingerprint before) in bases)
        {
            if (!heads.TryGetValue(path, out CodeFingerprint? after))
            {
                continue;
            }

            foreach (string name in before.Root.DescendantNodes().OfType<BaseMethodDeclarationSyntax>().Select(NameOf).OfType<string>().Distinct())
            {
                List<BaseMethodDeclarationSyntax> b = RippleClassifier.DeclarationsOf(before.Root, name).ToList();
                List<BaseMethodDeclarationSyntax> a = RippleClassifier.DeclarationsOf(after.Root, name).ToList();
                if (declaredNames.GetValueOrDefault(name) == 1 && b.Count == 1 && a.Count == 1 && Compare(name, b[0], a[0]) is { } change)
                {
                    ParameterChanges[name] = change;
                }
            }
        }

        // Leaky member renames, harvested from hunks whose token streams differ only by identifiers.
        foreach (ChangedFile file in context.Snapshot.Files.Where(f => CSharpHunkProof.IsCSharp(f.Path) && bases.ContainsKey(f.Path)))
        {
            foreach (DiffHunk hunk in file.Hunks)
            {
                CSharpHunkProof? proof = CSharpHunkProof.For(context with { File = file, Hunk = hunk, BaseText = context.Sources.Base(file.Path), HeadText = context.Sources.Head(file.Path) });
                if (proof is null || proof.Before.Tokens.Count != proof.After.Tokens.Count)
                {
                    continue;
                }

                for (int i = 0; i < proof.Before.Tokens.Count; i++)
                {
                    (SyntaxToken x, SyntaxToken y) = (proof.Before.Tokens[i], proof.After.Tokens[i]);
                    if (x.IsKind(SyntaxKind.IdentifierToken) && y.IsKind(SyntaxKind.IdentifierToken) && x.ValueText != y.ValueText &&
                        IsMemberDeclarationIdentifier(x))
                    {
                        MemberRenames[x.ValueText] = y.ValueText;
                    }
                }
            }
        }
    }

    public Dictionary<string, ParameterChange> ParameterChanges { get; } = new(StringComparer.Ordinal);

    public Dictionary<string, string> MemberRenames { get; } = new(StringComparer.Ordinal);

    public static SignatureIndex For(HunkContext context) => context.Workspace.GetOrAdd("signature-index", () => new SignatureIndex(context));

    public bool StillUsed(string name) => _headIdentifiers.Values.Any(ids => ids.Contains(name));

    public bool UsedInBase(string path, string name) => _baseIdentifiers.TryGetValue(path, out HashSet<string>? ids) && ids.Contains(name);

    public static bool IsDeclarationIdentifier(SyntaxToken token) => token.Parent switch
    {
        VariableDeclaratorSyntax v => v.Identifier == token,
        ParameterSyntax p => p.Identifier == token,
        MethodDeclarationSyntax m => m.Identifier == token,
        PropertyDeclarationSyntax p => p.Identifier == token,
        EventDeclarationSyntax e => e.Identifier == token,
        EnumMemberDeclarationSyntax e => e.Identifier == token,
        BaseTypeDeclarationSyntax t => t.Identifier == token,
        ConstructorDeclarationSyntax c => c.Identifier == token,
        LocalFunctionStatementSyntax l => l.Identifier == token,
        SingleVariableDesignationSyntax or CatchDeclarationSyntax or TypeParameterSyntax => true,
        ForEachStatementSyntax f => f.Identifier == token,
        _ => false,
    };

    private static bool IsMemberDeclarationIdentifier(SyntaxToken token) => token.Parent switch
    {
        MethodDeclarationSyntax m => m.Identifier == token,
        PropertyDeclarationSyntax p => p.Identifier == token,
        EventDeclarationSyntax e => e.Identifier == token,
        EnumMemberDeclarationSyntax e => e.Identifier == token,
        VariableDeclaratorSyntax v => v.Identifier == token && v.Parent?.Parent is BaseFieldDeclarationSyntax,
        _ => false,
    };

    private static string? NameOf(BaseMethodDeclarationSyntax m) => m switch
    {
        MethodDeclarationSyntax md => md.Identifier.ValueText,
        ConstructorDeclarationSyntax cd => cd.Identifier.ValueText,
        _ => null,
    };

    private static ParameterChange? Compare(string name, BaseMethodDeclarationSyntax before, BaseMethodDeclarationSyntax after)
    {
        SeparatedSyntaxList<ParameterSyntax> b = before.ParameterList.Parameters;
        SeparatedSyntaxList<ParameterSyntax> a = after.ParameterList.Parameters;
        if (b.Concat(a).Any(p => p.Modifiers.Any(SyntaxKind.ThisKeyword) || p.Modifiers.Any(SyntaxKind.ParamsKeyword)))
        {
            return null;
        }

        List<string> bt = b.Select(p => CodeFingerprint.Normalise(p.ToString())).ToList();
        List<string> at = a.Select(p => CodeFingerprint.Normalise(p.ToString())).ToList();
        bool ctor = before is ConstructorDeclarationSyntax;
        if (at.Count == bt.Count + 1)
        {
            for (int i = 0; i < at.Count; i++)
            {
                if (at.Where((_, j) => j != i).SequenceEqual(bt))
                {
                    return new(name, ctor, ParameterChangeKind.Added, i, a[i].Identifier.ValueText, null);
                }
            }
        }
        else if (bt.Count == at.Count + 1)
        {
            for (int i = 0; i < bt.Count; i++)
            {
                if (bt.Where((_, j) => j != i).SequenceEqual(at))
                {
                    return new(name, ctor, ParameterChangeKind.Removed, i, b[i].Identifier.ValueText, null);
                }
            }
        }
        else if (bt.Count == at.Count)
        {
            List<int> diffs = Enumerable.Range(0, bt.Count).Where(i => bt[i] != at[i]).ToList();
            if (diffs.Count == 1 && b[diffs[0]].Type?.ToString() == a[diffs[0]].Type?.ToString() &&
                b[diffs[0]].Identifier.ValueText != a[diffs[0]].Identifier.ValueText)
            {
                int i = diffs[0];
                return new(name, ctor, ParameterChangeKind.Renamed, i, b[i].Identifier.ValueText, a[i].Identifier.ValueText);
            }
        }

        return null;
    }
}
