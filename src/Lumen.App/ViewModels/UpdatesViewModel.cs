using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Lumen.App.Services;

namespace Lumen.App.ViewModels;

public enum UpdateState
{
    /// <summary>This copy can't update itself (a development build).</summary>
    Unavailable,
    Idle,
    Checking,
    UpToDate,
    Downloading,

    /// <summary>Downloaded; restarting applies it.</summary>
    Ready,
    Failed,
}

/// <summary>
/// Updates from GitHub releases (docs/updates.md): checked once at start when allowed, downloaded in the background, and
/// applied only when the reviewer chooses Restart, so an open review is never closed under them.
/// </summary>
public sealed partial class UpdatesViewModel : ObservableObject
{
    private readonly IUpdateService _service;
    private readonly AppSettings _settings;
    private readonly string _settingsPath;
    private readonly Func<Task> _beforeRestart;

    public UpdatesViewModel(IUpdateService service, AppSettings settings, string settingsPath, Func<Task> beforeRestart)
    {
        _service = service;
        _settings = settings;
        _settingsPath = settingsPath;
        _beforeRestart = beforeRestart;
        CheckOnStart = settings.CheckForUpdates;
        IncludePrereleases = settings.IncludePrereleases;
        State = service.CanUpdate ? UpdateState.Idle : UpdateState.Unavailable;
    }

    public bool CanUpdate => _service.CanUpdate;

    public string VersionLabel => _service.CurrentVersion is { } version ? $"Version {version}" : "Development build";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StatusText), nameof(IsReady), nameof(IsBusy), nameof(IsDownloading))]
    [NotifyCanExecuteChangedFor(nameof(CheckCommand), nameof(RestartCommand))]
    public partial UpdateState State { get; private set; }

    /// <summary>The release found by the last check, e.g. "0.4.0".</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StatusText), nameof(RestartLabel))]
    public partial string? AvailableVersion { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StatusText))]
    public partial int Progress { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StatusText))]
    public partial string? Error { get; private set; }

    /// <summary>Check GitHub for a new release each time the app starts.</summary>
    [ObservableProperty]
    public partial bool CheckOnStart { get; set; }

    /// <summary>Also offer prereleases (tags like v0.4.0-beta.1).</summary>
    [ObservableProperty]
    public partial bool IncludePrereleases { get; set; }

    partial void OnCheckOnStartChanged(bool value)
    {
        _settings.CheckForUpdates = value;
        _settings.Save(_settingsPath);
    }

    partial void OnIncludePrereleasesChanged(bool value)
    {
        _settings.IncludePrereleases = value;
        _settings.Save(_settingsPath);
    }

    public bool IsReady => State == UpdateState.Ready;

    public bool IsDownloading => State == UpdateState.Downloading;

    public bool IsBusy => State is UpdateState.Checking or UpdateState.Downloading;

    public string RestartLabel => AvailableVersion is { } version ? $"Restart to update to {version}" : "Restart to update";

    public string StatusText => State switch
    {
        UpdateState.Unavailable => "This copy wasn't installed from a release, so it can't update itself.",
        UpdateState.Checking => "Checking GitHub for a new release…",
        UpdateState.UpToDate => "Up to date.",
        UpdateState.Downloading => $"Downloading {AvailableVersion}… {Progress}%",
        UpdateState.Ready => $"{AvailableVersion} is downloaded. Restart to finish updating.",
        UpdateState.Failed => $"Couldn't check for updates: {Error}",
        _ => "",
    };

    /// <summary>At start: checks (and downloads) only when the reviewer allows it.</summary>
    public Task StartAsync(CancellationToken cancellationToken = default) =>
        CheckOnStart ? CheckAsync(cancellationToken) : Task.CompletedTask;

    private bool CanCheck() => _service.CanUpdate && !IsBusy && State != UpdateState.Ready;

    /// <summary>Checks, and when a release is newer, downloads it so Restart can apply it.</summary>
    [RelayCommand(CanExecute = nameof(CanCheck))]
    public async Task CheckAsync(CancellationToken cancellationToken = default)
    {
        if (!CanCheck())
        {
            return;
        }

        Error = null;
        State = UpdateState.Checking;
        try
        {
            AvailableVersion = await _service.CheckAsync(IncludePrereleases, cancellationToken).ConfigureAwait(true);
            if (AvailableVersion is null)
            {
                State = UpdateState.UpToDate;
                return;
            }

            Progress = 0;
            State = UpdateState.Downloading;
            // Progress<T> reports on the thread that made it (the UI thread), wherever the download calls back from.
            IProgress<int> report = new Progress<int>(percent => Progress = Math.Max(Progress, percent));
            await _service.DownloadAsync(report.Report, cancellationToken).ConfigureAwait(true);
            Progress = 100;
            State = UpdateState.Ready;
        }
        catch (OperationCanceledException)
        {
            State = UpdateState.Idle;
        }
#pragma warning disable CA1031 // An update problem is reported in Settings; it must never take the app down.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            Error = ex.Message;
            State = UpdateState.Failed;
        }
    }

    [RelayCommand(CanExecute = nameof(IsReady))]
    public async Task RestartAsync()
    {
        if (!IsReady)
        {
            return;
        }

        // Stop the engine first so none of its files are in use while the new version is copied in.
        await _beforeRestart().ConfigureAwait(true);
        _service.ApplyAndRestart();
    }
}
