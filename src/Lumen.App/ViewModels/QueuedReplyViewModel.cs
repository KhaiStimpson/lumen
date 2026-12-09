using System.Globalization;

namespace Lumen.App.ViewModels;

/// <summary>A reply the author queued in their pending review, and whether its thread resolves after it posts.</summary>
public sealed class QueuedReplyViewModel(PendingCommentViewModel comment, bool resolve)
{
    public PendingCommentViewModel Comment { get; } = comment;

    public string LocationLabel => string.Create(CultureInfo.InvariantCulture, $"{Comment.FileName}:{Comment.Line}");

    public string Body => MarkdownText.Plain(Comment.Body);

    public bool ThenResolve { get; } = resolve;
}
