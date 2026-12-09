namespace Lumen.Domain;

/// <summary>Hunks that are one idea across the PR, such as a rename applied in many files.</summary>
public sealed record TriageGroup
{
    public required string Id { get; init; }

    public required ChangeClass Class { get; init; }

    /// <summary>For example "Renamed `Foo`→`Bar`".</summary>
    public required string Title { get; init; }

    public required IReadOnlyList<HunkTriage> Members { get; init; }
}
