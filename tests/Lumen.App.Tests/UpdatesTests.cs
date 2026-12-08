using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Lumen.App.Services;
using Lumen.App.ViewModels;
using Lumen.App.Views;

namespace Lumen.App.Tests;

/// <summary>Updates from GitHub releases (docs/updates.md), with a stand-in for Velopack.</summary>
public sealed class UpdatesTests
{
    private sealed class FakeUpdates(string? newer) : IUpdateService
    {
        public bool CanUpdate => true;

        public string? CurrentVersion => "0.3.0";

        public bool? AskedForPrereleases { get; private set; }

        public int Downloads { get; private set; }

        public int Restarts { get; private set; }

        public Exception? CheckFails { get; init; }

        public Action? OnRestart { get; set; }

        public Task<string?> CheckAsync(bool includePrereleases, CancellationToken cancellationToken)
        {
            AskedForPrereleases = includePrereleases;
            return CheckFails is { } failure ? Task.FromException<string?>(failure) : Task.FromResult(newer);
        }

        public Task DownloadAsync(Action<int> progress, CancellationToken cancellationToken)
        {
            Downloads++;
            progress(40);
            progress(100);
            return Task.CompletedTask;
        }

        public void ApplyAndRestart()
        {
            Restarts++;
            OnRestart?.Invoke();
        }
    }

    private static string NewSettingsPath() => Path.Combine(Path.GetTempPath(), "lumen-app-tests", $"{Guid.NewGuid():N}.json");

    [AvaloniaFact]
    public async Task ANewerReleaseIsDownloadedAndWaitsForRestart()
    {
        var service = new FakeUpdates("0.4.0");
        var restartsBeforeStop = -1;
        var updates = new UpdatesViewModel(service, new AppSettings(), NewSettingsPath(), () =>
        {
            restartsBeforeStop = service.Restarts;
            return Task.CompletedTask;
        });

        await updates.StartAsync();

        Assert.Equal(UpdateState.Ready, updates.State);
        Assert.Equal("0.4.0", updates.AvailableVersion);
        Assert.Equal(1, service.Downloads);
        Assert.Equal(0, service.Restarts);
        Assert.Equal("Restart to update to 0.4.0", updates.RestartLabel);
        Assert.False(updates.CheckCommand.CanExecute(null));

        await updates.RestartCommand.ExecuteAsync(null);
        Assert.Equal(0, restartsBeforeStop);
        Assert.Equal(1, service.Restarts);
    }

    [AvaloniaFact]
    public async Task UpToDateDownloadsNothing()
    {
        var service = new FakeUpdates(null);
        var updates = new UpdatesViewModel(service, new AppSettings(), NewSettingsPath(), () => Task.CompletedTask);

        await updates.StartAsync();

        Assert.Equal(UpdateState.UpToDate, updates.State);
        Assert.Equal(0, service.Downloads);
        Assert.False(updates.RestartCommand.CanExecute(null));
    }

    [AvaloniaFact]
    public async Task StartChecksOnlyWhenAllowedAndUsesTheChosenChannel()
    {
        var path = NewSettingsPath();
        var service = new FakeUpdates("0.4.0-beta.1");
        var updates = new UpdatesViewModel(service, new AppSettings { CheckForUpdates = false }, path, () => Task.CompletedTask);

        await updates.StartAsync();
        Assert.Null(service.AskedForPrereleases);
        Assert.Equal(UpdateState.Idle, updates.State);

        updates.IncludePrereleases = true;
        await updates.CheckCommand.ExecuteAsync(null);
        Assert.True(service.AskedForPrereleases);

        var saved = AppSettings.Load(path);
        Assert.True(saved.IncludePrereleases);
        Assert.False(saved.CheckForUpdates);
    }

    [AvaloniaFact]
    public async Task AFailedCheckIsReportedAndCanBeRetried()
    {
        var service = new FakeUpdates("0.4.0") { CheckFails = new HttpRequestException("GitHub is unreachable") };
        var updates = new UpdatesViewModel(service, new AppSettings(), NewSettingsPath(), () => Task.CompletedTask);

        await updates.StartAsync();

        Assert.Equal(UpdateState.Failed, updates.State);
        Assert.Contains("GitHub is unreachable", updates.StatusText, StringComparison.Ordinal);
        Assert.True(updates.CheckCommand.CanExecute(null));
    }

    [AvaloniaFact]
    public async Task ADevelopmentBuildSaysWhyItCannotUpdate()
    {
        var updates = new UpdatesViewModel(new NoUpdateService("0.3.0 (development build)"), new AppSettings(), NewSettingsPath(), () => Task.CompletedTask);

        await updates.StartAsync();

        Assert.Equal(UpdateState.Unavailable, updates.State);
        Assert.False(updates.CheckCommand.CanExecute(null));
        Assert.Contains("can't update itself", updates.StatusText, StringComparison.Ordinal);
    }

    [AvaloniaFact]
    public async Task TheTitleBarOffersRestartOnceAnUpdateIsDownloaded()
    {
        var service = new FakeUpdates("0.4.0");
        var viewModel = new MainWindowViewModel(Fixture.CreateSource(), new AppSettings(), NewSettingsPath(), service);
        var window = new MainWindow { DataContext = viewModel };
        window.Show();
        try
        {
            await Fixture.PumpAsync();
            var button = window.FindControl<Button>("RestartToUpdate")!;
            Assert.False(button.IsEffectivelyVisible);

            await viewModel.Updates.StartAsync();
            await Fixture.PumpAsync();
            Assert.True(button.IsEffectivelyVisible);

            // The palette offers the same restart.
            viewModel.Palette.Query = "restart to update";
            await Fixture.PumpAsync();
            Assert.Contains(viewModel.Palette.Items, item => item.Title == "Restart to update to 0.4.0");

            button.Command!.Execute(null);
            await Fixture.WaitUntilAsync(() => service.Restarts == 1);
        }
        finally
        {
            Dispatcher.UIThread.Invoke(window.Close);
        }
    }
}
