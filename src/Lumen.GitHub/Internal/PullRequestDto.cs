namespace Lumen.GitHub.Internal;

internal sealed record PullRequestDto(
    string Title,
    UserDto? User,
    string State,
    bool? Merged,
    bool? Draft,
    BranchDto Base,
    BranchDto Head,
    string HtmlUrl,
    string? Body,
    DateTimeOffset UpdatedAt);
