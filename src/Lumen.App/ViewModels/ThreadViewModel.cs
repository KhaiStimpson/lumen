using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using Lumen.App.Diff;
using Lumen.App.Markdown;
using Lumen.Contracts;

namespace Lumen.App.ViewModels;

/// <summary>An existing review thread, shown inline under its line.</summary>
public sealed partial class ThreadViewModel : ObservableObject
{
    public ThreadViewModel(ReviewThread model, DateTimeOffset now, string? suggestionBase)
    {
        Model = model;
        Comments = [.. model.Comments.Select(c => new ThreadCommentViewModel(c, now, suggestionBase))];
        IsCollapsed = model.IsResolved;
    }

    public ReviewThread Model { get; private set; }

    public IReadOnlyList<ThreadCommentViewModel> Comments { get; private set; }

    public string Id => Model.Id;

    public string CardId => $"thread:{Model.Id}";

    public string Path => Model.Path;

    public string FileName => System.IO.Path.GetFileName(Model.Path);

    public LineSide Side => Model.Side == Contracts.DiffSide.Left ? LineSide.Left : LineSide.Right;

    /// <summary>Where it shows at the head; for an outdated thread, where it was written.</summary>
    public int Line => Model.Line > 0 ? Model.Line : Model.OriginalLine;

    public bool IsResolved => Model.IsResolved;

    public bool IsOutdated => Model.IsOutdated;

    /// <summary>Part of the viewer's pending review: a draft only they can see until the review is submitted.</summary>
    public bool IsPendingOnly => Model.Comments.Count > 0 && Model.Comments.All(c => c.IsPending);

    /// <summary>Unresolved and visible to others (a pending draft isn't a conversation yet).</summary>
    public bool IsOpen => !Model.IsResolved && !IsPendingOnly;

    public bool CanResolve => Model.CanResolve && !Model.IsResolved;

    public bool CanUnresolve => Model.CanUnresolve && Model.IsResolved;

    public bool CanReply => Model.CanReply;

    public string StatusLabel => IsPendingOnly ? "Pending" : (IsResolved, IsOutdated) switch
    {
        (true, true) => "Resolved · outdated",
        (true, false) => "Resolved",
        (false, true) => "Outdated",
        _ => "",
    };

    public string LocationLabel => string.Create(CultureInfo.InvariantCulture, $"{FileName}:{Line}") + (Side == LineSide.Left ? " (before)" : "");

    public string Summary => Comments.Count > 0 ? Excerpt(Comments[0].Body) : "";

    public string? FirstSuggestionBase => Comments.Count > 0 ? Comments[0].SuggestionBase : null;

    public string FirstAuthor => Comments.Count > 0 ? Comments[0].Author : "";

    public string ReplyCountLabel => Comments.Count switch
    {
        <= 1 => "",
        2 => "1 reply",
        var n => string.Create(CultureInfo.InvariantCulture, $"{n - 1} replies"),
    };

    [ObservableProperty]
    public partial bool IsCollapsed { get; set; }

    [ObservableProperty]
    public partial bool IsReplying { get; set; }

    [ObservableProperty]
    public partial string ReplyDraft { get; set; } = "";

    [ObservableProperty]
    public partial bool IsBusy { get; set; }

    [ObservableProperty]
    public partial string? Error { get; set; }

    [ObservableProperty]
    public partial bool IsCurrent { get; set; }

    /// <summary>Where it stands in Feedback, for its card in the diff: "Needs you", "Waiting on the author"…; empty when resolved.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasFeedbackState))]
    public partial string FeedbackStateText { get; set; } = "";

    /// <summary>"looks addressed" when a later commit changed its lines.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasFeedbackHint))]
    public partial string FeedbackHint { get; set; } = "";

    /// <summary>It waits on the viewer (their own pull request): the state reads in the critical colour, and says so.</summary>
    [ObservableProperty]
    public partial bool FeedbackNeedsYou { get; set; }

    public bool HasFeedbackState => FeedbackStateText.Length > 0;

    public bool HasFeedbackHint => FeedbackHint.Length > 0;

    /// <summary>A newer copy from GitHub; the reader's collapse state and reply draft are kept.</summary>
    public void Update(ReviewThread model, DateTimeOffset now, string? suggestionBase)
    {
        bool wasResolved = Model.IsResolved;
        Model = model;
        Comments = [.. model.Comments.Select(c => new ThreadCommentViewModel(c, now, suggestionBase))];
        if (wasResolved != model.IsResolved)
        {
            IsCollapsed = model.IsResolved;
        }

        OnPropertyChanged(string.Empty);
    }

    private static string Excerpt(string body)
    {
        string text = MarkdownText.Plain(string.Join(' ', MarkdownParser.Parse(body).Select(b => b switch
        {
            ParagraphBlock p => p.Text,
            HeadingBlock h => h.Text,
            ListBlock l => string.Join(' ', l.Items),
            QuoteBlock q => q.Text,
            CodeBlock { Language: "suggestion" } => "(suggested change)",
            _ => "",
        }).Where(t => t.Length > 0)));
        return text.Length > 140 ? text[..140] + "…" : text;
    }
}
