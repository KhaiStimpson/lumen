namespace Lumen.Domain;

/// <summary>Opens local clones read-only.</summary>
public interface ILocalRepositories
{
    /// <summary>Resolves base and head (snapshotting the working tree when asked) without touching the clone's files or index.</summary>
    Task<LocalReview> OpenAsync(LocalBranchTarget target, CancellationToken cancellationToken);

    /// <summary>The clone's default base: origin/HEAD, else main, master or develop.</summary>
    Task<string> DefaultBaseAsync(string clonePath, CancellationToken cancellationToken);
}
