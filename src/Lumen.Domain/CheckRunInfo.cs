namespace Lumen.Domain;

public sealed record CheckRunInfo(
    string Name,
    CheckState State,
    string Detail,
    DateTimeOffset? StartedAt,
    DateTimeOffset? CompletedAt,
    string Url,
    bool IsStatus);
