using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Styling;
using Lumen.App.Motion;
using Lumen.App.Services;
using Lumen.App.ViewModels;
using Lumen.App.Views;
using Lumen.Contracts;

namespace Lumen.App;

public sealed class App : Application
{
    /// <summary>Command-line options; see <see cref="LaunchOptions.Parse"/>.</summary>
    public static LaunchOptions Options { get; set; } = new();

    /// <summary>The clock every part of the app reads; the composition point, so one place decides where time comes from.</summary>
    public static TimeProvider Time { get; set; } = TimeProvider.System;

    public static IMotionService Motion { get; private set; } = new MotionService(() => false, Time);

    /// <summary>The Appearance setting: null follows the OS. Read at each animation, so a change applies at once.</summary>
    public static bool? ReducedMotionPreference { get; set; }

    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        // Capture mode renders screenshots unattended: it starts from default preferences in a throwaway file, so nothing
        // it changes (zoom, split view, pane widths, recent pull requests) reaches the user's own app.json.
        string settingsPath = Options.CapturePath is null ? AppSettings.DefaultPath : CaptureSettingsPath();
        AppSettings settings = AppSettings.Load(settingsPath);
        RequestedThemeVariant = (Options.Theme ?? settings.Theme) switch
        {
            "Light" => ThemeVariant.Light,
            "Dark" => ThemeVariant.Dark,
            _ => ThemeVariant.Default,
        };

        ReducedMotionPreference = settings.ReducedMotion;
        bool system = SystemMotionPreference.PrefersReducedMotion();
        Motion = new MotionService(() => Options.ReducedMotion ?? ReducedMotionPreference ?? system, Time);

#pragma warning disable CA2000 // The source lives as long as the app: ShutdownRequested disposes it.
        IReviewSource source = Options.FixtureDirectory is { } fixture
            ? new FixtureReviewSource(fixture, time: Time)
            : new EngineReviewSource(new EngineLauncher(EngineEndpoint.DefaultName, Time));
#pragma warning restore CA2000

        MainWindowViewModel viewModel = new(source, settings, settingsPath, Time);

        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            MainWindow window = new() { DataContext = viewModel };
            desktop.MainWindow = window;
            desktop.ShutdownRequested += async (_, _) => await source.DisposeAsync().ConfigureAwait(false);

            if (Options.PullRequest is { } reference)
            {
                _ = viewModel.OpenAsync(reference);
            }
            else if (Options.LocalRepository is { } repository)
            {
                // The real engine on a local clone: its current branch (working tree included) against the default base,
                // so capture mode can show real symbol answers without a GitHub pull request.
                if (MainWindowViewModel.TryParseLocal(repository) is { } local)
                {
                    _ = viewModel.OpenLocalAsync(local);
                }
                else
                {
                    viewModel.Home.Error = $"--local-repo: '{repository}' isn't a folder.";
                }
            }

            if (Options.CapturePath is { } capture)
            {
                // The run's throwaway settings go when it ends (and leftovers of earlier runs with them).
                desktop.Exit += (_, _) => CaptureSettings.CleanUp(settingsPath, Time);
                _ = DevCapture.RunAsync(window, viewModel, capture, Options.CaptureScript);
            }
        }

        base.OnFrameworkInitializationCompleted();
    }

    /// <summary>A settings file of capture mode's own, under the temp folder: never the user's.</summary>
    internal static string CaptureSettingsPath() => CaptureSettings.NewPath();
}

public sealed record LaunchOptions
{
    /// <summary>Open this pull request on start (URL or owner/repo#n).</summary>
    public string? PullRequest { get; init; }

    /// <summary>
    /// Open a local clone as a review on start, through the real engine: "C:\srcpp" (its current branch and working
    /// tree against the default base), "C:\srcpp@feature/x" or "C:\srcpp@feature/x..main". Ignored with --pr.
    /// </summary>
    public string? LocalRepository { get; init; }

    /// <summary>Replay a recorded fixture instead of talking to the engine.</summary>
    public string? FixtureDirectory { get; init; }

    public string? Theme { get; init; }

    public bool? ReducedMotion { get; init; }

    /// <summary>Development aid: render the window to PNGs under this directory, then exit.</summary>
    public string? CapturePath { get; init; }

    /// <summary>Comma-separated steps for the capture, e.g. "diff,next,examine,evidence".</summary>
    public string? CaptureScript { get; init; }

    public static LaunchOptions Parse(string[] args)
    {
        LaunchOptions options = new();
        for (int i = 0; i < args.Length; i++)
        {
            string? Next() => i + 1 < args.Length ? args[++i] : null;
            options = args[i] switch
            {
                "--pr" => options with { PullRequest = Next() },
                "--fixture" => options with { FixtureDirectory = Next() },
                "--local-repo" => options with { LocalRepository = Next() },
                "--theme" => options with { Theme = Next() },
                "--reduced-motion" => options with { ReducedMotion = true },
                "--capture" => options with { CapturePath = Next() },
                "--capture-script" => options with { CaptureScript = Next() },
                var other when other.StartsWith("https://github.com/", StringComparison.OrdinalIgnoreCase) => options with { PullRequest = other },
                _ => options,
            };
        }

        return options;
    }
}
