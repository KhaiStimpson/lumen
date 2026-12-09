namespace Lumen.Domain;

/// <summary>What GitHub last reported about the viewer's request budget.</summary>
public sealed record GitHubRateLimit(int Remaining, DateTimeOffset ResetAt);
