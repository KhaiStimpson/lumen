namespace Lumen.Domain;

/// <summary>A local clone opened for review: the checkout at base and head, and what the snapshot shows about it.</summary>
public sealed record LocalReview(IPullRequestCheckout Checkout, string BaseRef, string HeadLabel, string Author, bool HasUncommittedChanges);
