using Lumen.App.Diff.Outline;
using Lumen.Contracts;

namespace Lumen.App.Diff.Symbols;

/// <summary>
/// Structure from the engine: when the file's symbols are READY for that side, its
/// outline names the types and members (exact spans, so collapse and the sticky header are right for C#) and its fold
/// ranges add regions, comment runs and using blocks. Anything else falls back to <paramref name="fallback"/>.
/// </summary>
public sealed class SymbolStructureProvider(Func<CodeSymbols> symbols, ICodeStructureProvider fallback) : ICodeStructureProvider
{
    public ValueTask<CodeStructure> GetStructureAsync(string path, LineSide side, string text, CancellationToken cancellationToken)
    {
        CodeSymbols current = symbols();
        if (current.Path != path || current.For(side) is not { Status: SymbolStatus.Ready } file || (file.Outline.Count == 0 && file.Folds.Count == 0))
        {
            return fallback.GetStructureAsync(path, side, text, cancellationToken);
        }

        return ValueTask.FromResult(From(file, text.Split('\n').Length));
    }

    /// <summary>The outline and folds of one file as structure ranges (lines clamped to the text shown).</summary>
    public static CodeStructure From(FileSymbols file, int lineCount)
    {
        List<StructureRange> ranges = new List<StructureRange>();
        HashSet<(int, int)> named = new HashSet<(int, int)>();
        foreach (OutlineItem item in file.Outline)
        {
            int end = Math.Min(Math.Max(item.EndLine, item.Line), lineCount);
            if (item.Line < 1 || item.Line > lineCount)
            {
                continue;
            }

            ranges.Add(new StructureRange(item.Line, end, IsType(item.Kind) ? StructureKind.Type : StructureKind.Member, Name(item)));
            named.Add((item.Line, end));
        }

        foreach (FoldRange fold in file.Folds)
        {
            int end = Math.Min(fold.EndLine, lineCount);
            if (fold.StartLine < 1 || end <= fold.StartLine || named.Contains((fold.StartLine, end)))
            {
                continue;
            }

            // A member's body fold may start a line after its name (attributes, a wrapped signature): the outline has it.
            if (fold.Kind == CodeFoldKind.Block && ranges.Any(r => r.Kind is StructureKind.Type or StructureKind.Member && r.EndLine == end && r.StartLine <= fold.StartLine && fold.StartLine - r.StartLine <= 3))
            {
                continue;
            }

            ranges.Add(new StructureRange(fold.StartLine, end, fold.Kind switch
            {
                CodeFoldKind.Region => StructureKind.Region,
                CodeFoldKind.Comment => StructureKind.Comment,
                CodeFoldKind.Usings => StructureKind.Imports,
                _ => StructureKind.Block,
            }, fold.Label.Length > 0 ? fold.Label : fold.Kind switch
            {
                CodeFoldKind.Region => "#region",
                CodeFoldKind.Comment => "/// …",
                CodeFoldKind.Usings => "using …",
                _ => "{ … }",
            }));
        }

        return new CodeStructure(ranges);
    }

    private static bool IsType(CodeSymbolKind kind) => kind is CodeSymbolKind.Class or CodeSymbolKind.Struct or CodeSymbolKind.Interface
        or CodeSymbolKind.Enum or CodeSymbolKind.Record or CodeSymbolKind.RecordStruct or CodeSymbolKind.Delegate;

    /// <summary>"class InvoiceService", "GetInvoices(DateOnly, DateOnly)", "Total": as the brace reader names them.</summary>
    private static string Name(OutlineItem item)
    {
        string keyword = item.Kind switch
        {
            CodeSymbolKind.Class => "class ",
            CodeSymbolKind.Struct => "struct ",
            CodeSymbolKind.Interface => "interface ",
            CodeSymbolKind.Enum => "enum ",
            CodeSymbolKind.Record => "record ",
            CodeSymbolKind.RecordStruct => "record struct ",
            CodeSymbolKind.Delegate => "delegate ",
            _ => "",
        };
        return keyword + (item.Detail.Length > 0 && keyword.Length == 0 ? item.Detail : item.Name);
    }
}
