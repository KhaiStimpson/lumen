namespace Lumen.Domain;

/// <summary>
/// What is being reviewed: a GitHub pull request, or a local clone's branch or working tree against a base ref.
/// Storage keys on <see cref="Key"/> instead of a pull request number.
/// </summary>
public abstract record ReviewTarget
{
    /// <summary>A stable string identity, used as the storage key ("pr:owner/repo#12", "local:c:/src/app|main|WorkingTree").</summary>
    public abstract string Key { get; }

    /// <summary>For example "owner/repo#12" or "app · feature/x vs main".</summary>
    public abstract string DisplayName { get; }

    /// <summary>Posting (comments, reviews, Viewed ticks) only exists for pull requests.</summary>
    public abstract bool CanPost { get; }

    /// <summary>Parses a <see cref="Key"/> back; false for anything unrecognised.</summary>
    public static bool TryParse(string? key, out ReviewTarget target)
    {
        target = null!;
        if (key is null)
        {
            return false;
        }

        if (key.StartsWith("pr:", StringComparison.Ordinal) && PullRequestKey.TryParse(key[3..], out PullRequestKey? pr))
        {
            target = new PullRequestTarget(pr);
            return true;
        }

        if (key.StartsWith("local:", StringComparison.Ordinal))
        {
            string[] parts = key[6..].Split('|');
            if (parts.Length == 3 && parts[2].Split(':', 2) is [var kind, ..] split && Enum.TryParse<LocalHeadKind>(kind, out LocalHeadKind headKind))
            {
                target = new LocalBranchTarget(parts[0], parts[1], headKind, split.Length > 1 ? split[1] : null);
                return true;
            }
        }

        return false;
    }
}
