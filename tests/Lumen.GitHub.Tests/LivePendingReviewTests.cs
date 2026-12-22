using Lumen.Domain;

namespace Lumen.GitHub.Tests;

/// <summary>
/// Creates and deletes a pending review on a scratch pull request (opt in: <c>LUMEN_LIVE_PENDING_PR=owner/repo#n</c>,
/// with <c>gh auth login</c> or <c>LUMEN_GITHUB_TOKEN</c>). Never submits: a pending review is visible only to its
/// author, and it is deleted before the test ends. Run only with the repository owner's go-ahead.
/// </summary>
public sealed class LivePendingReviewTests
{
    [Fact]
    public async Task StartAddReadAndDeleteAPendingReview()
    {
        if (!PullRequestKey.TryParse(Environment.GetEnvironmentVariable("LUMEN_LIVE_PENDING_PR"), out PullRequestKey? key))
        {
            Assert.Skip("Needs the network: set LUMEN_LIVE_PENDING_PR.");
        }

        using HttpClient http = new();
        using GhCliTokenSource tokens = new();
        GitHubRestClient client = new(http, tokens, TimeProvider.System);
        PullRequestInfo info = await client.GetPullRequestAsync(key, CancellationToken.None);
        ReviewThreadsResult before = await client.GetReviewThreadsAsync(key, CancellationToken.None);
        Assert.Null(before.PendingReview);

        string reviewId = await client.StartPendingReviewAsync(key, info.HeadSha, CancellationToken.None);
        try
        {
            ReviewThreadsResult during = await client.GetReviewThreadsAsync(key, CancellationToken.None);
            Assert.Equal(reviewId, during.PendingReview?.Id);

            PullRequestDetails details = await client.GetPullRequestDetailsAsync(key, CancellationToken.None);
            Assert.Equal(info.HeadSha, details.HeadSha);
        }
        finally
        {
            await client.DeletePendingReviewAsync(reviewId, CancellationToken.None);
        }

        ReviewThreadsResult after = await client.GetReviewThreadsAsync(key, CancellationToken.None);
        Assert.Null(after.PendingReview);
    }
}
