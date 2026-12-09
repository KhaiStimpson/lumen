namespace Lumen.App.Diff;

/// <param name="IsOutsideDiff">Full file view: an unchanged line between hunks. GitHub can't attach comments there.</param>
public sealed record DiffRow(DiffRowKind Kind, int OldNumber, int NewNumber, string? CardId = null, bool IsOutsideDiff = false);
