namespace Lumen.App.Diff;

/// <summary>
/// A place in the file under review: the side (head = <see cref="LineSide.Right"/>,
/// base = <see cref="LineSide.Left"/>), the 1-based line, and the 0-based UTF-16 column of that line. A tab is one column.
/// </summary>
public readonly record struct FilePosition(LineSide Side, int Line, int Column);
