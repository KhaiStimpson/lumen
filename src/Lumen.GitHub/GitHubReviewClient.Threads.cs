using System.Net;
using System.Text.Json.Nodes;
using Lumen.Domain;

namespace Lumen.GitHub;

public sealed partial class GitHubRestClient
{
    private const string ThreadsQuery = """
        query($owner: String!, $name: String!, $number: Int!, $after: String) {
          viewer { login }
          repository(owner: $owner, name: $name) {
            pullRequest(number: $number) {
              id
              reviews(states: [PENDING], first: 5) {
                nodes {
                  id body viewerDidAuthor
                  comments(first: 100) { nodes { id body path line startLine originalLine originalStartLine replyTo { id } } }
                }
              }
              reviewThreads(first: 100, after: $after) {
                pageInfo { hasNextPage endCursor }
                nodes {
                  id path diffSide line startLine originalLine originalStartLine isResolved isOutdated
                  viewerCanReply viewerCanResolve viewerCanUnresolve
                  comments(first: 100) {
                    nodes { id databaseId author { __typename login } body createdAt url diffHunk originalCommit { oid } pullRequestReview { id state } }
                  }
                }
              }
            }
          }
        }
        """;

    public async Task<ReviewThreadsResult> GetReviewThreadsAsync(PullRequestKey key, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(key);

        List<ReviewThread> threads = new();
        JsonObject? pendingNode = null;
        string? after = null;
        do
        {
            JsonObject variables = PullRequestVariables(key);
            if (after is not null)
            {
                variables["after"] = after;
            }

            JsonObject data = await GraphQlAsync(ThreadsQuery, variables, cancellationToken).ConfigureAwait(false);
            JsonObject pr = data["repository"]?["pullRequest"] as JsonObject
                ?? throw new GitHubApiException(HttpStatusCode.NotFound, $"GitHub GraphQL: pull request {key} was not found.");
            Remember(key, Str(pr["id"]));
            pendingNode ??= Nodes(pr["reviews"]).FirstOrDefault(r => Bool(r["viewerDidAuthor"]));
            threads.AddRange(Nodes(pr["reviewThreads"]).Select(ToThread));

            JsonNode? page = pr["reviewThreads"]?["pageInfo"];
            after = NextCursor(page);
        }
        while (after is not null);

        PendingReview? pending = null;
        if (pendingNode is not null)
        {
            string reviewId = Str(pendingNode["id"]);
            List<PendingComment> comments = new();
            foreach (JsonObject comment in Nodes(pendingNode["comments"]))
            {
                string id = Str(comment["id"]);
                ReviewThread? thread = threads.FirstOrDefault(t => t.Comments.Any(c => c.Id == id));
                comments.Add(new PendingComment
                {
                    Id = id,
                    ThreadId = thread?.Id,
                    Path = Str(comment["path"]),
                    Side = thread?.Side ?? DiffSide.Right,
                    Line = IntOrNull(comment["line"]) ?? IntOrNull(comment["originalLine"]) ?? thread?.Line ?? 0,
                    StartLine = IntOrNull(comment["startLine"]) ?? IntOrNull(comment["originalStartLine"]),
                    Body = Str(comment["body"]),
                    IsReply = comment["replyTo"] is JsonObject,
                });
            }

            pending = new PendingReview { Id = reviewId, Body = Str(pendingNode["body"]), Comments = comments };
        }

        return new ReviewThreadsResult(threads, pending);
    }

    private static ReviewThread ToThread(JsonObject node)
    {
        List<ThreadComment> comments = Nodes(node["comments"]).Select(c => new ThreadComment
        {
            Id = Str(c["id"]),
            DatabaseId = c["databaseId"] is JsonValue v && v.TryGetValue<long>(out long databaseId) ? databaseId : 0,
            Author = Login(c["author"]),
            Body = Str(c["body"]),
            CreatedAt = Time(c["createdAt"]) ?? default,
            Url = Str(c["url"]),
            ReviewId = Str(c["pullRequestReview"]?["id"]) is { Length: > 0 } review ? review : null,
            IsPending = Str(c["pullRequestReview"]?["state"]) == "PENDING",
        }).ToList();
        JsonObject? first = Nodes(node["comments"]).FirstOrDefault();

        return new ReviewThread
        {
            Id = Str(node["id"]),
            Path = Str(node["path"]),
            Side = Str(node["diffSide"]) == "LEFT" ? DiffSide.Left : DiffSide.Right,
            Line = IntOrNull(node["line"]),
            StartLine = IntOrNull(node["startLine"]),
            OriginalLine = IntOrNull(node["originalLine"]),
            OriginalStartLine = IntOrNull(node["originalStartLine"]),
            OriginalCommitSha = first is null ? null : Str(first["originalCommit"]?["oid"]),
            IsResolved = Bool(node["isResolved"]),
            IsOutdated = Bool(node["isOutdated"]),
            CanReply = Bool(node["viewerCanReply"]),
            CanResolve = Bool(node["viewerCanResolve"]),
            CanUnresolve = Bool(node["viewerCanUnresolve"]),
            DiffHunk = first is null ? null : Str(first["diffHunk"]),
            Comments = comments,
        };
    }
}
