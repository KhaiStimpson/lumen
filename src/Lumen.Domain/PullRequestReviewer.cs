namespace Lumen.Domain;

public sealed record PullRequestReviewer(string Login, bool IsTeam, bool IsRequested, ReviewVerdict? Verdict, string? ReviewedAtSha = null);
