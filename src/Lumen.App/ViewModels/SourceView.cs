using Lumen.App.Diff;

namespace Lumen.App.ViewModels;

/// <summary>A file at head (or base) shown read-only in the centre because it is not part of the change.</summary>
public sealed record SourceView(string Path, LineSide Side, string Text)
{
    public string Name => Path[(Path.LastIndexOf('/') + 1)..];

    public string Directory => Path.LastIndexOf('/') is var slash and > 0 ? Path[..slash] : "";
}
