namespace Lumen.Domain;

/// <summary>GitHub refused a single comment because the viewer has a pending review on the pull request.</summary>
public sealed class PendingReviewExistsException : Exception
{
    public PendingReviewExistsException()
        : base("You have a pending review on this pull request.")
    {
    }

    public PendingReviewExistsException(string message)
        : base(message)
    {
    }

    public PendingReviewExistsException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}
