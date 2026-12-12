namespace Lumen.App.Services;

/// <summary>
/// Holds and debounce delays. These aren't motion (motion durations are the Gauge tokens in <c>GaugeMotion</c>):
/// they say how long something stays, or how long typing must rest, and each has a name here instead of a literal.
/// </summary>
public static class Timings
{
    /// <summary>How long a toast stays before it leaves.</summary>
    public static readonly TimeSpan ToastHold = TimeSpan.FromMilliseconds(3200);

    /// <summary>How long the zoom badge stays after the zoom changes.</summary>
    public static readonly TimeSpan ZoomBadgeHold = TimeSpan.FromMilliseconds(1200);

    /// <summary>How long a jumped-to line stays marked before it fades.</summary>
    public static readonly TimeSpan FlashHold = TimeSpan.FromMilliseconds(1360);

    /// <summary>How long the pointer rests on a symbol before its hover card opens.</summary>
    public static readonly TimeSpan HoverDelay = TimeSpan.FromMilliseconds(450);

    /// <summary>How long the caret rests before the other occurrences of its word are marked.</summary>
    public static readonly TimeSpan OccurrenceDelay = TimeSpan.FromMilliseconds(250);

    /// <summary>How long typing rests before the palette asks the engine for symbols.</summary>
    public static readonly TimeSpan SymbolSearchDebounce = TimeSpan.FromMilliseconds(150);

    /// <summary>How long an inbox selection stays put before the engine warms it (J/K through the list warms nothing).</summary>
    public static readonly TimeSpan InboxPrepareDelay = TimeSpan.FromMilliseconds(350);

    /// <summary>A G-chord's second key must come within this (Sagaro standard section 10).</summary>
    public static readonly TimeSpan ChordWindow = TimeSpan.FromMilliseconds(1200);

    /// <summary>The repaint interval of the indeterminate progress loop.</summary>
    public static readonly TimeSpan FrameInterval = TimeSpan.FromMilliseconds(16);

    /// <summary>One step of the critically damped scroll spring.</summary>
    public static readonly TimeSpan SpringStep = TimeSpan.FromMilliseconds(8);

    /// <summary>How often the app asks whether the engine it started is ready yet.</summary>
    public static readonly TimeSpan EnginePoll = TimeSpan.FromMilliseconds(150);

    /// <summary>How long the caret rests before the Dossier asks about the member under it.</summary>
    public static readonly TimeSpan DossierDebounce = TimeSpan.FromMilliseconds(150);

    /// <summary>How often the references panel checks which result is being read.</summary>
    public static readonly TimeSpan ReadingRefresh = TimeSpan.FromMilliseconds(60);

    /// <summary>The longest a find-in-file regular expression may run.</summary>
    public static readonly TimeSpan RegexTimeout = TimeSpan.FromMilliseconds(250);
}
