namespace Lumen.Engine;

public sealed record InboxPreferences
{
    /// <summary>"owner/name" of repositories whose open pull requests appear in the inbox.</summary>
    public IReadOnlyList<string> WatchedRepositories { get; init; } = [];

    public double PollSeconds { get; init; } = 120;

    /// <summary>Inbox filters saved by name, in the user's order.</summary>
    public IReadOnlyList<SavedInboxViewPreference> SavedViews { get; init; } = [];
}
