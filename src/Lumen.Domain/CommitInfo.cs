namespace Lumen.Domain;

public sealed record CommitInfo(string Sha, string Headline, string Message, string Author, DateTimeOffset AuthoredAt);
