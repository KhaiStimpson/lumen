using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Lumen.Domain;

namespace Lumen.GitHub;

/// <summary>
/// The review client's GitHub surface: inbox search, pull request details, review threads, pending reviews.
/// Review data is GraphQL (threads, pending reviews and search have no REST equivalent worth using); comments posted
/// at once and issue comments stay on REST, where they're simpler.
/// </summary>
public sealed partial class GitHubRestClient
{
    private readonly Lock _rateGate = new();
    private readonly Dictionary<PullRequestKey, string> _pullRequestIds = [];
    private GitHubRateLimit? _rateLimit;

    public GitHubRateLimit? RateLimit
    {
        get
        {
            lock (_rateGate)
            {
                return _rateLimit;
            }
        }
    }

    private async Task<string> PullRequestIdAsync(PullRequestKey key, CancellationToken cancellationToken)
    {
        lock (_rateGate)
        {
            if (_pullRequestIds.TryGetValue(key, out string? cached))
            {
                return cached;
            }
        }

        JsonObject node = await PullRequestNodeAsync(key, PullRequestIdQuery, null, cancellationToken).ConfigureAwait(false);
        string id = Str(node["id"]);
        Remember(key, id);
        return id;
    }

    private void Remember(PullRequestKey key, string id)
    {
        if (id.Length == 0)
        {
            return;
        }

        lock (_rateGate)
        {
            _pullRequestIds[key] = id;
        }
    }

    private static JsonObject PullRequestVariables(PullRequestKey key) => new()
    {
        ["owner"] = key.Repository.Owner,
        ["name"] = key.Repository.Name,
        ["number"] = key.Number,
    };

    /// <summary>A GraphQL request whose result is read as a tree; errors become exceptions.</summary>
    private async Task<JsonObject> GraphQlAsync(string query, JsonObject variables, CancellationToken cancellationToken)
    {
        JsonObject body = new() { ["query"] = query, ["variables"] = variables };
        using HttpRequestMessage request = new(HttpMethod.Post, new Uri("graphql", UriKind.Relative))
        {
            Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json"),
        };
        using HttpResponseMessage response = await SendAsync(request, cancellationToken).ConfigureAwait(false);
        string text = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
        JsonNode? root;
        try
        {
            root = JsonNode.Parse(text);
        }
        catch (JsonException ex)
        {
            throw new GitHubApiException("GitHub GraphQL returned something that isn't JSON.", ex);
        }

        if (root?["errors"] is JsonArray { Count: > 0 } errors)
        {
            string message = string.Join("; ", errors.Select(e => Str(e?["message"])));
            if (message.Contains("pending review", StringComparison.OrdinalIgnoreCase) && message.Contains("one", StringComparison.OrdinalIgnoreCase))
            {
                throw new PendingReviewExistsException(message);
            }

            throw new GitHubApiException(response.StatusCode, $"GitHub GraphQL request failed: {message}", message);
        }

        JsonObject data = root?["data"] as JsonObject ?? throw new GitHubApiException(response.StatusCode, "GitHub GraphQL returned no data.");
        if (data["rateLimit"] is JsonObject rate && Time(rate["resetAt"]) is { } reset)
        {
            lock (_rateGate)
            {
                _rateLimit = new GitHubRateLimit(Int(rate["remaining"]), reset);
            }
        }

        return data;
    }

    private void TrackRateLimit(HttpResponseMessage response)
    {
        if (response.Headers.TryGetValues("X-RateLimit-Remaining", out IEnumerable<string>? remaining)
            && int.TryParse(remaining.FirstOrDefault(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int left)
            && response.Headers.TryGetValues("X-RateLimit-Reset", out IEnumerable<string>? reset)
            && long.TryParse(reset.FirstOrDefault(), NumberStyles.Integer, CultureInfo.InvariantCulture, out long epoch))
        {
            lock (_rateGate)
            {
                _rateLimit = new GitHubRateLimit(left, DateTimeOffset.FromUnixTimeSeconds(epoch));
            }
        }
    }

    private static string SideName(DiffSide side) => side == DiffSide.Left ? "LEFT" : "RIGHT";

    private static IEnumerable<JsonObject> Nodes(JsonNode? connection) =>
        (connection is JsonArray array ? array : connection?["nodes"] as JsonArray)?.OfType<JsonObject>() ?? [];

    private static string Str(JsonNode? node) =>
        node is JsonValue value && value.TryGetValue<string>(out string? text) ? text : "";

    // GraphQL names a bot "coderabbitai" where REST and github.com say "coderabbitai[bot]"; use the suffix so the app can tell.
    private static string Login(JsonNode? actor) => Str(actor?["login"]) switch
    {
        { Length: 0 } => DeletedUser,
        var login when Str(actor?["__typename"]) == "Bot" && !login.EndsWith("[bot]", StringComparison.OrdinalIgnoreCase) => login + "[bot]",
        var login => login,
    };

    /// <summary>Where the next page starts, or null on the last one (and when GitHub names no cursor, which would ask forever).</summary>
    private static string? NextCursor(JsonNode? pageInfo) =>
        Bool(pageInfo?["hasNextPage"]) && Str(pageInfo?["endCursor"]) is { Length: > 0 } cursor ? cursor : null;

    private static int Int(JsonNode? node) => IntOrNull(node) ?? 0;

    private static int? IntOrNull(JsonNode? node) =>
        node is JsonValue value && value.TryGetValue<int>(out int number) ? number : null;

    private static bool Bool(JsonNode? node) => node is JsonValue value && value.TryGetValue<bool>(out bool flag) && flag;

    private static DateTimeOffset? Time(JsonNode? node) =>
        DateTimeOffset.TryParse(Str(node), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out DateTimeOffset time) ? time : null;
}
