namespace Lumen.App.Services;

/// <summary>
/// Finds, downloads and applies new versions of the app (docs/updates.md). Releases come from the repository's GitHub
/// releases; nothing else is contacted.
/// </summary>
public interface IUpdateService
{
    /// <summary>
    /// False when this copy can't update itself: a development build, capture mode, or a fixture replay. The Updates
    /// settings then say why instead of offering to check.
    /// </summary>
    bool CanUpdate { get; }

    /// <summary>This copy's version, e.g. "0.3.0"; null when unknown.</summary>
    string? CurrentVersion { get; }

    /// <summary>The newest release this copy can move to, or null when it is up to date.</summary>
    Task<string?> CheckAsync(bool includePrereleases, CancellationToken cancellationToken);

    /// <summary>Downloads the release <see cref="CheckAsync"/> last found. Progress is 0–100.</summary>
    Task DownloadAsync(Action<int> progress, CancellationToken cancellationToken);

    /// <summary>Quits, swaps in the downloaded version and starts it again.</summary>
    void ApplyAndRestart();
}

/// <summary>For builds that can't update themselves (see <see cref="IUpdateService.CanUpdate"/>).</summary>
public sealed class NoUpdateService(string? version = null) : IUpdateService
{
    public bool CanUpdate => false;

    public string? CurrentVersion => version;

    public Task<string?> CheckAsync(bool includePrereleases, CancellationToken cancellationToken) => Task.FromResult<string?>(null);

    public Task DownloadAsync(Action<int> progress, CancellationToken cancellationToken) => Task.CompletedTask;

    public void ApplyAndRestart()
    {
    }
}
