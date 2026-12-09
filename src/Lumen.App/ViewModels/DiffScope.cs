namespace Lumen.App.ViewModels;

/// <summary>Which changes the Files tab shows: a commit, a range, or everything since the last review.</summary>
public sealed record DiffScope(string FromSha, string ToSha, string Label, bool IsSinceLastReview)
{
    public string Key => KeyOverride ?? $"{FromSha}..{ToSha}";

    /// <summary>Set for since-my-last-look, whose per-file diffs come from the engine's merge-base comparison.</summary>
    public string? KeyOverride { get; init; }

    public string? Note { get; init; }
}
