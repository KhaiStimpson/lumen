using System.Text.Json.Serialization;

namespace Lumen.GitHub.Internal;

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.SnakeCaseLower)]
[JsonSerializable(typeof(UserDto))]
[JsonSerializable(typeof(PullRequestDto))]
[JsonSerializable(typeof(IssueCommentDto))]
[JsonSerializable(typeof(NewIssueCommentDto))]
[JsonSerializable(typeof(NewReviewCommentDto))]
[JsonSerializable(typeof(PostedCommentDto))]
[JsonSerializable(typeof(ErrorDto))]
internal sealed partial class GitHubJsonContext : JsonSerializerContext;
