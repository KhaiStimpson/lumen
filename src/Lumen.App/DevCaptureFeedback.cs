using Lumen.App.ViewModels;

namespace Lumen.App;

/// <summary>
/// Capture steps for Feedback (see <see cref="DevCapture"/>): <c>feedback</c> (switch to it), <c>reviewmode</c> (back to
/// Review), <c>fbgroup:state|reviewer|file</c>, <c>fbnext</c> / <c>fbprev</c> (J / K), <c>fbselect:path:line</c>
/// (select the thread on that file and line), <c>fbfilter:text</c>, <c>fbreply:text</c> (type a reply in the inspector),
/// <c>fbqueue</c> (queue it and resolve), <c>fbqueueonly</c>, <c>sincereview</c> / <c>sincereview:login</c> (the Since
/// review page), <c>fbconversation</c>, <c>fbchecks</c>, <c>fbcomments</c>, <c>fbreviewer:login</c> (the rail's
/// reviewer), <c>fbcard</c> (Review, on the first thread waiting, its card open) and <c>fbpalette</c> (the palette
/// filtered to "feedback").
/// </summary>
internal static class DevCaptureFeedback
{
    public static async Task ApplyAsync(MainWindowViewModel viewModel, string step)
    {
        if (viewModel.PullRequest is not { } pr)
        {
            return;
        }

        switch (step)
        {
            case "feedback":
                pr.Feedback.OpenFeedback(null);
                break;
            case "reviewmode":
                await pr.Feedback.ReturnToReviewAsync(chosen: true).ConfigureAwait(true);
                break;
            case var s when s.StartsWith("fbgroup:", StringComparison.Ordinal)
                            && Enum.TryParse<FeedbackGrouping>(s["fbgroup:".Length..], ignoreCase: true, out FeedbackGrouping grouping):
                pr.Feedback.FeedbackGrouping = grouping;
                break;
            case "fbnext":
                pr.Feedback.MoveFeedback(+1);
                break;
            case "fbprev":
                pr.Feedback.MoveFeedback(-1);
                break;
            case var s when s.StartsWith("fbselect:", StringComparison.Ordinal):
                string[] at = s["fbselect:".Length..].Split(':');
                FeedbackItemViewModel? match = pr.Feedback.FeedbackItems.FirstOrDefault(i => i.FileName == at[0] && (at.Length < 2 || i.Line.ToString(System.Globalization.CultureInfo.InvariantCulture) == at[1]));
                if (match is not null)
                {
                    pr.Feedback.OpenFeedbackAt(match.Thread);
                }

                break;
            case var s when s.StartsWith("fbfilter:", StringComparison.Ordinal):
                pr.Feedback.FeedbackFilterText = s["fbfilter:".Length..].Replace('_', ' ');
                break;
            case var s when s.StartsWith("fbreply:", StringComparison.Ordinal) && pr.Feedback.SelectedFeedback is { } selected:
                string text = s["fbreply:".Length..].Replace('_', ' ').Replace(';', ',');
                selected.Thread.ReplyDraft = selected.Thread.ReplyDraft.StartsWith("Fixed in", StringComparison.Ordinal) ? selected.Thread.ReplyDraft + text : text;
                break;
            case "fbqueue":
                await pr.Feedback.QueueFeedbackReplyAsync(resolve: true).ConfigureAwait(true);
                break;
            case "fbqueueonly":
                await pr.Feedback.QueueFeedbackReplyAsync(resolve: false).ConfigureAwait(true);
                break;
            case "sincereview":
                pr.Feedback.FeedbackPage = FeedbackPage.SinceReview;
                await pr.Feedback.LoadSinceAsync().ConfigureAwait(true);
                break;
            case var s when s.StartsWith("sincereview:", StringComparison.Ordinal):
                pr.Feedback.ShowSinceReview(s["sincereview:".Length..]);
                await pr.Feedback.LoadSinceAsync().ConfigureAwait(true);
                break;
            case "fbcomments":
                pr.Feedback.FeedbackPage = FeedbackPage.Comments;
                break;
            case "fbconversation":
                pr.Feedback.FeedbackPage = FeedbackPage.Conversation;
                break;
            case "fbchecks":
                pr.Feedback.FeedbackPage = FeedbackPage.Checks;
                break;
            case var s when s.StartsWith("fbreviewer:", StringComparison.Ordinal):
                pr.Feedback.ShowReviewerFeedback(pr.Feedback.FeedbackReviewers.FirstOrDefault(r => r.Login == s["fbreviewer:".Length..]));
                break;
            case "fbcard":
                if (pr.Feedback.IsFeedbackMode)
                {
                    await pr.Feedback.ReturnToReviewAsync(chosen: true).ConfigureAwait(true);
                }

                FeedbackItemViewModel? waiting = pr.Feedback.FeedbackItems.FirstOrDefault(i => i.State == FeedbackState.WaitingOnAuthor && !i.IsOutdated && i.LooksAddressed)
                              ?? pr.Feedback.FeedbackItems.FirstOrDefault(i => i.State == FeedbackState.WaitingOnAuthor && !i.IsOutdated);
                if (waiting is not null)
                {
                    await pr.GoToThreadAsync(waiting.Thread).ConfigureAwait(true);
                }

                break;
            case "fbpalette":
                viewModel.Palette.Open();
                viewModel.Palette.Query = "feedback";
                break;
        }
    }
}
