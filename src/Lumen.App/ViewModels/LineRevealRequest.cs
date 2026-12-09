using Lumen.App.Diff;

namespace Lumen.App.ViewModels;

/// <summary>Bring a line, or the card under it, into view.</summary>
public sealed record LineRevealRequest(string Path, LineSide Side, int Line, string? CardId);
