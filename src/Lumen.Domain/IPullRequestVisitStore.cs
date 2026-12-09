namespace Lumen.Domain;

public interface IPullRequestVisitStore
{
    Task RecordOpenedAsync(ReviewTarget target, string headSha, DateTimeOffset at, CancellationToken cancellationToken);

    Task RecordReviewedAsync(ReviewTarget target, string headSha, DateTimeOffset at, CancellationToken cancellationToken);

    Task<PullRequestVisit?> GetVisitAsync(ReviewTarget target, CancellationToken cancellationToken);

    /// <summary>Every recorded visit, keyed by <see cref="ReviewTarget.Key"/>.</summary>
    Task<IReadOnlyDictionary<string, PullRequestVisit>> GetVisitsAsync(CancellationToken cancellationToken);
}
