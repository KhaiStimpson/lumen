using Lumen.Domain;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace Lumen.Roslyn.Flags;

/// <summary>One changed file as the red-flag detectors see it: the diff plus both sides' text where readable.</summary>
public sealed class FlagFile(ChangedFile file, string? baseText, string? headText)
{
    private static readonly CSharpParseOptions Parse = new(LanguageVersion.Preview);
    private SyntaxTree? _baseTree;
    private SyntaxTree? _headTree;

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
    public SyntaxTree? HeadTree => IsCSharp && HeadText is { } t ? _headTree ??= CSharpSyntaxTree.ParseText(t, Parse) : null;

    public SyntaxTree? BaseTree => IsCSharp && BaseText is { } t ? _baseTree ??= CSharpSyntaxTree.ParseText(t, Parse) : null;

    /// <summary>Whether an added line with the same normalised text exists: a moved line was not removed.</summary>
    public bool StillAdded(string text) => Added.Any(l => RedFlag.Normalise(l.Text) == RedFlag.Normalise(text));

    public bool HeadContains(string normalised) =>
        HeadText is { } t && t.Split('\n').Any(l => RedFlag.Normalise(l) == normalised);
}
