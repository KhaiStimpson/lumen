namespace Lumen.Domain;

/// <summary>Supplies a GitHub token. Today: <c>gh auth token</c>. Later: OAuth Device Flow.</summary>
public interface IGitHubTokenSource
{
    Task<string> GetTokenAsync(CancellationToken cancellationToken);

    /// <summary>Forget rejected credentials so the next user-requested operation can pick up a fresh login.</summary>
    Task InvalidateAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
