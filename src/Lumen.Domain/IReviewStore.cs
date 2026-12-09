namespace Lumen.Domain;

/// <summary>Small JSON values cached between runs (the last copy of a pull request, for offline opening).</summary>
public interface IReviewStore
{
    Task<string?> GetCacheAsync(string key, CancellationToken cancellationToken);

    Task SetCacheAsync(string key, string value, CancellationToken cancellationToken);
}
