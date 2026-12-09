using System.Globalization;
using AvaloniaEdit.Document;
using AvaloniaEdit.Editing;
using AvaloniaEdit.Folding;

namespace Lumen.App.Diff.Outline;

/// <summary>
/// Code folding in the full-file view ("outlining", as Visual Studio calls it): collapse a type, member, block,
/// region or comment to its first line and a "⋯ N lines" summary. Chevrons in their own narrow margin; Ctrl+M, M
/// toggles the innermost range at the caret, Ctrl+M, L toggles all, Ctrl+M, O collapses to definitions.
/// Not to be confused with the mechanical-change badges (<see cref="DiffFold"/>), which are review cards that hide
/// changed lines proven boilerplate; outlining hides unchanged structure and only ever in the full-file view.
/// </summary>
internal sealed class OutlineFolding
{
    private readonly DiffEditor _owner;
    private readonly TextArea _area;
    private readonly OutlineFoldMargin _margin;
    private FoldingManager? _manager;

    public OutlineFolding(DiffEditor owner, TextArea area)
    {
        _owner = owner;
        _area = area;
        _margin = new OutlineFoldMargin(this, owner) { IsVisible = false };
        area.LeftMargins.Add(_margin);
    }

    public bool IsActive => _manager is not null;

    public IEnumerable<FoldingSection> Sections => _manager?.AllFoldings ?? [];

    /// <summary>Drops the foldings; call before the editor's document is replaced.</summary>
    public void Detach()
    {
        if (_manager is not null)
        {
            FoldingManager.Uninstall(_manager);
            _manager = null;
        }

        _margin.IsVisible = false;
    }

    /// <summary>Shows <paramref name="structure"/>'s fold ranges; <paramref name="documentLines"/> maps file line - 1 to document line.</summary>
    public void Apply(CodeStructure structure, IReadOnlyList<int> documentLines)
    {
        TextDocument document = _area.Document;
        List<NewFolding> foldings = new();
        Dictionary<(int, int), StructureRange> ranges = new();
        foreach (StructureRange range in structure.FoldRanges)
        {
            if (range.StartLine < 1 || range.EndLine > documentLines.Count)
            {
                continue;
            }

            DocumentLine startLine = document.GetLineByNumber(documentLines[range.StartLine - 1]);
            DocumentLine endLine = document.GetLineByNumber(documentLines[range.EndLine - 1]);
            if (endLine.LineNumber <= startLine.LineNumber)
            {
                continue;
            }

            if (!ranges.TryAdd((startLine.EndOffset, endLine.EndOffset), range))
            {
                continue;
            }

            foldings.Add(new NewFolding(startLine.EndOffset, endLine.EndOffset)
            {
                Name = Summary(range),
                IsDefinition = range.Kind is StructureKind.Member or StructureKind.Type,
            });
        }

        if (foldings.Count == 0)
        {
            Detach();
            return;
        }

        if (_manager is null)
        {
            _manager = FoldingManager.Install(_area);

            // Install adds AvaloniaEdit's own +/- margin; the chevron margin replaces it. It stays in the tree, hidden:
            // the folding manager collapses lines through the text view that margin is attached to.
            foreach (FoldingMargin margin in _area.LeftMargins.OfType<FoldingMargin>())
            {
                margin.IsVisible = false;
            }
        }

        FoldingElementGenerator.TextBrush = _owner.Brush("Text.Secondary");
        _manager.UpdateFoldings(foldings.OrderBy(f => f.StartOffset), -1);
        foreach (FoldingSection section in _manager.AllFoldings)
        {
            section.Tag = ranges.GetValueOrDefault((section.StartOffset, section.EndOffset));
        }

        _margin.IsVisible = true;
        _margin.InvalidateVisual();
    }

    /// <summary>"⋯ 12 lines": what a folded range shows after its first line.</summary>
    public static string Summary(StructureRange range) =>
        string.Create(CultureInfo.InvariantCulture, $"⋯ {range.HiddenLines} {(range.HiddenLines == 1 ? "line" : "lines")}");

    /// <summary>Foldings that start on document line <paramref name="line"/> (their header line).</summary>
    public IEnumerable<FoldingSection> StartingOn(int line)
    {
        if (_manager is null || line < 1 || line > _area.Document.LineCount)
        {
            return [];
        }

        return _manager.GetFoldingsAt(_area.Document.GetLineByNumber(line).EndOffset);
    }

    /// <summary>Ctrl+M, M: the innermost range the caret is in (or whose header it is on) folds or opens.</summary>
    public bool ToggleAtCaret()
    {
        if (_manager is null)
        {
            return false;
        }

        DocumentLine line = _area.Document.GetLineByOffset(_area.Caret.Offset);
        FoldingSection? section = StartingOn(line.LineNumber).FirstOrDefault()
            ?? _manager.GetFoldingsContaining(line.Offset).LastOrDefault()
            ?? _manager.GetFoldingsContaining(line.EndOffset).LastOrDefault();
        if (section is null)
        {
            return false;
        }

        section.IsFolded = !section.IsFolded;
        _margin.InvalidateVisual();
        return true;
    }

    /// <summary>Ctrl+M, L: fold everything, or open everything if anything is folded.</summary>
    public bool ToggleAll()
    {
        if (_manager is null)
        {
            return false;
        }

        bool fold = !_manager.AllFoldings.Any(f => f.IsFolded);
        foreach (FoldingSection section in _manager.AllFoldings)
        {
            section.IsFolded = fold;
        }

        _margin.InvalidateVisual();
        return true;
    }

    /// <summary>Ctrl+M, O: members, comments and imports fold; types and namespaces stay open.</summary>
    public bool CollapseToDefinitions()
    {
        if (_manager is null)
        {
            return false;
        }

        foreach (FoldingSection section in _manager.AllFoldings)
        {
            section.IsFolded = section.Tag is StructureRange { Kind: StructureKind.Member or StructureKind.Comment or StructureKind.Imports or StructureKind.Region };
        }

        _margin.InvalidateVisual();
        return true;
    }

    /// <summary>Opens any folded range hiding document line <paramref name="line"/> (go to line, find, reveal).</summary>
    public void Unfold(int line)
    {
        if (_manager is null || line < 1 || line > _area.Document.LineCount)
        {
            return;
        }

        int offset = _area.Document.GetLineByNumber(line).Offset;
        foreach (FoldingSection section in _manager.GetFoldingsContaining(offset).Where(s => s.IsFolded && s.StartOffset < offset))
        {
            section.IsFolded = false;
        }

        _margin.InvalidateVisual();
    }

    internal void Toggle(FoldingSection section)
    {
        section.IsFolded = !section.IsFolded;
        _margin.InvalidateVisual();
    }
}
