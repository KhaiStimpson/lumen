namespace Lumen.GitHub.Tests;

internal sealed class StaticTokenSource(string token) : Lumen.Domain.IGitHubTokenSource
{
    public Task<string> GetTokenAsync(CancellationToken cancellationToken) => Task.FromResult(token);
}
