using Lumen.Domain;

namespace Lumen.Code.Flags.Scripts;

/// <summary>Something in one side of a TypeScript or JSX file that is a red flag if the change brought it.</summary>
/// <param name="Key">The same on both sides when it is the same finding, wherever a formatter put it.</param>
/// <param name="From">Its first line, 1-based.</param>
/// <param name="To">Its last line.</param>
/// <param name="Count">How many the line has. Only for findings counted per member.</param>
/// <param name="IsCounted">New only when its member has more of them than before: an edited line that had one already isn't.</param>
internal sealed record ScriptFinding(FlagKind Kind, string Member, string Key, int From, int To, string Message, int Count = 1, bool IsCounted = false);
