using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Media.Imaging;
using Avalonia.VisualTree;
using Lumen.App.Services;
using Lumen.App.ViewModels;
using Lumen.App.Views;

namespace Lumen.App.Tests;

/// <summary>The real window with contoso/shop#42 open and analysed, for the review client's tests.</summary>
internal sealed class AppSession : IAsyncDisposable
{
    private AppSession(MainWindow window, MainWindowViewModel viewModel, PullRequestViewModel pullRequest, FixtureReviewSource source, string settingsPath)
    {
        Window = window;
        ViewModel = viewModel;
        PullRequest = pullRequest;
        Source = source;
        SettingsPath = settingsPath;
        Toasts = new ToastLog(pullRequest);
    }

    public static string ScreensDirectory => Path.Combine(AppContext.BaseDirectory, "screens");

    public MainWindow Window { get; }

    public MainWindowViewModel ViewModel { get; }

    public PullRequestViewModel PullRequest { get; }

    public FixtureReviewSource Source { get; }

    public string SettingsPath { get; }

    /// <summary>What the status line announced; read this rather than the toast, which the view clears on a timer.</summary>
    public ToastLog Toasts { get; }

    /// <param name="viewer">Open as someone other than the author (the fixture's viewer is the author).</param>
    public static async Task<AppSession> OpenAsync(string? viewer = null, AppSettings? settings = null, string? fixtureDirectory = null)
    {
        string settingsPath = Path.Combine(Path.GetTempPath(), "lumen-app-tests", $"{Guid.NewGuid():N}.json");
        FixtureReviewSource source = new(fixtureDirectory ?? Fixture.DirectoryPath, viewerLogin: viewer);
        // These tests read the change: open on Review unless a test chose otherwise (the author would land on Feedback).
        settings ??= new AppSettings();
        settings.PullRequestModes.TryAdd(Fixture.Reference, nameof(ReviewMode.Review));
        MainWindowViewModel viewModel = new(source, settings, settingsPath);
        MainWindow window = new() { DataContext = viewModel };
        window.Show();

        await viewModel.OpenAsync(Fixture.Reference);
        PullRequestViewModel pr = viewModel.PullRequest!;
        await Fixture.WaitUntilAsync(() => !pr.IsAnalysing && pr.HasDetails);
        Assert.Null(pr.Error);

        // The recording has no slices, so start on the file the tests are written around.
        if (pr.Files.FirstOrDefault(f => f.Path == Fixture.TopPointPath) is { } top && fixtureDirectory is null)
        {
            await pr.SelectFileAsync(top);
        }

        await Fixture.PumpAsync(10);
        return new AppSession(window, viewModel, pr, source, settingsPath);
    }

    public T Find<T>(string name)
        where T : Control =>
        Window.GetVisualDescendants().OfType<T>().First(c => c.Name == name);

    public async Task PressAsync(PhysicalKey key, RawInputModifiers modifiers = RawInputModifiers.None)
    {
        Window.KeyPressQwerty(key, modifiers);
        Window.KeyReleaseQwerty(key, modifiers);
        await Fixture.PumpAsync();
    }

    /// <summary>
    /// A two-key chord (Ctrl+M, O). The second key has to come within the chord's two seconds, so only queued work
    /// runs between the keys, not timed frames: on a slow machine those can take longer than the chord lasts.
    /// </summary>
    public async Task PressChordAsync(PhysicalKey first, RawInputModifiers firstModifiers, PhysicalKey second, RawInputModifiers secondModifiers = RawInputModifiers.None)
    {
        Window.KeyPressQwerty(first, firstModifiers);
        Window.KeyReleaseQwerty(first, firstModifiers);
        Fixture.RunQueuedWork();
        Window.KeyPressQwerty(second, secondModifiers);
        Window.KeyReleaseQwerty(second, secondModifiers);
        await Fixture.PumpAsync();
    }

    public async Task ClickAsync(Control control)
    {
        Point centre = control.TranslatePoint(new Avalonia.Point(control.Bounds.Width / 2, control.Bounds.Height / 2), Window)!.Value;
        Window.MouseDown(centre, MouseButton.Left);
        Window.MouseUp(centre, MouseButton.Left);
        await Fixture.PumpAsync();
    }

    public void Capture(string name)
    {
        Directory.CreateDirectory(ScreensDirectory);
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        using WriteableBitmap? frame = Window.CaptureRenderedFrame();
        Assert.NotNull(frame);
        frame.Save(Path.Combine(ScreensDirectory, name), new PngBitmapEncoderOptions());
    }

    public async ValueTask DisposeAsync()
    {
        Toasts.Dispose();
        Window.Close();
        await PullRequest.DisposeAsync();
        try
        {
            File.Delete(SettingsPath);
        }
        catch (IOException)
        {
        }
    }
}
