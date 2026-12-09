using Lumen.Contracts;

namespace Lumen.App.Diff;

/// <summary>
/// Changed lines proven mechanical, shown as one inline badge (hosted like a review card, id <c>fold:{Id}</c>). When
/// collapsed the lines are left out; when expanded they follow the badge. Old/new spans are 0 when a side has none.
/// </summary>
public sealed record DiffFold(string Id, int OldStart, int OldEnd, int NewStart, int NewEnd, bool Expanded)
{
    public const string CardPrefix = "fold:";

    public string CardId => CardPrefix + Id;

    public bool Covers(DiffLine line) => line.Kind switch
    {
        DiffLineKind.Added => NewStart > 0 && line.NewNumber >= NewStart && line.NewNumber <= NewEnd,
        DiffLineKind.Removed => OldStart > 0 && line.OldNumber >= OldStart && line.OldNumber <= OldEnd,
        _ => false,
    };
}
