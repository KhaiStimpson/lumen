using Lumen.Domain;
using Lumen.Triage;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Lumen.Code.Triage;

/// <summary>Signature changes across the pull request: leaky member renames and single-parameter changes.</summary>
internal sealed class SignatureIndex
{
    private readonly HashSet<string> _headIdentifiers = new(StringComparer.Ordinal);

    private SignatureIndex(HunkContext context)
    {
        string[] paths = [.. context.Sources.Paths.Where(CSharpHunkProof.IsCSharp)];
        Dictionary<string, ChangedFile> files = context.Snapshot.Files.ToDictionary(f => f.Path, StringComparer.Ordinal);
        FileSignatures[] found = new FileSignatures[paths.Length];
        Parallel.For(0, paths.Length, AnalysisThreads.Options(), i => found[i] = Read(context.Sources, paths[i], files.GetValueOrDefault(paths[i])));

        Dictionary<string, int> declaredNames = found.SelectMany(f => f.Declared).GroupBy(n => n, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.Count(), StringComparer.Ordinal);
        foreach (FileSignatures file in found)
        {
            _headIdentifiers.UnionWith(file.HeadIdentifiers);
            foreach (ParameterChange change in file.Changes.Where(c => declaredNames[c.Name] == 1))
            {
                ParameterChanges[change.Name] = change;
            }
        }

        // In the change's own order: of two renames of one name, the last is the one kept.
        Dictionary<string, FileSignatures> byPath = paths.Zip(found).ToDictionary(p => p.First, p => p.Second, StringComparer.Ordinal);
        foreach ((string from, string to) in context.Snapshot.Files.SelectMany(f => byPath.TryGetValue(f.Path, out FileSignatures? file) ? file.Renames : []))
        {
            MemberRenames[from] = to;
        }
    }

    private static FileSignatures Read(TriageSources sources, string path, ChangedFile? file)
    {
        string? baseText = sources.Base(path);
        CodeFingerprint? before = baseText is null ? null : CodeFingerprint.Of(baseText);
        CodeFingerprint? after = sources.Head(path) is { } headText ? CodeFingerprint.Of(headText) : null;
        List<BaseMethodDeclarationSyntax> declared = before is null ? [] : Declarations(before.Root);

        // Parameter changes: a method or constructor declared once, in a file present on both sides.
        List<ParameterChange> changes = [];
        if (before is not null && after is not null)
        {
            ILookup<string, BaseMethodDeclarationSyntax> now = Declarations(after.Root).ToLookup(m => NameOf(m)!, StringComparer.Ordinal);
            foreach (IGrouping<string, BaseMethodDeclarationSyntax> same in declared.GroupBy(m => NameOf(m)!, StringComparer.Ordinal))
            {
                if (same.Count() == 1 && now[same.Key].Take(2).ToList() is [var head] && Compare(same.Key, same.First(), head) is { } change)
                {
                    changes.Add(change);
                }
            }
        }

        // Leaky member renames, harvested from hunks whose token streams differ only by identifiers.
        // Each hunk is judged by a whole file of its own, so a file of many hunks is as much work as many files.
        List<(string From, string To)> renames = before is null || file is null ? [] : RenamesIn(before, baseText!, file.Hunks);
        return new FileSignatures([.. declared.Select(m => NameOf(m)!)], after?.Identifiers() ?? [], changes, renames);
    }

    private static List<(string From, string To)> RenamesIn(CodeFingerprint before, string baseText, IReadOnlyList<DiffHunk> hunks)
    {
        List<(string From, string To)>[] found = new List<(string From, string To)>[hunks.Count];
        Parallel.For(0, hunks.Count, AnalysisThreads.Options(), i => found[i] = RenamesIn(before, baseText, hunks[i]));
        return [.. found.SelectMany(renames => renames)];
    }

    private static List<(string From, string To)> RenamesIn(CodeFingerprint before, string baseText, DiffHunk hunk) =>
        CSharpHunkProof.Of(before, baseText, hunk) is { } proof && proof.Before.Tokens.Count == proof.After.Tokens.Count
            ? [.. proof.Before.Tokens.Zip(proof.After.Tokens)
                .Where(p => p.First.IsKind(SyntaxKind.IdentifierToken) && p.Second.IsKind(SyntaxKind.IdentifierToken) && p.First.ValueText != p.Second.ValueText && IsMemberDeclarationIdentifier(p.First))
                .Select(p => (p.First.ValueText, p.Second.ValueText))]
            : [];

    private static List<BaseMethodDeclarationSyntax> Declarations(SyntaxNode root) => [.. root.DescendantNodes().OfType<BaseMethodDeclarationSyntax>().Where(m => NameOf(m) is not null)];

    /// <summary>What one file adds to the index: names only, so its trees can go.</summary>
    private sealed record FileSignatures(List<string> Declared, HashSet<string> HeadIdentifiers, List<ParameterChange> Changes, List<(string From, string To)> Renames);

    public Dictionary<string, ParameterChange> ParameterChanges { get; } = new(StringComparer.Ordinal);

    public Dictionary<string, string> MemberRenames { get; } = new(StringComparer.Ordinal);

    public static SignatureIndex For(HunkContext context) => context.Workspace.GetOrAdd("signature-index", () => new SignatureIndex(context));

    public bool StillUsed(string name) => _headIdentifiers.Contains(name);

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
