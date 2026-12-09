using Lumen.App.Diff;

namespace Lumen.App.ViewModels;

/// <summary>A line to go to (Ctrl+G), on the head side unless the reader asked for the base.</summary>
public sealed record GoToLineRequest(LineSide Side, int Line, int DocumentLine);
