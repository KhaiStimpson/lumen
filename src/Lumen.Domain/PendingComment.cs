namespace Lumen.Domain;

public sealed record PendingComment
{
    public required string Id { get; init; }

    public string? ThreadId { get; init; }

    public required string Path { get; init; }

    public DiffSide Side { get; init; }

    public int Line { get; init; }

    public int? StartLine { get; init; }

    public required string Body { get; init; }

    public bool IsReply { get; init; }
}
