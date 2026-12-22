using Lumen.Domain;

namespace Lumen.Code.Flags.Scripts;

/// <summary>Something in one side of a TypeScript or JSX file that is a red flag if the change brought it.</summary>
/// <param name="Key">The same on both sides when it is the same finding, wherever in its member a formatter put it.</param>
/// <param name="Alike">
/// The same for findings that may replace one another where the change edited a line: that line had one already. Null
/// when what it says is the point, as with the markup that is written.
/// </param>
/// <param name="From">Its first line, 1-based.</param>
/// <param name="To">Its last line.</param>
/// <param name="Count">How many there are on the line.</param>
internal sealed record ScriptFinding(FlagKind Kind, string Member, string Key, string? Alike, int From, int To, string Message, int Count = 1)
{
    /// <summary>What identifies the flag instead of its line, when the line may hold what must not be kept.</summary>
    public string Identity { get; init; } = "";
}
