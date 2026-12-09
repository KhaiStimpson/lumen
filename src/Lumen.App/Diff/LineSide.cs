namespace Lumen.App.Diff;

/// <summary>Which side of the diff a line number refers to. Right is the head; Left is the base (deleted lines).</summary>
public enum LineSide
{
    Right,
    Left,
}
