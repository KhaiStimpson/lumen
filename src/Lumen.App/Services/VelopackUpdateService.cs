using System.Diagnostics;
using Velopack;
using Velopack.Sources;

namespace Lumen.App.Services;

/// <summary>
/// Updates through Velopack from this repository's GitHub releases (docs/updates.md). The release workflow attaches the
/// packages and the releases.win.json feed to each release; GithubSource reads the newest ten releases.
/// </summary>
public sealed class VelopackUpdateService : IUpdateService
{
    /// <summary>Public releases need no token; GitHub allows 60 anonymous API calls an hour, and the app makes one per check.</summary>
    public const string RepositoryUrl = "https://github.com/KhaiStimpson/lumen";

    private readonly UpdateManager _stable;
    private readonly UpdateManager _prerelease;
    private UpdateManager? _foundBy;
    private UpdateInfo? _found;

    /// <summary>Testing aid: a folder (or URL) holding vpk pack output to update from instead of GitHub.</summary>
    public const string SourceOverrideVariable = "SAGARO_UPDATE_SOURCE";

    private VelopackUpdateService()
    {
        if (Environment.GetEnvironmentVariable(SourceOverrideVariable) is { Length: > 0 } local)
        {
            _stable = _prerelease = new UpdateManager(local);
            return;
        }

        _stable = new UpdateManager(new GithubSource(RepositoryUrl, null, prerelease: false));
        _prerelease = new UpdateManager(new GithubSource(RepositoryUrl, null, prerelease: true));
    }

    /// <summary>The Velopack service when this copy was installed (Setup.exe or the portable zip); otherwise one that can't update.</summary>
    public static IUpdateService Create()
    {
        try
        {
            var service = new VelopackUpdateService();
            return service._stable.IsInstalled ? service : new NoUpdateService(DevelopmentVersion());
        }
#pragma warning disable CA1031 // A broken install must still open the app; it just can't update.
        catch (Exception)
#pragma warning restore CA1031
        {
            return new NoUpdateService(DevelopmentVersion());
        }
    }

    public bool CanUpdate => true;

    public string? CurrentVersion => _stable.CurrentVersion?.ToString();

    public async Task<string?> CheckAsync(bool includePrereleases, CancellationToken cancellationToken)
    {
        var manager = includePrereleases ? _prerelease : _stable;
        cancellationToken.ThrowIfCancellationRequested();

        // Already downloaded by an earlier check this session (or a previous run that never restarted).
        if (manager.UpdatePendingRestart is { } pending)
        {
            _foundBy = manager;
            _found = null;
            return pending.Version.ToString();
        }

        var update = await manager.CheckForUpdatesAsync().ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        _foundBy = manager;
        _found = update;
        return update?.TargetFullRelease.Version.ToString();
    }

    public Task DownloadAsync(Action<int> progress, CancellationToken cancellationToken) =>
        _foundBy is { } manager && _found is { } update
            ? manager.DownloadUpdatesAsync(update, progress, cancellationToken)
            : Task.CompletedTask;

    public void ApplyAndRestart()
    {
        var manager = _foundBy ?? _stable;
        var target = _found?.TargetFullRelease ?? manager.UpdatePendingRestart;
        StopEngine();
        manager.ApplyUpdatesAndRestart(target);
    }

    /// <summary>
    /// The engine runs from engine\ under the install folder and would keep its files locked while the new version is
    /// copied in. It exits by itself when the app does, but not necessarily before the updater starts, so stop it here.
    /// </summary>
    private static void StopEngine()
    {
        var engineFolder = Path.Combine(AppContext.BaseDirectory, "engine") + Path.DirectorySeparatorChar;
        foreach (var process in Process.GetProcessesByName("Lumen.Engine"))
        {
            using (process)
            {
                try
                {
                    if (process.MainModule?.FileName is { } path && path.StartsWith(engineFolder, StringComparison.OrdinalIgnoreCase))
                    {
                        process.Kill(entireProcessTree: true);
                        process.WaitForExit(TimeSpan.FromSeconds(5));
                    }
                }
#pragma warning disable CA1031 // Gone already, or not ours to stop: the updater copes with whatever is left.
                catch (Exception)
#pragma warning restore CA1031
                {
                }
            }
        }
    }

    private static string? DevelopmentVersion() =>
        typeof(VelopackUpdateService).Assembly.GetName().Version is { } version ? $"{version.ToString(3)} (development build)" : null;
}
