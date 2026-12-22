using Lumen.Code.Triage.Scripts;
using Lumen.Code.TypeScript;
using Lumen.Domain;
using Lumen.Triage;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;

namespace Lumen.Code.Triage;

/// <summary>Members deleted wholesale and added wholesale across the pull request, paired into moves, with every line labelled.</summary>
internal sealed class MoveIndex
{
    private const double EditedMoveSimilarity = 0.5;

    /// <summary>Two members of 5,000 lines: comparing longer ones takes more memory than the answer is worth.</summary>
    private const long MaxComparedLinePairs = 25_000_000;

    private readonly Dictionary<(string Path, int Line), MoveLabel> _baseLabels = [];
    private readonly Dictionary<(string Path, int Line), MoveLabel> _headLabels = [];

    private MoveIndex(HunkContext context)
    {
        List<Movable> removed = new();
        List<Movable> added = new();
        foreach (ChangedFile file in context.Snapshot.Files.Where(f => CSharpHunkProof.IsCSharp(f.Path) || TypeScriptSource.IsTypeScript(f.Path)))
        {
            HashSet<int> removedLines = file.Hunks.SelectMany(h => h.Lines).Where(l => l.Kind == DiffLineKind.Removed).Select(l => l.OldNumber!.Value).ToHashSet();
            HashSet<int> addedLines = file.AddedLines().ToHashSet();
            if (TypeScriptSource.IsTypeScript(file.Path))
            {
                removed.AddRange(removedLines.Count > 0 ? ScriptMovables.Wholly(context, file.Path, isBase: true, removedLines) : []);
                added.AddRange(addedLines.Count > 0 ? ScriptMovables.Wholly(context, file.Path, isBase: false, addedLines) : []);
                continue;
            }

            if (context.Sources.Base(file.Path) is { } baseText && removedLines.Count > 0 &&
                context.Workspace.GetOrAdd("fingerprint:base:" + file.Path, () => CodeFingerprint.Of(baseText)) is { } before)
            {
                removed.AddRange(Wholly(before, file.Path, baseText, removedLines));
            }

            if (context.Sources.Head(file.Path) is { } headText && addedLines.Count > 0 &&
                context.Workspace.GetOrAdd("fingerprint:head:" + file.Path, () => CodeFingerprint.Of(headText)) is { } after)
            {
                added.AddRange(Wholly(after, file.Path, headText, addedLines));
            }
        }

        // Exact moves: the same tokens deleted in one place and added in another.
        Dictionary<string, Queue<Movable>> addedByKey = added.GroupBy(m => m.Key).ToDictionary(g => g.Key, g => new Queue<Movable>(g));
        List<Movable> unpairedRemoved = new();
        foreach (Movable r in removed)
        {
            if (addedByKey.TryGetValue(r.Key, out Queue<Movable>? queue) && queue.Count > 0)
            {
                Movable d = queue.Dequeue();
                Label(r, d, edited: false);
            }
            else
            {
                unpairedRemoved.Add(r);
            }
        }

        // Edited moves: one deleted and one added member of the same kind and name, mostly the same lines.
        List<Movable> unpairedAdded = addedByKey.Values.SelectMany(q => q).ToList();
        foreach (Movable r in unpairedRemoved)
        {
            List<Movable> sameName = unpairedAdded.Where(d => d.Kind == r.Kind && d.Name == r.Name).ToList();
            if (sameName.Count != 1 || (long)r.Lines.Count * sameName[0].Lines.Count > MaxComparedLinePairs || unpairedRemoved.Count(o => o.Kind == r.Kind && o.Name == r.Name) != 1)
            {
                continue;
            }

            Movable d = sameName[0];
            List<(int A, int B)> matches = Lcs(r.Lines.Select(l => l.Text).ToList(), d.Lines.Select(l => l.Text).ToList());
            if (matches.Count >= EditedMoveSimilarity * Math.Max(r.Lines.Count, d.Lines.Count))
            {
                Label(r, d, edited: true, matches);
                unpairedAdded.Remove(d);
            }
        }
    }

    public static MoveIndex For(HunkContext context) => context.Workspace.GetOrAdd("move-index", () => new MoveIndex(context));

    public MoveLabel? BaseLabel(string path, int? line) => line is { } n && _baseLabels.TryGetValue((path, n), out MoveLabel? l) ? l : null;

    public MoveLabel? HeadLabel(string path, int? line) => line is { } n && _headLabels.TryGetValue((path, n), out MoveLabel? l) ? l : null;

    private void Label(Movable r, Movable d, bool edited, List<(int A, int B)>? matches = null)
    {
        bool sameFile = r.Path == d.Path;
        string title = sameFile
            ? $"Moved `{r.Name}` within {Path.GetFileName(r.Path)}"
            : $"Moved `{r.Name}` from {Path.GetFileName(r.Path)} to {Path.GetFileName(d.Path)}";

        (FoldKind tier, string? caveat) = (r, d) switch
        {
            _ when !sameFile && TypeScriptSource.IsTypeScript(r.Path) => (FoldKind.Open, "other files may still import it from its old file, and names in it may mean something else in the new one"),
            _ when r.Container != d.Container => (FoldKind.Open, $"moved into `{d.Container}`: names in its body may bind differently"),
            _ when !sameFile && !r.Surroundings.Value.SequenceEqual(d.Surroundings.Value) => (FoldKind.Open, "the destination file imports different modules or namespaces: names may bind differently"),
            _ when (r.OrderCaveat ?? d.OrderCaveat) is { } order => (FoldKind.Open, order),
            _ => (FoldKind.Mechanical, null),
        };
        string reason = sameFile ? $"moved `{r.Name}` within the file" : $"moved `{r.Name}` from {r.Path} to {d.Path}";
        MovePair pair = new(
            $"move:{r.Path}:{r.Lines[0].Number}>{d.Path}:{d.Lines[0].Number}",
            r.Name,
            title,
            tier,
            caveat is null ? [reason] : [reason, caveat]);

        HashSet<int>? matchedA = matches?.Select(m => m.A).ToHashSet();
        HashSet<int>? matchedB = matches?.Select(m => m.B).ToHashSet();
        for (int i = 0; i < r.Lines.Count; i++)
        {
            _baseLabels[(r.Path, r.Lines[i].Number)] = new MoveLabel(pair, edited && !matchedA!.Contains(i));
        }

        for (int i = 0; i < d.Lines.Count; i++)
        {
            _headLabels[(d.Path, d.Lines[i].Number)] = new MoveLabel(pair, edited && !matchedB!.Contains(i));
        }
    }

    /// <summary>Outermost members whose every non-blank line is among <paramref name="changedLines"/>.</summary>
    private static IEnumerable<Movable> Wholly(CodeFingerprint fingerprint, string path, string text, HashSet<int> changedLines)
    {
        SyntaxNode root = fingerprint.Root;
        IReadOnlySet<int> stringLines = fingerprint.LinesEndingInsideAToken;

        // A member moved into or out of an #if region compiles under different conditions: no moves in such files.
        if (root.DescendantTrivia().Any(t => t.IsKind(SyntaxKind.IfDirectiveTrivia)))
        {
            yield break;
        }

        string[] lines = text.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
        SourceText source = root.SyntaxTree.GetText();
        HashSet<SyntaxNode> covered = new();
        foreach (MemberDeclarationSyntax node in root.DescendantNodes().OfType<MemberDeclarationSyntax>())
        {
            if (node is BaseNamespaceDeclarationSyntax or GlobalStatementSyntax or EnumMemberDeclarationSyntax ||
                node.Ancestors().Any(covered.Contains))
            {
                continue;
            }

            SyntaxTree tree = node.SyntaxTree;
            bool hasDirective = node.GetLeadingTrivia().Any(t => t.IsDirective || t.IsKind(SyntaxKind.DisabledTextTrivia));
            int from = hasDirective ? node.Span.Start : node.FullSpan.Start;
            if (!OwnsItsLines(node, from, source))
            {
                continue;
            }

            // A line that starts or ends inside a string keeps its spacing: it is part of the value.
            string TextOf(int n)
            {
                string line = stringLines.Contains(n - 1) ? lines[n - 1] : lines[n - 1].TrimStart();
                return stringLines.Contains(n) ? line : line.TrimEnd();
            }

            int start = tree.GetLineSpan(hasDirective ? node.Span : node.FullSpan).StartLinePosition.Line + 1;
            int end = tree.GetLineSpan(node.Span).EndLinePosition.Line + 1;
            List<MovableLine> memberLines = Enumerable.Range(start, end - start + 1)
                .Where(n => n - 1 < lines.Length && (stringLines.Contains(n - 1) || !string.IsNullOrWhiteSpace(lines[n - 1])))
                .Select(n => new MovableLine(n, TextOf(n)))
                .ToList();
            if (memberLines.Count == 0 || !memberLines.All(l => changedLines.Contains(l.Number)))
            {
                continue;
            }

            covered.Add(node);
            yield return new Movable(
                path,
                node.Kind().ToString(),
                NameOf(node),
                string.Join("\u0001", node.DescendantTokens().Select(t => $"{t.RawKind}:{t.Text}")),
                ContainerOf(node),
                new Lazy<IReadOnlyList<string>>(() => UsingsOf(root)),
                IsOrderSensitive(node) ? "member order decides initialisation order and struct layout" : null,
                memberLines);
        }
    }

    private static bool IsOrderSensitive(MemberDeclarationSyntax node) => node switch
    {
        FieldDeclarationSyntax f => IsStruct(f.Parent) || f.Declaration.Variables.Any(v => v.Initializer is not null),
        EventFieldDeclarationSyntax e => IsStruct(e.Parent) || e.Declaration.Variables.Any(v => v.Initializer is not null),
        PropertyDeclarationSyntax p => p.Initializer is not null ||
                                       (p.AccessorList is { } accessors && accessors.Accessors.All(a => a.Body is null && a.ExpressionBody is null) &&
                                        IsStruct(p.Parent)),
        _ => false,
    };

    private static bool IsStruct(SyntaxNode? node) => node is StructDeclarationSyntax ||
        node is RecordDeclarationSyntax record && record.ClassOrStructKeyword.IsKind(SyntaxKind.StructKeyword);

    /// <summary>
    /// True when the member's lines hold nothing but the member: no other code before it on its first line, no code
    /// after it on its last line, and no trailing comment running on past its last line (which would swallow code).
    /// Only then do "its lines were deleted here and added there" and "it moved" mean the same thing.
    /// </summary>
    private static bool OwnsItsLines(SyntaxNode node, int from, Microsoft.CodeAnalysis.Text.SourceText source)
    {
        TextLine firstLine = source.Lines.GetLineFromPosition(from);
        if (!string.IsNullOrWhiteSpace(source.ToString(Microsoft.CodeAnalysis.Text.TextSpan.FromBounds(firstLine.Start, from))))
        {
            return false;
        }

        SyntaxTriviaList trailing = node.GetTrailingTrivia();
        if (trailing.Any(t => !t.IsKind(SyntaxKind.WhitespaceTrivia) && !t.IsKind(SyntaxKind.EndOfLineTrivia) && !t.IsKind(SyntaxKind.SingleLineCommentTrivia)))
        {
            return false;
        }

        return node.FullSpan.End >= source.Length || (trailing.Count > 0 && trailing[^1].IsKind(SyntaxKind.EndOfLineTrivia));
    }

    private static string NameOf(MemberDeclarationSyntax node) => node switch
    {
        BaseTypeDeclarationSyntax t => t.Identifier.ValueText,
        MethodDeclarationSyntax m => m.Identifier.ValueText,
        PropertyDeclarationSyntax p => p.Identifier.ValueText,
        EventDeclarationSyntax e => e.Identifier.ValueText,
        ConstructorDeclarationSyntax c => c.Identifier.ValueText,
        DelegateDeclarationSyntax d => d.Identifier.ValueText,
        BaseFieldDeclarationSyntax f => string.Join(", ", f.Declaration.Variables.Select(v => v.Identifier.ValueText)),
        IndexerDeclarationSyntax => "this[]",
        OperatorDeclarationSyntax o => "operator " + o.OperatorToken.Text,
        ConversionOperatorDeclarationSyntax c => "operator " + c.Type,
        _ => node.Kind().ToString(),
    };

    private static string ContainerOf(SyntaxNode node)
    {
        IEnumerable<string> types = node.Ancestors().OfType<BaseTypeDeclarationSyntax>().Select(t => t.Identifier.ValueText).Reverse();
        IEnumerable<string> ns = node.Ancestors().OfType<BaseNamespaceDeclarationSyntax>().Select(n => n.Name.ToString()).Reverse();
        List<string> parts = ns.Concat(types).ToList();
        if (parts.Count == 0 && node.SyntaxTree.GetRoot() is CompilationUnitSyntax cu &&
            cu.Members.OfType<FileScopedNamespaceDeclarationSyntax>().FirstOrDefault() is { } fs)
        {
            parts.Add(fs.Name.ToString());
        }

        return string.Join(".", parts);
    }

    private static List<string> UsingsOf(SyntaxNode root) =>
        root.DescendantNodes().OfType<UsingDirectiveSyntax>().Select(u => u.ToString()).Order(StringComparer.Ordinal).ToList();

    /// <summary>Matched index pairs of a longest common subsequence.</summary>
    private static List<(int A, int B)> Lcs(List<string> a, List<string> b)
    {
        int[,] table = new int[a.Count + 1, b.Count + 1];
        for (int i = a.Count - 1; i >= 0; i--)
        {
            for (int j = b.Count - 1; j >= 0; j--)
            {
                table[i, j] = a[i] == b[j] ? table[i + 1, j + 1] + 1 : Math.Max(table[i + 1, j], table[i, j + 1]);
            }
        }

        List<(int, int)> result = new();
        int x = 0, y = 0;
        while (x < a.Count && y < b.Count)
        {
            if (a[x] == b[y])
            {
                result.Add((x++, y++));
            }
            else if (table[x + 1, y] >= table[x, y + 1])
            {
                x++;
            }
            else
            {
                y++;
            }
        }

        return result;
    }
}
