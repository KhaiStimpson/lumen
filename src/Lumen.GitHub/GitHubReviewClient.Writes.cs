using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Lumen.Domain;
using Lumen.GitHub.Internal;

namespace Lumen.GitHub;

public sealed partial class GitHubRestClient
{
    public async Task<TimelineItem> PostIssueCommentAsync(PullRequestKey key, string body, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(key);
        ArgumentException.ThrowIfNullOrWhiteSpace(body);

        Uri uri = new(
            string.Create(
                CultureInfo.InvariantCulture,
                $"repos/{Uri.EscapeDataString(key.Repository.Owner)}/{Uri.EscapeDataString(key.Repository.Name)}/issues/{key.Number}/comments"),
            UriKind.Relative);
        using HttpRequestMessage request = new(HttpMethod.Post, uri)
        {
            Content = new StringContent(
                JsonSerializer.Serialize(new NewIssueCommentDto(body), GitHubJsonContext.Default.NewIssueCommentDto),
                Encoding.UTF8,
                "application/json"),
        };
        using HttpResponseMessage response = await SendAsync(request, cancellationToken).ConfigureAwait(false);
        IssueCommentDto posted = await ReadAsync(response, GitHubJsonContext.Default.IssueCommentDto, cancellationToken).ConfigureAwait(false);
        return new TimelineItem
        {
            Id = posted.NodeId,
            Kind = TimelineItemKind.Comment,
            Author = posted.User?.Login ?? DeletedUser,
            Body = posted.Body,
            CreatedAt = posted.CreatedAt,
            Url = posted.HtmlUrl,
        };
    }

    public async Task<ThreadComment> ReplyToThreadAsync(string threadId, string body, string? pendingReviewId, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrEmpty(threadId);
        ArgumentException.ThrowIfNullOrWhiteSpace(body);

        JsonObject input = new() { ["pullRequestReviewThreadId"] = threadId, ["body"] = body };
        if (pendingReviewId is not null)
        {
            input["pullRequestReviewId"] = pendingReviewId;
        }

        JsonObject data = await GraphQlAsync(
            """
            mutation($input: AddPullRequestReviewThreadReplyInput!) {
              addPullRequestReviewThreadReply(input: $input) {
                comment { id databaseId author { __typename login } body createdAt url pullRequestReview { id state } }
              }
            }
            """,
            new JsonObject { ["input"] = input },
            cancellationToken).ConfigureAwait(false);
        JsonNode comment = data["addPullRequestReviewThreadReply"]?["comment"]
            ?? throw new GitHubApiException("GitHub returned no comment for the reply.");
        return new ThreadComment
        {
            Id = Str(comment["id"]),
            DatabaseId = comment["databaseId"] is JsonValue v && v.TryGetValue<long>(out long id) ? id : 0,
            Author = Login(comment["author"]),
            Body = Str(comment["body"]),
            CreatedAt = Time(comment["createdAt"]) ?? _time.GetUtcNow(),
            Url = Str(comment["url"]),
            ReviewId = Str(comment["pullRequestReview"]?["id"]),
            IsPending = Str(comment["pullRequestReview"]?["state"]) == "PENDING",
        };
    }

    public Task SetThreadResolvedAsync(string threadId, bool resolved, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrEmpty(threadId);
        string mutation = resolved
            ? "mutation($threadId: ID!) { resolveReviewThread(input: { threadId: $threadId }) { thread { id isResolved } } }"
            : "mutation($threadId: ID!) { unresolveReviewThread(input: { threadId: $threadId }) { thread { id isResolved } } }";
        return GraphQlAsync(mutation, new JsonObject { ["threadId"] = threadId }, cancellationToken);
    }

    public async Task RequestReviewersAsync(PullRequestKey key, IReadOnlyList<string> logins, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(key);
        ArgumentNullException.ThrowIfNull(logins);

        JsonArray reviewers = new();
        foreach (string login in logins)
        {
            reviewers.Add(login);
        }

        using HttpRequestMessage request = new(HttpMethod.Post, PullRequestUri(key, "/requested_reviewers"))
        {
            Content = new StringContent(new JsonObject { ["reviewers"] = reviewers }.ToJsonString(), Encoding.UTF8, "application/json"),
        };
        using HttpResponseMessage response = await SendAsync(request, cancellationToken).ConfigureAwait(false);
    }

    public async Task<string> StartPendingReviewAsync(PullRequestKey key, string commitSha, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(key);
        string pullRequestId = await PullRequestIdAsync(key, cancellationToken).ConfigureAwait(false);
        JsonObject data = await GraphQlAsync(
            """
            mutation($pullRequestId: ID!, $commitOID: GitObjectID) {
              addPullRequestReview(input: { pullRequestId: $pullRequestId, commitOID: $commitOID }) { pullRequestReview { id } }
            }
            """,
            new JsonObject { ["pullRequestId"] = pullRequestId, ["commitOID"] = commitSha },
            cancellationToken).ConfigureAwait(false);
        return Str(data["addPullRequestReview"]?["pullRequestReview"]?["id"]) is { Length: > 0 } id
            ? id
            : throw new GitHubApiException("GitHub did not start a review.");
    }

    public async Task<string> AddPendingThreadAsync(string reviewId, NewReviewComment comment, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrEmpty(reviewId);
        ArgumentNullException.ThrowIfNull(comment);

        JsonObject input = new()
        {
            ["pullRequestReviewId"] = reviewId,
            ["path"] = comment.Path,
            ["line"] = comment.Line,
            ["side"] = SideName(comment.Side),
            ["body"] = comment.Body,
        };
        if (comment.StartLine is { } start && start != comment.Line)
        {
            input["startLine"] = start;
            input["startSide"] = SideName(comment.StartSide ?? comment.Side);
        }

        JsonObject data = await GraphQlAsync(
            """
            mutation($input: AddPullRequestReviewThreadInput!) {
              addPullRequestReviewThread(input: $input) { thread { id comments(first: 1) { nodes { id } } } }
            }
            """,
            new JsonObject { ["input"] = input },
            cancellationToken).ConfigureAwait(false);
        return Str(data["addPullRequestReviewThread"]?["thread"]?["comments"]?["nodes"]?[0]?["id"]) is { Length: > 0 } id
            ? id
            : throw new GitHubApiException("GitHub did not add the comment to the review (is the line part of the diff?).");
    }

    public Task UpdatePendingCommentAsync(string commentId, string body, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrEmpty(commentId);
        ArgumentException.ThrowIfNullOrWhiteSpace(body);
        return GraphQlAsync(
            """
            mutation($id: ID!, $body: String!) {
              updatePullRequestReviewComment(input: { pullRequestReviewCommentId: $id, body: $body }) { pullRequestReviewComment { id } }
            }
            """,
            new JsonObject { ["id"] = commentId, ["body"] = body },
            cancellationToken);
    }

    public Task DeletePendingCommentAsync(string commentId, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrEmpty(commentId);
        return GraphQlAsync(
            "mutation($id: ID!) { deletePullRequestReviewComment(input: { id: $id }) { pullRequestReview { id } } }",
            new JsonObject { ["id"] = commentId },
            cancellationToken);
    }

    /// <summary>Discards a pending review and its comments (nothing was ever visible to others).</summary>
    public Task DeletePendingReviewAsync(string reviewId, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrEmpty(reviewId);
        return GraphQlAsync(
            "mutation($id: ID!) { deletePullRequestReview(input: { pullRequestReviewId: $id }) { pullRequestReview { id } } }",
            new JsonObject { ["id"] = reviewId },
            cancellationToken);
    }

    public async Task<SubmittedReview> SubmitReviewAsync(string reviewId, ReviewEvent reviewEvent, string body, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrEmpty(reviewId);
        JsonObject input = new()
        {
            ["pullRequestReviewId"] = reviewId,
            ["event"] = reviewEvent switch
            {
                ReviewEvent.Approve => "APPROVE",
                ReviewEvent.RequestChanges => "REQUEST_CHANGES",
                _ => "COMMENT",
            },
        };
        if (!string.IsNullOrWhiteSpace(body))
        {
            input["body"] = body;
        }

        JsonObject data = await GraphQlAsync(
            """
            mutation($input: SubmitPullRequestReviewInput!) {
              submitPullRequestReview(input: $input) { pullRequestReview { id url } }
            }
            """,
            new JsonObject { ["input"] = input },
            cancellationToken).ConfigureAwait(false);
        JsonNode? review = data["submitPullRequestReview"]?["pullRequestReview"];
        return new SubmittedReview(Str(review?["id"]), Str(review?["url"]));
    }
}
