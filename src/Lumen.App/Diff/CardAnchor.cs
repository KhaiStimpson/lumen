namespace Lumen.App.Diff;

/// <summary>
/// Something shown under a line: a review card, a thread, a comment draft. Line 0 puts it at the top of the file
/// (e.g. outdated threads whose line no longer exists). <see cref="Before"/> puts it above a head line instead (a member
/// lens above its declaration).
/// </summary>
public sealed record CardAnchor(string Id, LineSide Side, int Line)
{
    /// <summary>Above the head line rather than under it.</summary>
    public bool Before { get; init; }
}
