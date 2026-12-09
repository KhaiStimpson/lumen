namespace Lumen.Domain;

/// <summary>Which side of a diff a comment sits on. Right is the head (added and unchanged lines).</summary>
public enum DiffSide
{
    Right,
    Left,
}
