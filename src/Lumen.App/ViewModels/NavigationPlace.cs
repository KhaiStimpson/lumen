using System.Globalization;
using Lumen.App.Diff;
using Lumen.Domain.Display;

namespace Lumen.App.ViewModels;

/// <summary>
/// A place the reader was: the file, whether it was a changed file's diff or a
/// read-only source view, the side and line at the caret, the exact scroll offset and whether the full file was shown,
/// so going back lands exactly where they left. A source view also has the side it was read from.
/// </summary>
public sealed record NavigationPlace(string Path, bool IsSource, LineSide Side, int Line, int Column, double ScrollOffset, bool FullFile, int DocumentLine, LineSide SourceSide = LineSide.Right)
{
    public string FileName => PathNames.FileName(Path);

    /// <summary>"InvoiceService.cs line 28" (or "… base line 12").</summary>
    public string Label => Line > 0
        ? string.Create(CultureInfo.InvariantCulture, $"{FileName} {(Side == LineSide.Left ? "base line" : "line")} {Line}")
        : FileName;
}
