using System.Globalization;

namespace Lumen.App.ViewModels;

/// <summary>Pending comments under one slice (or "Other files"), in reading order.</summary>
public sealed class ReviewDraftGroupViewModel(string title, IReadOnlyList<PendingCommentViewModel> comments)
{
    public string Title { get; } = title;

    public IReadOnlyList<PendingCommentViewModel> Comments { get; } = comments;

    public string CountLabel => Comments.Count.ToString(CultureInfo.InvariantCulture);
}
