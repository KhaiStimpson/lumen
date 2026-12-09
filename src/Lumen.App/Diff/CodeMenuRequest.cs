using Avalonia;

namespace Lumen.App.Diff;

/// <summary>Right-click or the Menu key on code: where (null off the code) and the point to open the menu at.</summary>
public sealed record CodeMenuRequest(string Path, FilePosition? Position, Point At);
