namespace Lumen.App.Diff;

public enum DiffRowKind
{
    HunkHeader,
    Context,
    Added,
    Removed,

    /// <summary>A one-character placeholder line that hosts an inline review card.</summary>
    Card,

    /// <summary>Split view: the other side has a line here and this side doesn't.</summary>
    Filler,
}
