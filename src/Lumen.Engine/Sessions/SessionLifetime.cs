namespace Lumen.Engine.Sessions;

/// <summary>
/// How long a review nobody is looking at keeps what it holds. The code workspaces, the repository's index and its link
/// graph go first (gigabytes on a large repository) and are built again when asked for; the diff, slices and events
/// follow, and the review then starts again when it is next opened.
/// </summary>
public sealed record SessionLifetime
{
    /// <summary>How often idle reviews are looked for.</summary>
    public TimeSpan CheckEvery { get; init; } = TimeSpan.FromSeconds(30);

    /// <summary>How long a review that was left keeps its code, so going back to it is quick.</summary>
    public TimeSpan KeepCodeFor { get; init; } = TimeSpan.FromMinutes(5);

    /// <summary>How many reviews that were left keep their code at once: the one just left.</summary>
    public int ReviewsKeepingCode { get; init; } = 1;

    /// <summary>
    /// How long a workspace nobody asks about keeps its trees and compilations, even while the review is open. They are most
    /// of what it holds, and the next question makes the ones it needs again, in about a second on a large repository.
    /// </summary>
    public TimeSpan KeepCompiledFor { get; init; } = TimeSpan.FromMinutes(3);

    /// <summary>How long the base side stays unused before it goes, even while the review is open: it is a second copy of the repository.</summary>
    public TimeSpan KeepBaseFor { get; init; } = TimeSpan.FromMinutes(10);

    /// <summary>How long a review that was left stays loaded at all.</summary>
    public TimeSpan KeepReviewFor { get; init; } = TimeSpan.FromHours(2);

    /// <summary>How many reviews that were left stay loaded.</summary>
    public int ReviewsKept { get; init; } = 8;
}
