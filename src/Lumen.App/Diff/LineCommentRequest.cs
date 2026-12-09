namespace Lumen.App.Diff;

/// <summary>The reader asked to comment on a line, or on <see cref="StartLine"/>..<see cref="Line"/>.</summary>
public sealed record LineCommentRequest(LineSide Side, int Line, int? StartLine);
