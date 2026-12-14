using Lumen.Domain;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Lumen.Code.Flags;

/// <summary>One changed file as the red-flag detectors see it: the diff plus both sides' text where readable.</summary>
public sealed class FlagFile(ChangedFile file, string? baseText, string? headText)
{
    private static readonly CSharpParseOptions Parse = new(LanguageVersion.Preview);
    private SyntaxTree? _baseTree;
    private SyntaxTree? _headTree;
    private HashSet<string>? _addedNormalised;
    private HashSet<string>? _headNormalised;
    private Dictionary<int, IfStatementSyntax>? _baseIfs;
    private Dictionary<string, MemberDeclarationSyntax>? _headMembers;
    private HashSet<string>? _addedIfs;

    public ChangedFile File { get; } = file;

    public string Path => File.Path;

    public string? BaseText { get; } = baseText;

    public string? HeadText { get; } = headText;

    public bool IsCSharp => Path.EndsWith(".cs", StringComparison.OrdinalIgnoreCase);

    public IEnumerable<DiffLine> Added => File.Hunks.SelectMany(h => h.Lines).Where(l => l.Kind == DiffLineKind.Added && l.NewNumber is not null);

    /// <summary>Added lines that are code, not comments (<c>//</c>, <c>/* */</c>, <c>@* *@</c>, <c>&lt;!-- --&gt;</c>).</summary>
    public IEnumerable<DiffLine> AddedCode => Added.Where(l => !RedFlags.IsCommentLine(l.Text));

    public IEnumerable<DiffLine> Removed => File.Hunks.SelectMany(h => h.Lines).Where(l => l.Kind == DiffLineKind.Removed && l.OldNumber is not null);

    /// <summary>Head syntax for C# files; null when unreadable or not C#.</summary>
    public SyntaxTree? HeadTree => IsCSharp && HeadText is { } t ? _headTree ??= CSharpSource.Parse(t, Parse) : null;

    public SyntaxTree? BaseTree => IsCSharp && BaseText is { } t ? _baseTree ??= CSharpSource.Parse(t, Parse) : null;

    /// <summary>Whether an added line with the same normalised text exists: a moved line was not removed.</summary>
    public bool StillAdded(string text) =>
        (_addedNormalised ??= new HashSet<string>(Added.Select(l => RedFlag.Normalise(l.Text)), StringComparer.Ordinal)).Contains(RedFlag.Normalise(text));

    /// <summary>The first <c>if</c> statement starting on a 1-based base line.</summary>
    public IfStatementSyntax? BaseIfAt(int line) =>
        (_baseIfs ??= BaseTree is { } tree ? IfStatements(tree).GroupBy(RedFlags.LineOf).ToDictionary(g => g.Key, g => g.First()) : []).GetValueOrDefault(line);

    /// <summary>The first head method, constructor or property that <see cref="RedFlags.MemberAt"/> names <paramref name="member"/>.</summary>
    public MemberDeclarationSyntax? HeadMember(string member)
    {
        if (_headMembers is null)
        {
            _headMembers = new(StringComparer.Ordinal);
            if (HeadTree is { } tree)
            {
                foreach (MemberDeclarationSyntax m in tree.GetRoot().DescendantNodes().OfType<MemberDeclarationSyntax>().Where(m => m is MethodDeclarationSyntax or ConstructorDeclarationSyntax or PropertyDeclarationSyntax))
                {
                    _headMembers.TryAdd(RedFlags.MemberAt(tree, RedFlags.LineOf(m)), m);
                }
            }
        }

        return _headMembers.GetValueOrDefault(member);
    }

    /// <summary>Whether an <c>if</c> statement on added head lines reads <paramref name="normalised"/>, word for word.</summary>
    public bool AddsIf(string normalised)
    {
        if (_addedIfs is null)
        {
            HashSet<int> added = Added.Select(l => l.NewNumber!.Value).ToHashSet();
            _addedIfs = HeadTree is { } tree
                ? new HashSet<string>(IfStatements(tree).Where(i => added.Contains(RedFlags.LineOf(i))).Select(i => RedFlag.Normalise(i.ToString())), StringComparer.Ordinal)
                : [];
        }

        return _addedIfs.Contains(normalised);
    }

    private static IEnumerable<IfStatementSyntax> IfStatements(SyntaxTree tree) => tree.GetRoot().DescendantNodes().OfType<IfStatementSyntax>();

    public bool HeadContains(string normalised) =>
        HeadText is { } t && (_headNormalised ??= new HashSet<string>(t.Split('\n').Select(RedFlag.Normalise), StringComparer.Ordinal)).Contains(normalised);
}
