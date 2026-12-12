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

    /// <summary>The state transitions (Theme/Transitions.axaml), present only while motion is on.</summary>
    private static readonly Avalonia.Markup.Xaml.Styling.StyleInclude StateTransitions =
        new(new Uri("avares://Lumen/App.axaml")) { Source = new Uri("avares://Lumen/Theme/Transitions.axaml") };

    /// <summary>Adds or removes the state transitions for the current Reduced motion preference.</summary>
    public static void ApplyMotionStyles()
    {
        if (Current is not { } app)
        {
            return;
        }

        bool on = !Motion.ReducedMotion;
        bool present = app.Styles.Contains(StateTransitions);
        if (on && !present)
        {
            app.Styles.Add(StateTransitions);
        }
        else if (!on && present)
        {
            app.Styles.Remove(StateTransitions);
        }
    }

    public override void OnFrameworkInitializationCompleted()
    {
        // Capture mode renders screenshots unattended: it starts from default preferences in a throwaway file, so nothing
        // it changes (zoom, split view, pane widths, recent pull requests) reaches the user's own settings.json.
        string settingsPath = Options.CapturePath is null ? AppSettings.DefaultPath : CaptureSettingsPath();
        // Fixture and capture runs (development and the tests) never touch the user's folders.
        if (Options.CapturePath is null && Options.FixtureDirectory is null)
        {
            AppSettings.MigrateFromLegacy(settingsPath, Lumen.Domain.ReviewDataPaths.LegacyRoot);
        }

        AppSettings settings = AppSettings.Load(settingsPath);
        RequestedThemeVariant = (Options.Theme ?? settings.Theme) switch
        {
            "Light" => ThemeVariant.Light,
            "Dark" => ThemeVariant.Dark,
            _ => ThemeVariant.Default,
        };

        ReducedMotionPreference = settings.ReducedMotionOverride;
        bool system = SystemMotionPreference.PrefersReducedMotion();
        Motion = new MotionService(() => Options.ReducedMotion ?? ReducedMotionPreference ?? system, Time);
        ApplyMotionStyles();
        HighContrast.Attach(this);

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
