namespace Lumen.Roslyn.Symbols.Web;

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
        int start = Lines.Position(startOffset).Line;
        int end = Lines.Position(Math.Max(startOffset, endOffset - 1)).Line;
        if (end - start + 1 >= minimumLines && end > start)
        {
            Folds.Add(new FoldRun(start, end, kind, label));
        }
    }
}
