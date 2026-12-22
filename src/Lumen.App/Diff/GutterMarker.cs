namespace Lumen.App.Diff;

/// <summary>A red flag's marker in the gutter.</summary>
public sealed record GutterMarker(string Id, int NewLine, bool IsCurrent);
