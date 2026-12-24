using Lumen.Code.TypeScript;
using Lumen.Domain;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Lumen.Code.Flags;

/// <summary>One changed file as the red-flag detectors see it: the diff plus both sides' text where readable.</summary>
public sealed class FlagFile(ChangedFile file, string? baseText, string? headText)
{
    private static readonly CSharpParseOptions Parse = new(LanguageVersion.Preview);
    private Reading _reading = new();
    private HeadFacts? _head;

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
    public SyntaxTree? HeadTree => _reading.HeadTree ??= ParseHead();

    public SyntaxTree? BaseTree => IsCSharp && BaseText is { } t ? _reading.BaseTree ??= CSharpSource.Parse(t, Parse) : null;

    /// <summary>Head syntax for TypeScript, TSX and JSX; null when it is something else or can't be read.</summary>
    internal TypeScriptTree? HeadScript => (_reading.HeadScript ??= new(() => HeadText is { } t ? TypeScriptSource.Parse(Path, t) : null)).Value;

    // A file renamed from .js has a base only the head's grammar can read.
    internal TypeScriptTree? BaseScript => (_reading.BaseScript ??= new(() => BaseText is { } t ? TypeScriptSource.Parse(Path, t) : null)).Value;

    /// <summary>
    /// Drops the trees and what was read from them, once the file's own detectors are done: a tree can be many times its
    /// file's size. Asked again, they are read again.
    /// </summary>
    internal void Forget() => _reading = new Reading();

    /// <summary>What other files ask about this one's head, kept without its tree; null when it has none.</summary>
    internal HeadFacts? Head => _head ??= (_reading.HeadTree ?? ParseHead()) is { } tree ? HeadFacts.Of(tree, Added.Select(l => l.NewNumber!.Value).ToHashSet()) : null;

    /// <summary>A 1-based line, or empty past the end.</summary>
    public string HeadLine(int line) => LineIn(_reading.HeadLines ??= HeadText?.Split('\n') ?? [], line);

    public string BaseLine(int line) => LineIn(_reading.BaseLines ??= BaseText?.Split('\n') ?? [], line);

    private static string LineIn(string[] lines, int line) => line >= 1 && line <= lines.Length ? lines[line - 1] : "";

    /// <summary>Whether an added line with the same normalised text exists: a moved line was not removed.</summary>
    public bool StillAdded(string text) =>
        (_reading.AddedNormalised ??= new HashSet<string>(Added.Select(l => RedFlag.Normalise(l.Text)), StringComparer.Ordinal)).Contains(RedFlag.Normalise(text));

    /// <summary>The first <c>if</c> statement starting on a 1-based base line.</summary>
    public IfStatementSyntax? BaseIfAt(int line) =>
        (_reading.BaseIfs ??= BaseTree is { } tree ? IfStatements(tree).GroupBy(RedFlags.LineOf).ToDictionary(g => g.Key, g => g.First()) : []).GetValueOrDefault(line);

    /// <summary>The first head method, constructor or property that <see cref="RedFlags.MemberAt"/> names <paramref name="member"/>.</summary>
    public MemberDeclarationSyntax? HeadMember(string member)
    {
        if (_reading.HeadMembers is not { } members)
        {
            _reading.HeadMembers = members = new(StringComparer.Ordinal);
            if (HeadTree is { } tree)
            {
                foreach (MemberDeclarationSyntax m in tree.GetRoot().DescendantNodes().OfType<MemberDeclarationSyntax>().Where(m => m is MethodDeclarationSyntax or ConstructorDeclarationSyntax or PropertyDeclarationSyntax))
                {
                    members.TryAdd(RedFlags.MemberAt(tree, RedFlags.LineOf(m)), m);
                }
            }
        }

        return members.GetValueOrDefault(member);
    }

    /// <summary>Whether an <c>if</c> statement on added head lines reads <paramref name="normalised"/>, word for word.</summary>
    public bool AddsIf(string normalised) => Head?.AddedIfs.Contains(normalised) == true;

    private SyntaxTree? ParseHead() => IsCSharp && HeadText is { } t ? CSharpSource.Parse(t, Parse) : null;

    internal static IEnumerable<IfStatementSyntax> IfStatements(SyntaxTree tree) => tree.GetRoot().DescendantNodes().OfType<IfStatementSyntax>();

    public bool HeadContains(string normalised) =>
        HeadText is { } t && (_reading.HeadNormalised ??= new HashSet<string>(t.Split('\n').Select(RedFlag.Normalise), StringComparer.Ordinal)).Contains(normalised);

    /// <summary>What is read from both texts for this file's own detectors.</summary>
    private sealed class Reading
    {
        public SyntaxTree? BaseTree { get; set; }

        public SyntaxTree? HeadTree { get; set; }

        public Lazy<TypeScriptTree?>? BaseScript { get; set; }

        public Lazy<TypeScriptTree?>? HeadScript { get; set; }

        public string[]? BaseLines { get; set; }

        public string[]? HeadLines { get; set; }

        public HashSet<string>? AddedNormalised { get; set; }

        public HashSet<string>? HeadNormalised { get; set; }

        public Dictionary<int, IfStatementSyntax>? BaseIfs { get; set; }

        public Dictionary<string, MemberDeclarationSyntax>? HeadMembers { get; set; }
    }
}
