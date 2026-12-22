using System.Net;
using System.Text.Json.Nodes;
using Lumen.Domain;

namespace Lumen.GitHub;

public sealed partial class GitHubRestClient
{
    private const string DetailsQuery = """
        query($owner: String!, $name: String!, $number: Int!) {
          viewer { login }
          rateLimit { remaining resetAt }
          repository(owner: $owner, name: $name) {
            pullRequest(number: $number) {
              id title body url state isDraft merged createdAt mergeable mergeStateStatus
              baseRefName headRefName headRefOid
              author { __typename login }
              labels(first: 30) { nodes { name color } }
              reviewRequests(first: 30) {
                nodes { requestedReviewer { __typename ... on User { login } ... on Bot { login } ... on Mannequin { login } ... on Team { slug organization { login } } } }
              }
              latestOpinionatedReviews(first: 30) { nodes { author { __typename login } state commit { oid } } }
              timelineItems(last: 100, itemTypes: [ISSUE_COMMENT, PULL_REQUEST_REVIEW]) {
                nodes {
                  __typename
                  ... on IssueComment { id author { __typename login } body createdAt url }
                  ... on PullRequestReview { id author { __typename login } body state createdAt submittedAt url commit { oid } comments { totalCount } }
                }
              }
              commits(last: 100) {
                nodes { commit { oid messageHeadline message authoredDate author { name user { login } } } }
              }
              head: commits(last: 1) {
                nodes {
                  commit {
                    statusCheckRollup {
                      contexts(first: 100) {
                        pageInfo { hasNextPage endCursor }
                        nodes {
                          __typename
                          ... on CheckRun { name status conclusion startedAt completedAt detailsUrl }
                          ... on StatusContext { context state targetUrl createdAt description }
                        }
                      }
                    }
                  }
                }
              }
            }
          }
        }
        """;

    public async Task<PullRequestDetails> GetPullRequestDetailsAsync(PullRequestKey key, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(key);
        JsonObject data = await GraphQlAsync(DetailsQuery, PullRequestVariables(key), cancellationToken).ConfigureAwait(false);
        JsonObject pr = data["repository"]?["pullRequest"] as JsonObject
            ?? throw new GitHubApiException(HttpStatusCode.NotFound, $"GitHub GraphQL: pull request {key} was not found.");
        Remember(key, Str(pr["id"]));

        string viewer = Str(data["viewer"]?["login"]);
        string author = Login(pr["author"]);
        List<TimelineItem> timeline = Nodes(pr["timelineItems"])
            .Select(ToTimelineItem)
            .OfType<TimelineItem>()
            .Where(t => t.Kind == TimelineItemKind.Comment || t.Verdict != ReviewVerdict.Pending)
            .OrderBy(t => t.CreatedAt)
            .ToList();

        List<PullRequestReviewer> reviewers = new();
        foreach (JsonObject node in Nodes(pr["latestOpinionatedReviews"]))
        {
            reviewers.Add(new PullRequestReviewer(Login(node["author"]), false, false, Verdict(Str(node["state"])), Str(node["commit"]?["oid"])));
        }

        foreach (JsonObject node in Nodes(pr["reviewRequests"]))
        {
            JsonNode? reviewer = node["requestedReviewer"];
            bool isTeam = Str(reviewer?["__typename"]) == "Team";
            string login = isTeam ? $"{Str(reviewer?["organization"]?["login"])}/{Str(reviewer?["slug"])}" : Str(reviewer?["login"]);
            if (login.Length == 0)
            {
                continue;
            }

            int existing = reviewers.FindIndex(r => r.Login.Equals(login, StringComparison.OrdinalIgnoreCase));
            if (existing >= 0)
            {
                reviewers[existing] = reviewers[existing] with { IsRequested = true };
            }
            else
            {
                reviewers.Add(new PullRequestReviewer(login, isTeam, true, null));
            }
        }

        // People who only commented still reviewed; show them after the verdicts.
        foreach (TimelineItem review in timeline.Where(t => t.Kind == TimelineItemKind.Review && t.Verdict == ReviewVerdict.Commented))
        {
            if (!review.Author.Equals(author, StringComparison.OrdinalIgnoreCase)
                && !reviewers.Any(r => r.Login.Equals(review.Author, StringComparison.OrdinalIgnoreCase)))
            {
                reviewers.Add(new PullRequestReviewer(review.Author, false, false, ReviewVerdict.Commented, review.CommitSha));
            }
        }

        string? viewerReviewed = timeline
            .Where(t => t.Kind == TimelineItemKind.Review && t.Author.Equals(viewer, StringComparison.OrdinalIgnoreCase) && t.CommitSha is { Length: > 0 })
            .Select(t => t.CommitSha)
            .LastOrDefault();

        return new PullRequestDetails
        {
            Key = key,
            Title = Str(pr["title"]),
            Author = author,
            Body = Str(pr["body"]),
            State = Bool(pr["merged"]) ? "merged" : Str(pr["state"]).ToLowerInvariant(),
            IsDraft = Bool(pr["isDraft"]),
            BaseRef = Str(pr["baseRefName"]),
            HeadRef = Str(pr["headRefName"]),
            HeadSha = Str(pr["headRefOid"]),
            Url = Str(pr["url"]),
            CreatedAt = Time(pr["createdAt"]) ?? default,
            Mergeability = Str(pr["mergeable"]) switch
            {
                "MERGEABLE" => Mergeability.Mergeable,
                "CONFLICTING" => Mergeability.Conflicting,
                _ => Mergeability.Unknown,
            },
            MergeState = Str(pr["mergeStateStatus"]),
            Labels = [.. Nodes(pr["labels"]).Select(n => new PullRequestLabel(Str(n["name"]), Str(n["color"])))],
            Reviewers = reviewers,
            Timeline = timeline,
            Commits = [.. Nodes(pr["commits"]).Select(n => n["commit"]).OfType<JsonObject>().Select(c => new CommitInfo(
                Str(c["oid"]),
                Str(c["messageHeadline"]),
                Str(c["message"]),
                Login(c["author"]?["user"]) is { Length: > 0 } user && user != DeletedUser ? user : Str(c["author"]?["name"]),
                Time(c["authoredDate"]) ?? default))],
            Checks = await ChecksAsync(key, pr, cancellationToken).ConfigureAwait(false),
            ViewerLogin = viewer,
            ViewerLastReviewedSha = viewerReviewed,
        };
    }

    private const string ChecksQuery = """
        query($owner: String!, $name: String!, $number: Int!, $after: String) {
          repository(owner: $owner, name: $name) {
            pullRequest(number: $number) {
              head: commits(last: 1) {
                nodes {
                  commit {
                    statusCheckRollup {
                      contexts(first: 100, after: $after) {
                        pageInfo { hasNextPage endCursor }
                        nodes {
                          __typename
                          ... on CheckRun { name status conclusion startedAt completedAt detailsUrl }
                          ... on StatusContext { context state targetUrl createdAt description }
                        }
                      }
                    }
                  }
                }
              }
            }
          }
        }
        """;

    /// <summary>The checks that came with the details, and any further pages of them.</summary>
    private async Task<List<CheckRunInfo>> ChecksAsync(PullRequestKey key, JsonNode? pullRequest, CancellationToken cancellationToken)
    {
        List<CheckRunInfo> checks = [];
        while (true)
        {
            JsonNode? contexts = pullRequest?["head"]?["nodes"]?[0]?["commit"]?["statusCheckRollup"]?["contexts"];
            checks.AddRange(Nodes(contexts).Select(ToCheck));
            if (NextCursor(contexts?["pageInfo"]) is not { } after)
            {
                return checks;
            }

            JsonObject variables = PullRequestVariables(key);
            variables["after"] = after;
            JsonObject data = await GraphQlAsync(ChecksQuery, variables, cancellationToken).ConfigureAwait(false);
            pullRequest = data["repository"]?["pullRequest"];
        }
    }

    private static TimelineItem? ToTimelineItem(JsonObject node)
    {
        string type = Str(node["__typename"]);
        if (type == "IssueComment")
        {
            return new TimelineItem
            {
                Id = Str(node["id"]),
                Kind = TimelineItemKind.Comment,
                Author = Login(node["author"]),
                Body = Str(node["body"]),
                CreatedAt = Time(node["createdAt"]) ?? default,
                Url = Str(node["url"]),
            };
        }

        if (type == "PullRequestReview")
        {
            return new TimelineItem
            {
                Id = Str(node["id"]),
                Kind = TimelineItemKind.Review,
                Author = Login(node["author"]),
                Body = Str(node["body"]),
                CreatedAt = Time(node["submittedAt"]) ?? Time(node["createdAt"]) ?? default,
                Url = Str(node["url"]),
                Verdict = Verdict(Str(node["state"])),
                ReviewCommentCount = Int(node["comments"]?["totalCount"]),
                CommitSha = Str(node["commit"]?["oid"]) is { Length: > 0 } sha ? sha : null,
            };
        }

        return null;
    }

    private static CheckRunInfo ToCheck(JsonObject node)
    {
        if (Str(node["__typename"]) == "StatusContext")
        {
            string state = Str(node["state"]);
            return new CheckRunInfo(
                Str(node["context"]),
                state switch
                {
                    "SUCCESS" => CheckState.Success,
                    "FAILURE" or "ERROR" => CheckState.Failure,
                    _ => CheckState.Pending,
                },
                Str(node["description"]) is { Length: > 0 } description ? description : state,
                Time(node["createdAt"]),
                null,
                Str(node["targetUrl"]),
                IsStatus: true);
        }

        string status = Str(node["status"]);
        string conclusion = Str(node["conclusion"]);
        CheckState checkState = status != "COMPLETED" ? CheckState.Pending : conclusion switch
        {
            "SUCCESS" => CheckState.Success,
            "NEUTRAL" => CheckState.Neutral,
            "SKIPPED" => CheckState.Skipped,
            "CANCELLED" or "STALE" => CheckState.Cancelled,
            _ => CheckState.Failure,
        };
        return new CheckRunInfo(
            Str(node["name"]),
            checkState,
            status != "COMPLETED" ? status : conclusion,
            Time(node["startedAt"]),
            Time(node["completedAt"]),
            Str(node["detailsUrl"]),
            IsStatus: false);
    }

    private static ReviewVerdict Verdict(string state) => state switch
    {
        "APPROVED" => ReviewVerdict.Approved,
        "CHANGES_REQUESTED" => ReviewVerdict.ChangesRequested,
        "DISMISSED" => ReviewVerdict.Dismissed,
        "PENDING" => ReviewVerdict.Pending,
        _ => ReviewVerdict.Commented,
    };
}
