namespace Lumen.Roslyn.Symbols.Web;

/// <summary>Where a markup link goes. <see cref="Key"/> ties links and declarations together for usage searches.</summary>
internal abstract record WebTarget(string Key);

/// <summary>A place in a file: a view, a script, an element's id, a stylesheet rule, a script declaration.</summary>
internal sealed record PlaceTarget(string Key, string Path, int Line, int Column, int Length, string Name, CodeSymbolKind Kind) : WebTarget(Key);

/// <summary>A C# type or member, found through Roslyn when asked (so building links binds nothing).</summary>
internal sealed record CSharpTarget(string Key, string Path, string QualifiedType, string? Member) : WebTarget(Key);

/// <summary>
/// A span of a view, script or stylesheet that goes somewhere, with why in words and the kind a usage search gives it
/// from the other end.
/// </summary>
internal sealed record WebLink(int Line, int Column, int Length, string Name, string Reason, UsageKind Usage, IReadOnlyList<WebTarget> Targets)
{
    /// <summary>A script identifier going to its declaration: shown as a symbol, not a link.</summary>
    public bool IsSymbol { get; init; }

    public CodeSymbolKind Kind { get; init; } = CodeSymbolKind.Unknown;

    /// <summary>False for a declaration's own link (a rule's class going to the markup using it): not a usage of anything.</summary>
    public bool IsUsage { get; init; } = true;
}

/// <summary>Something a web file declares that usages can be searched for: an element id, a rule's class, a script name.</summary>
internal sealed record WebDeclaration(int Line, int Column, int Length, string Key, string Name, CodeSymbolKind Kind, string Detail);

internal enum WebFileKind
{
    Razor,
    WebForms,
    Script,
    Style,
    CSharp,
}

/// <summary>One file's navigation: links, declarations, outline and folds, with its text and line table.</summary>
internal sealed class WebFile(string path, WebFileKind kind, string text)
{
    public string Path { get; } = path;

    public WebFileKind Kind { get; } = kind;

    public string Text { get; } = text;

    public TextLines Lines { get; } = new(text);

    public List<WebLink> Links { get; } = [];

    public List<WebDeclaration> Declarations { get; } = [];

    public List<OutlineEntry> Outline { get; } = [];

    public List<FoldRun> Folds { get; } = [];

    public RazorDocument? Razor { get; init; }

    /// <summary>The link at a position (the caret just after one still counts).</summary>
    public WebLink? LinkAt(int line, int column) =>
        Links.FirstOrDefault(l => l.Line == line && column >= l.Column && column < l.Column + Math.Max(1, l.Length))
        ?? Links.FirstOrDefault(l => l.Line == line && column == l.Column + l.Length && l.Length > 0);

    public WebDeclaration? DeclarationAt(int line, int column) =>
        Declarations.FirstOrDefault(d => d.Line == line && column >= d.Column && column <= d.Column + d.Length);

    /// <summary>Every declaration at a position: a script function is also the namespace member it is exported as.</summary>
    public IEnumerable<WebDeclaration> DeclarationsAt(int line, int column) =>
        Declarations.Where(d => d.Line == line && column >= d.Column && column <= d.Column + d.Length);

    public void AddFold(int startOffset, int endOffset, CodeFoldKind kind, string label, int minimumLines = 2)
    {
        var start = Lines.Position(startOffset).Line;
        var end = Lines.Position(Math.Max(startOffset, endOffset - 1)).Line;
        if (end - start + 1 >= minimumLines && end > start)
        {
            Folds.Add(new FoldRun(start, end, kind, label));
        }
    }
}

/// <summary>Line starts of a text: offsets to 1-based lines and 0-based UTF-16 columns and back.</summary>
internal sealed class TextLines
{
    private readonly string _text;
    private readonly List<int> _starts = [0];

    public TextLines(string text)
    {
        _text = text;
        for (var i = 0; i < text.Length; i++)
        {
            if (text[i] == '\n')
            {
                _starts.Add(i + 1);
            }
        }
    }

    public int Count => _starts.Count;

    public (int Line, int Column) Position(int offset)
    {
        offset = Math.Clamp(offset, 0, _text.Length);
        var index = _starts.BinarySearch(offset);
        if (index < 0)
        {
            index = ~index - 1;
        }

        return (index + 1, offset - _starts[index]);
    }

    /// <summary>The offset of a 1-based line and 0-based column, clamped to the line; -1 when the line doesn't exist.</summary>
    public int Offset(int line, int column)
    {
        if (line < 1 || line > _starts.Count)
        {
            return -1;
        }

        var start = _starts[line - 1];
        var end = LineEnd(line);
        return start + Math.Clamp(column, 0, end - start);
    }

    /// <summary>The offset where a line's text ends (before its line break).</summary>
    public int LineEnd(int line)
    {
        var end = line < _starts.Count ? _starts[line] - 1 : _text.Length;
        if (end > _starts[line - 1] && end - 1 < _text.Length && end > 0 && _text[end - 1] == '\r')
        {
            end--;
        }

        return Math.Max(end, _starts[line - 1]);
    }

    public string LineText(int line) => line < 1 || line > _starts.Count ? "" : _text[_starts[line - 1]..LineEnd(line)];
}
