using System.Text.Json.Serialization;

namespace Lumen.GitHub.Internal;

// GraphQL (camelCase): the only way to read or set a file's "Viewed" checkbox.
[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(GraphQlRequest<PullRequestFilesVariables>))]
[JsonSerializable(typeof(GraphQlRequest<FileViewedVariables>))]
[JsonSerializable(typeof(GraphQlResponse<RepositoryData>))]
[JsonSerializable(typeof(GraphQlResponse<System.Text.Json.JsonElement>))]
internal sealed partial class GitHubGraphQlJsonContext : JsonSerializerContext;
