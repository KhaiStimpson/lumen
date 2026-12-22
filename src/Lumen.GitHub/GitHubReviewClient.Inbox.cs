using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using Lumen.Domain;

namespace Lumen.GitHub;

public sealed partial class GitHubRestClient
{
    private const string InboxFields = """
        fragment InboxPullRequest on PullRequest {
          number title url isDraft createdAt updatedAt additions deletions changedFiles headRefOid reviewDecision
          author { __typename login }
          repository { name owner { login } }
          commits(last: 1) { nodes { commit { statusCheckRollup { state } } } }
        }
        """;

    public async Task<InboxSearchResult> SearchInboxAsync(IReadOnlyList<InboxQuery> queries, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(queries);

        StringBuilder query = new("query(");
        query.Append(string.Join(", ", queries.Select((_, i) => string.Create(CultureInfo.InvariantCulture, $"$q{i}: String!"))));
        if (queries.Count == 0)
        {
            query.Clear().Append("query {");
        }
        else
        {
            query.Append(") {");
        }

        query.Append(" viewer { login } rateLimit { remaining resetAt }");
        JsonObject variables = new();
        for (int i = 0; i < queries.Count; i++)
        {
            query.Append(CultureInfo.InvariantCulture, $" s{i}: search(query: $q{i}, type: ISSUE, first: 50) {{ nodes {{ ...InboxPullRequest }} }}");
            variables[string.Create(CultureInfo.InvariantCulture, $"q{i}")] = queries[i].Search;
        }

        query.Append(" }\n").Append(queries.Count == 0 ? "" : InboxFields);
        JsonObject data = await GraphQlAsync(query.ToString(), variables, cancellationToken).ConfigureAwait(false);

        Dictionary<string, IReadOnlyList<InboxItem>> results = new(StringComparer.Ordinal);
        for (int i = 0; i < queries.Count; i++)
        {
            JsonArray nodes = data[string.Create(CultureInfo.InvariantCulture, $"s{i}")]?["nodes"]?.AsArray() ?? [];
            results[queries[i].Id] = [.. nodes.OfType<JsonObject>().Where(n => n["number"] is not null).Select(ToInboxItem)];
        }

        return new InboxSearchResult(Str(data["viewer"]?["login"]), results);
    }

    private static InboxItem ToInboxItem(JsonObject node) => new()
    {
        Key = new PullRequestKey(
            new RepositoryRef(Str(node["repository"]?["owner"]?["login"]), Str(node["repository"]?["name"])),
            Int(node["number"])),
        Title = Str(node["title"]),
        Author = Login(node["author"]),
        CreatedAt = Time(node["createdAt"]) ?? default,
        UpdatedAt = Time(node["updatedAt"]) ?? default,
        Additions = Int(node["additions"]),
        Deletions = Int(node["deletions"]),
        ChangedFiles = Int(node["changedFiles"]),
        IsDraft = Bool(node["isDraft"]),
        Url = Str(node["url"]),
        HeadSha = Str(node["headRefOid"]),
        Review = Str(node["reviewDecision"]) switch
        {
            "APPROVED" => InboxReviewState.Approved,
            "CHANGES_REQUESTED" => InboxReviewState.ChangesRequested,
            "REVIEW_REQUIRED" => InboxReviewState.Awaiting,
            _ => InboxReviewState.None,
        },
        Checks = Str(node["commits"]?["nodes"]?[0]?["commit"]?["statusCheckRollup"]?["state"]) switch
        {
            "SUCCESS" => InboxCheckState.Success,
            "FAILURE" or "ERROR" => InboxCheckState.Failure,
            "PENDING" or "EXPECTED" => InboxCheckState.Pending,
            _ => InboxCheckState.None,
        },
    };
}
