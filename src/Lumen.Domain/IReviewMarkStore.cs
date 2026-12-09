namespace Lumen.Domain;

public interface IReviewMarkStore
{
    Task<IReadOnlyList<ReviewMark>> GetMarksAsync(ReviewTarget target, CancellationToken cancellationToken);

    Task SetMarkAsync(ReviewTarget target, ReviewMark mark, CancellationToken cancellationToken);

    Task RemoveMarkAsync(ReviewTarget target, string unit, CancellationToken cancellationToken);
}
