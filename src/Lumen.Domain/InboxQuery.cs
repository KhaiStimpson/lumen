namespace Lumen.Domain;

/// <summary>One GitHub search, e.g. <c>is:open is:pr review-requested:@me</c>.</summary>
public sealed record InboxQuery(string Id, string Search);
