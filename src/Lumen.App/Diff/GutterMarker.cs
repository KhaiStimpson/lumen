namespace Lumen.App.Diff;

/// <summary>A review marker in the gutter. Shape encodes the kind so colour is never the only signal.</summary>
public sealed record GutterMarker(string Id, int NewLine, string Kind, bool IsCurrent, bool IsResolved, bool IsNew);
