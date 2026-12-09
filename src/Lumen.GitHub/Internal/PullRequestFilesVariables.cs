using System.Text.Json.Serialization;

namespace Lumen.GitHub.Internal;

/// <summary><c>After</c> is left out when null: GraphQL rejects a variable the query does not declare.</summary>
internal sealed record PullRequestFilesVariables(
    string Owner,
    string Name,
    int Number,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? After);
