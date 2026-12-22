using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using Lumen.Domain;
using Lumen.GitHub.Internal;

namespace Lumen.GitHub;

/// <summary>Minimal GitHub REST v3 client over <see cref="HttpClient"/>.</summary>
public sealed partial class GitHubRestClient : IGitHubClient
{
    public static readonly Uri DefaultBaseAddress = new("https://api.github.com/");

    private const string ApiVersion = "2022-11-28";
    private const string DeletedUser = "ghost";

    private static readonly MediaTypeWithQualityHeaderValue AcceptHeader = new("application/vnd.github+json");
    private static readonly ProductInfoHeaderValue UserAgentHeader = new("SagaroReview", null);

    private readonly HttpClient _http;
    private readonly IGitHubTokenSource _tokenSource;
    private readonly TimeProvider _time;

    public GitHubRestClient(HttpClient httpClient, IGitHubTokenSource tokenSource, TimeProvider time)
    {
        ArgumentNullException.ThrowIfNull(httpClient);
        ArgumentNullException.ThrowIfNull(tokenSource);
        ArgumentNullException.ThrowIfNull(time);

        _time = time;
        _http = httpClient;
        _http.BaseAddress ??= DefaultBaseAddress;
        _tokenSource = tokenSource;
    }

    public async Task<string> GetViewerLoginAsync(CancellationToken cancellationToken)
    {
        UserDto user = await GetAsync(new Uri("user", UriKind.Relative), GitHubJsonContext.Default.UserDto, cancellationToken)
            .ConfigureAwait(false);
        return user.Login;
    }

    public async Task<PullRequestInfo> GetPullRequestAsync(PullRequestKey key, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(key);

        PullRequestDto pr = await GetAsync(PullRequestUri(key, string.Empty), GitHubJsonContext.Default.PullRequestDto, cancellationToken)
            .ConfigureAwait(false);

        PullRequestMetadata metadata = new(
            pr.Title,
            pr.User?.Login ?? DeletedUser,
            pr.Merged == true ? "merged" : pr.State,
            pr.Draft == true,
            pr.Base.Ref,
            pr.Head.Ref,
            pr.HtmlUrl,
            pr.Body,
            pr.UpdatedAt);

        return new PullRequestInfo(key, metadata, pr.Base.Sha, pr.Head.Sha);
    }

    public async Task<PostedComment> PostReviewCommentAsync(NewReviewComment comment, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(comment);

        NewReviewCommentDto payload = new(
            comment.Body,
            comment.CommitSha,
            comment.Path,
            comment.Line,
            SideName(comment.Side),
            comment.StartLine,
            comment.StartLine is null ? null : SideName(comment.StartSide ?? comment.Side));
        using HttpRequestMessage request = new(HttpMethod.Post, PullRequestUri(comment.Key, "/comments"))
        {
            Content = new StringContent(
                JsonSerializer.Serialize(payload, GitHubJsonContext.Default.NewReviewCommentDto),
                Encoding.UTF8,
                "application/json"),
        };
        HttpResponseMessage response;
        try
        {
            response = await SendAsync(request, cancellationToken).ConfigureAwait(false);
        }
        catch (GitHubApiException ex) when (ex.StatusCode == HttpStatusCode.UnprocessableEntity
            && (ex.GitHubMessage ?? ex.Message).Contains("pending", StringComparison.OrdinalIgnoreCase))
        {
            throw new PendingReviewExistsException(ex.GitHubMessage ?? ex.Message, ex);
        }

        using HttpResponseMessage _ = response;
        PostedCommentDto posted = await ReadAsync(response, GitHubJsonContext.Default.PostedCommentDto, cancellationToken)
            .ConfigureAwait(false);

        return new PostedComment(posted.Id, posted.HtmlUrl);
    }

    public async Task<IReadOnlySet<string>> GetViewedFilesAsync(PullRequestKey key, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(key);

        HashSet<string> viewed = new(StringComparer.Ordinal);
        string? after = null;
        do
        {
            PullRequestNode pullRequest = await GetPullRequestNodeAsync(key, PullRequestFilesQuery, after, cancellationToken).ConfigureAwait(false);
            FileConnection files = pullRequest.Files ?? throw new GitHubApiException("GitHub returned no files for the pull request.");
            viewed.UnionWith(files.Nodes.Where(f => f.ViewerViewedState == "VIEWED").Select(f => f.Path));
            after = files.PageInfo.HasNextPage ? files.PageInfo.EndCursor : null;
        }
        while (after is not null);

        return viewed;
    }

    public async Task SetFileViewedAsync(PullRequestKey key, string path, bool viewed, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(key);
        ArgumentException.ThrowIfNullOrEmpty(path);

        PullRequestNode pullRequest = await GetPullRequestNodeAsync(key, PullRequestIdQuery, null, cancellationToken).ConfigureAwait(false);
        string mutation = viewed ? MarkFileAsViewedMutation : UnmarkFileAsViewedMutation;
        await GraphQlAsync(
            new GraphQlRequest<FileViewedVariables>(mutation, new FileViewedVariables(pullRequest.Id, path)),
            GitHubGraphQlJsonContext.Default.GraphQlRequestFileViewedVariables,
            GitHubGraphQlJsonContext.Default.GraphQlResponseJsonElement,
            cancellationToken).ConfigureAwait(false);
    }

    private const string PullRequestIdQuery = """
        query($owner: String!, $name: String!, $number: Int!) {
          repository(owner: $owner, name: $name) { pullRequest(number: $number) { id } }
        }
        """;

    private const string PullRequestFilesQuery = """
        query($owner: String!, $name: String!, $number: Int!, $after: String) {
          repository(owner: $owner, name: $name) {
            pullRequest(number: $number) {
              id
              files(first: 100, after: $after) {
                nodes { path viewerViewedState }
                pageInfo { hasNextPage endCursor }
              }
            }
          }
        }
        """;

    private const string MarkFileAsViewedMutation = """
        mutation($pullRequestId: ID!, $path: String!) {
          markFileAsViewed(input: { pullRequestId: $pullRequestId, path: $path }) { clientMutationId }
        }
        """;

    private const string UnmarkFileAsViewedMutation = """
        mutation($pullRequestId: ID!, $path: String!) {
          unmarkFileAsViewed(input: { pullRequestId: $pullRequestId, path: $path }) { clientMutationId }
        }
        """;

    private async Task<PullRequestNode> GetPullRequestNodeAsync(PullRequestKey key, string query, string? after, CancellationToken cancellationToken)
    {
        RepositoryData data = await GraphQlAsync(
            new GraphQlRequest<PullRequestFilesVariables>(
                query,
                new PullRequestFilesVariables(key.Repository.Owner, key.Repository.Name, key.Number, after)),
            GitHubGraphQlJsonContext.Default.GraphQlRequestPullRequestFilesVariables,
            GitHubGraphQlJsonContext.Default.GraphQlResponseRepositoryData,
            cancellationToken).ConfigureAwait(false);
        return data.Repository?.PullRequest
            ?? throw new GitHubApiException(HttpStatusCode.NotFound, $"GitHub GraphQL: pull request {key} was not found.");
    }

    /// <summary>GraphQL reports most failures as 200 with an <c>errors</c> array, so those become exceptions here.</summary>
    private async Task<TData> GraphQlAsync<TVariables, TData>(
        GraphQlRequest<TVariables> body,
        JsonTypeInfo<GraphQlRequest<TVariables>> requestType,
        JsonTypeInfo<GraphQlResponse<TData>> responseType,
        CancellationToken cancellationToken)
    {
        using HttpRequestMessage request = new(HttpMethod.Post, new Uri("graphql", UriKind.Relative))
        {
            Content = new StringContent(JsonSerializer.Serialize(body, requestType), Encoding.UTF8, "application/json"),
        };
        using HttpResponseMessage response = await SendAsync(request, cancellationToken).ConfigureAwait(false);
        GraphQlResponse<TData> result = await ReadAsync(response, responseType, cancellationToken).ConfigureAwait(false);
        if (result.Errors is { Count: > 0 } errors)
        {
            string message = string.Join("; ", errors.Select(e => e.Message));
            throw new GitHubApiException(response.StatusCode, $"GitHub GraphQL request failed: {message}", message);
        }

        return result.Data ?? throw new GitHubApiException(response.StatusCode, "GitHub GraphQL returned no data.");
    }

    private static Uri PullRequestUri(PullRequestKey key, string suffix) =>
        new(
            string.Create(
                CultureInfo.InvariantCulture,
                $"repos/{Uri.EscapeDataString(key.Repository.Owner)}/{Uri.EscapeDataString(key.Repository.Name)}/pulls/{key.Number}{suffix}"),
            UriKind.Relative);

    private async Task<T> GetAsync<T>(Uri uri, JsonTypeInfo<T> typeInfo, CancellationToken cancellationToken)
    {
        using HttpRequestMessage request = new(HttpMethod.Get, uri);
        using HttpResponseMessage response = await SendAsync(request, cancellationToken).ConfigureAwait(false);
        return await ReadAsync(response, typeInfo, cancellationToken).ConfigureAwait(false);
    }

    private async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        string token = await _tokenSource.GetTokenAsync(cancellationToken).ConfigureAwait(false);

        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        request.Headers.Accept.Add(AcceptHeader);
        request.Headers.UserAgent.Add(UserAgentHeader);
        request.Headers.Add("X-GitHub-Api-Version", ApiVersion);

        HttpResponseMessage response;
        try
        {
            response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
        }
        catch (TaskCanceledException ex) when (!cancellationToken.IsCancellationRequested)
        {
            // HttpClient reports its own timeout as a cancellation, which callers would take for the user's.
            throw new HttpRequestException("GitHub took too long to answer.", ex);
        }

        TrackRateLimit(response);
        if (response.IsSuccessStatusCode)
        {
            return response;
        }

        using (response)
        {
            if (response.StatusCode == HttpStatusCode.Unauthorized)
            {
                await _tokenSource.InvalidateAsync(cancellationToken).ConfigureAwait(false);
            }

            throw await CreateExceptionAsync(request, response, cancellationToken).ConfigureAwait(false);
        }
    }

    private static async Task<T> ReadAsync<T>(HttpResponseMessage response, JsonTypeInfo<T> typeInfo, CancellationToken cancellationToken)
    {
        Stream stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        await using (stream.ConfigureAwait(false))
        {
            return await JsonSerializer.DeserializeAsync(stream, typeInfo, cancellationToken).ConfigureAwait(false)
                ?? throw new GitHubApiException(response.StatusCode, "GitHub returned an empty response body.");
        }
    }

    private static async Task<GitHubApiException> CreateExceptionAsync(
        HttpRequestMessage request,
        HttpResponseMessage response,
        CancellationToken cancellationToken)
    {
        string? gitHubMessage = null;
        try
        {
            string body = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            if (body.Length > 0)
            {
                gitHubMessage = JsonSerializer.Deserialize(body, GitHubJsonContext.Default.ErrorDto)?.Message;
            }
        }
        catch (JsonException)
        {
            // Non-JSON error body (e.g. a proxy page); the status code is enough.
        }

        string summary = string.Create(
            CultureInfo.InvariantCulture,
            $"GitHub API {request.Method} {request.RequestUri} failed with {(int)response.StatusCode} ({response.ReasonPhrase})");
        if (!string.IsNullOrWhiteSpace(gitHubMessage))
        {
            summary += $": {gitHubMessage}";
        }

        if (response.StatusCode == HttpStatusCode.Unauthorized)
        {
            summary += ". Your GitHub token is missing or expired; run `gh auth login` and try again.";
        }

        return new GitHubApiException(response.StatusCode, summary, gitHubMessage);
    }

    private static Uri? FindNextLink(HttpResponseMessage response)
    {
        if (!response.Headers.TryGetValues("Link", out IEnumerable<string>? values))
        {
            return null;
        }

        foreach (string link in values.SelectMany(v => v.Split(',')))
        {
            string[] parts = link.Split(';');
            string target = parts[0].Trim();
            if (target.Length < 2 || target[0] != '<' || target[^1] != '>')
            {
                continue;
            }

            bool isNext = parts.Skip(1).Any(p =>
                p.Replace(" ", string.Empty, StringComparison.Ordinal)
                    .Equals("rel=\"next\"", StringComparison.OrdinalIgnoreCase));
            if (isNext && Uri.TryCreate(target[1..^1], UriKind.Absolute, out Uri? uri))
            {
                return uri;
            }
        }

        return null;
    }
}
