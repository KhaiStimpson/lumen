namespace Lumen.Engine.Sessions;

/// <summary>Why a review action was refused; becomes an RPC status in the service.</summary>
public sealed class ReviewActionException(ReviewActionError error, string message) : Exception(message)
{
    public ReviewActionError Error { get; } = error;
}
