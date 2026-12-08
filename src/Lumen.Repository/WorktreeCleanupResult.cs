namespace Lumen.Repository;

/// <summary>What a worktree clean-up removed, and how many worktrees it could not delete (a file held open).</summary>
public sealed record WorktreeCleanupResult(int Removed, long BytesFreed, int Failed);
