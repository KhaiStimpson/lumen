using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Text;

namespace Lumen.Code.Triage;

/// <summary>
/// A C# file reduced to what the compiler sees (tokens), what a reader sees (comments) and what switches code on and
/// off (directives, disabled text, skipped tokens). Two files with equal <see cref="Tokens"/> and <see cref="Structure"/>
/// compile to the same program; whitespace and line breaks are not part of any of the three.
/// </summary>
public sealed partial class CodeFingerprint
{
    private static readonly CSharpParseOptions ParseOptions = new(LanguageVersion.Preview, DocumentationMode.Parse);

    private CodeFingerprint(SyntaxNode root, IReadOnlyList<SyntaxToken> tokens, IReadOnlyList<string> comments, IReadOnlyList<string> structure, IReadOnlyList<int> structureAt)
    {
        Root = root;
        Tokens = tokens;
        Comments = comments;
        Structure = structure;
        StructureAt = structureAt;
    }

    public SyntaxNode Root { get; }

    public IReadOnlyList<SyntaxToken> Tokens { get; }

    /// <summary>Comment and doc-comment text, whitespace collapsed so re-indenting a comment is not a comment change.</summary>
    public IReadOnlyList<string> Comments { get; }

    /// <summary>Preprocessor directives, disabled text and skipped tokens: anything that changes what compiles.</summary>
    public IReadOnlyList<string> Structure { get; }

    /// <summary>How many tokens come before each entry of <see cref="Structure"/>: which code a directive covers.</summary>
    public IReadOnlyList<int> StructureAt { get; }

    /// <summary>Line numbers (from 1) whose line break is inside a token, so inside a string: it is part of the value.</summary>
    public IReadOnlySet<int> LinesEndingInsideAToken => _linesEndingInsideAToken ??= FindLinesEndingInsideAToken();

    private HashSet<int>? _linesEndingInsideAToken;

    private HashSet<int> FindLinesEndingInsideAToken()
    {
        HashSet<int> lines = [];
        foreach (SyntaxToken token in Tokens.Where(t => t.Text.Contains('\n', StringComparison.Ordinal)))
        {
            LinePositionSpan span = token.SyntaxTree!.GetLineSpan(token.Span).Span;
            lines.UnionWith(Enumerable.Range(span.Start.Line + 1, span.End.Line - span.Start.Line));
        }

        return lines;
    }

    /// <summary>Every name the file uses or declares.</summary>
    public HashSet<string> Identifiers() => Tokens.Where(t => t.IsKind(SyntaxKind.IdentifierToken)).Select(t => t.ValueText).ToHashSet(StringComparer.Ordinal);

    /// <summary>Null when the text does not parse cleanly: a file with errors proves nothing.</summary>
    public static CodeFingerprint? Of(string text)
    {
        SyntaxTree tree = CSharpSource.Parse(text, ParseOptions);
        SyntaxNode root = tree.GetRoot();
        if (root.GetDiagnostics().Any(d => d.Severity == DiagnosticSeverity.Error))
        {
            return null;
        }

        List<SyntaxToken> tokens = new();
        List<string> comments = new();
        List<string> structure = new();
        List<int> structureAt = new();
        foreach (SyntaxToken token in root.DescendantTokens(descendIntoTrivia: false))
        {
            Collect(token.LeadingTrivia, tokens.Count, comments, structure, structureAt);
            if (!token.IsKind(SyntaxKind.EndOfFileToken))
            {
                tokens.Add(token);
            }

            Collect(token.TrailingTrivia, tokens.Count, comments, structure, structureAt);
        }

        return new CodeFingerprint(root, tokens, comments, structure, structureAt);
    }

    public static bool SameTokens(IReadOnlyList<SyntaxToken> a, IReadOnlyList<SyntaxToken> b) =>
        a.Count == b.Count && a.Zip(b).All(p => SameToken(p.First, p.Second));

    public static bool SameToken(SyntaxToken a, SyntaxToken b) =>
        a.RawKind == b.RawKind && string.Equals(a.Text, b.Text, StringComparison.Ordinal);

    public static string Normalise(string text) => Whitespace().Replace(text, " ").Trim();

    private static void Collect(SyntaxTriviaList trivia, int tokensBefore, List<string> comments, List<string> structure, List<int> structureAt)
    {
        foreach (SyntaxTrivia t in trivia)
        {
            switch (t.Kind())
            {
                case SyntaxKind.WhitespaceTrivia:
                case SyntaxKind.EndOfLineTrivia:
                    break;
                case SyntaxKind.SingleLineCommentTrivia:
                case SyntaxKind.MultiLineCommentTrivia:
                case SyntaxKind.SingleLineDocumentationCommentTrivia:
                case SyntaxKind.MultiLineDocumentationCommentTrivia:
                    comments.Add(Normalise(t.ToFullString()));
                    break;
                default:
                    // Directives, disabled text, skipped tokens, conflict markers: all can change what compiles.
                    // Disabled text keeps its spacing: it is code in another configuration, strings included.
                    structure.Add(t.Kind() + ":" + (t.IsKind(SyntaxKind.DisabledTextTrivia) ? t.ToFullString() : Normalise(t.ToFullString())));
                    structureAt.Add(tokensBefore);
                    break;
            }
        }
    }

    [GeneratedRegex(@"\s+")]
    private static partial Regex Whitespace();
}
