using Lumen.Domain;

namespace Lumen.Engine.Sessions;

/// <summary>Whether the lines a review thread was written on changed after its commit, and the lines then and now.</summary>
public sealed record ThreadChange(
    string ThreadId,
    bool Changed,
    string? CommitSha,
    string? CommitHeadline,
    IReadOnlyList<DiffLine> Lines,
    bool HistoryRewritten);
