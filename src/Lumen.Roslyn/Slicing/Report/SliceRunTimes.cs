namespace Lumen.Roslyn.Slicing.Report;

/// <summary>How long each slicing step took, and where it stopped if it did (Index, Links or Slicing).</summary>
public sealed record SliceRunTimes
{
    public TimeSpan Index { get; init; }

    public TimeSpan Links { get; init; }

    public TimeSpan Slicing { get; init; }

    public TimeSpan Total { get; init; }

    public bool FromCache { get; init; }

    public string StoppedIn { get; init; } = "";
}
