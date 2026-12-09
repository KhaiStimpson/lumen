using System.Globalization;
using Lumen.Contracts;

namespace Lumen.App.ViewModels;

public sealed class TimelineItemViewModel(TimelineItem item, DateTimeOffset now)
{
    public TimelineItem Model { get; } = item;

    public string Author => Model.Author;

    public string Initial => Model.Author.Length == 0 ? "?" : Model.Author[..1].ToUpperInvariant();

    public string Body => Model.Body;

    public bool HasBody => Model.Body.Trim().Length > 0;

    public string AgeLabel => InboxItemViewModel.Age(Model.CreatedAt?.ToDateTimeOffset() ?? now, now);

    public bool IsReview => Model.Kind == TimelineItemKind.Review;

    public string ActionLabel => Model.Kind == TimelineItemKind.Comment ? "commented" : Model.Verdict switch
    {
        ReviewVerdict.Approved => "approved",
        ReviewVerdict.ChangesRequested => "requested changes",
        ReviewVerdict.Dismissed => "reviewed (dismissed)",
        _ => "reviewed",
    };

    /// <summary>"approved", "changes" or "" for the verdict pill.</summary>
    public string VerdictKind => !IsReview ? "" : Model.Verdict switch
    {
        ReviewVerdict.Approved => "approved",
        ReviewVerdict.ChangesRequested => "changes",
        _ => "",
    };

    public string CommentCountLabel => Model.ReviewCommentCount switch
    {
        0 => "",
        1 => "1 inline comment",
        var n => string.Create(CultureInfo.InvariantCulture, $"{n} inline comments"),
    };

    public string Url => Model.Url;
}
