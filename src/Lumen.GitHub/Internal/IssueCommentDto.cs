namespace Lumen.GitHub.Internal;

internal sealed record IssueCommentDto(long Id, string NodeId, UserDto? User, string Body, DateTimeOffset CreatedAt, string HtmlUrl);
