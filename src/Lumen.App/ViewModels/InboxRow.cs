using Lumen.Contracts;

namespace Lumen.App.ViewModels;

/// <summary>One row of the inbox workbench: a pull request or a local branch, flattened for filtering.</summary>
public sealed record InboxRow
{
    private static readonly HashSet<string> Bots = new(StringComparer.OrdinalIgnoreCase) { "dependabot", "renovate", "github-actions", "snyk-bot", "mergify" };

    public required string Key { get; init; }

    /// <summary>What opening it takes: "owner/name#12", or empty for a local branch (opened by <see cref="Local"/>).</summary>
    public string Reference { get; init; } = "";

    public InboxRowSource Source { get; init; }

    public string Title { get; init; } = "";

    public int Number { get; init; }

    /// <summary>"owner/name"; for a local branch, the clone's folder name.</summary>
    public string Repository { get; init; } = "";

    public string Branch { get; init; } = "";

    public string Author { get; init; } = "";

    public bool Unread { get; init; }

    public bool IsNew { get; init; }

    public bool IsDraft { get; init; }

    public InboxCheckState Checks { get; init; }

    /// <summary>Null for a local branch.</summary>
    public InboxReviewState? Review { get; init; }

    public DateTimeOffset Updated { get; init; }

    public int ChangedLines { get; init; }

    public ReviewProgress Progress { get; init; } = new();

    public string Url { get; init; } = "";

    public InboxItem? Item { get; init; }

    public LocalBranchItem? Local { get; init; }

    public bool Analysed => Progress.Analysed;

    public bool IsBot => Author.EndsWith("[bot]", StringComparison.OrdinalIgnoreCase) || Bots.Contains(Author);

    public static InboxRow From(InboxItem item, InboxRowSource source) => new()
    {
        Key = $"{item.PullRequest.Owner}/{item.PullRequest.Name}#{item.PullRequest.Number}".ToLowerInvariant(),
        Reference = $"{item.PullRequest.Owner}/{item.PullRequest.Name}#{item.PullRequest.Number}",
        Source = source,
        Title = item.Title,
        Number = item.PullRequest.Number,
        Repository = $"{item.PullRequest.Owner}/{item.PullRequest.Name}",
        Author = item.Author,
        Unread = item.Unread,
        IsNew = item.IsNew,
        IsDraft = item.IsDraft,
        Checks = item.Checks,
        Review = item.Review,
        Updated = item.UpdatedAt?.ToDateTimeOffset() ?? DateTimeOffset.MinValue,
        ChangedLines = item.Progress is { ChangedLines: > 0 } p ? p.ChangedLines : item.Additions + item.Deletions,
        Progress = item.Progress ?? new ReviewProgress { ChangedLines = item.Additions + item.Deletions },
        Url = item.Url,
        Item = item,
    };

    public static InboxRow From(LocalBranchItem item)
    {
        string path = item.Ref.ClonePath.TrimEnd('\\', '/');
        string folder = path[(Math.Max(path.LastIndexOf('\\'), path.LastIndexOf('/')) + 1)..];
        string head = item.Ref.WorkingTree ? "Working tree" : item.Ref.HeadRef;
        return new InboxRow
        {
            Key = $"local:{path}@{head}..{item.Ref.BaseRef}".ToLowerInvariant(),
            Source = InboxRowSource.Local,
            Title = head,
            Repository = folder,
            Branch = item.Ref.WorkingTree ? "" : item.Ref.HeadRef,
            Updated = item.LastOpenedAt?.ToDateTimeOffset() ?? DateTimeOffset.MinValue,
            ChangedLines = item.Progress?.ChangedLines ?? 0,
            Progress = item.Progress ?? new ReviewProgress(),
            Local = item,
        };
    }
}
