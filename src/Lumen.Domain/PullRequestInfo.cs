namespace Lumen.Domain;

public sealed record PullRequestInfo(
    PullRequestKey Key,
    PullRequestMetadata Metadata,
    string BaseSha,
    string HeadSha);
