using System.Globalization;
using Lumen.Contracts;

namespace Lumen.App.ViewModels;

/// <summary>A row of the Since review diff: a hunk line, a gap between hunks, or a thread pinned under its line.</summary>
public sealed class SinceRowViewModel
{
    private SinceRowViewModel()
    {
    }

    public DiffLine? Line { get; private init; }

    public FeedbackItemViewModel? Thread { get; private init; }

    public bool IsLine => Line is not null;

    public bool IsThread => Thread is not null;

    public bool IsGap { get; private init; }

    public bool IsAdded => Line?.Kind == DiffLineKind.Added;

    public bool IsRemoved => Line?.Kind == DiffLineKind.Removed;

    public string NumberLabel => Line is null ? "" : ((IsRemoved ? Line.OldNumber : Line.NewNumber) is > 0 and var n ? n.ToString(CultureInfo.InvariantCulture) : "");

    public string Sign => IsAdded ? "+" : IsRemoved ? "−" : "";

    public string Text => Line?.Text ?? "";

    public static SinceRowViewModel For(DiffLine line) => new() { Line = line };

    public static SinceRowViewModel For(FeedbackItemViewModel thread) => new() { Thread = thread };

    public static SinceRowViewModel Gap() => new() { IsGap = true };
}
