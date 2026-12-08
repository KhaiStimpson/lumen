using Avalonia;

namespace Lumen.App;

internal static class Program
{
    [STAThread]
    public static void Main(string[] args)
    {
        // First, before any window: Velopack's install, update and uninstall hooks run here and exit when they're done
        // (docs/updates.md). A development build isn't installed, so this returns straight away.
        Velopack.VelopackApp.Build().Run();

        App.Options = LaunchOptions.Parse(args);
        BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
    }

    // Also used by the visual designer.
    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<App>()
            .UsePlatformDetect()
#if DEBUG
            .WithDeveloperTools()
#endif
            .WithInterFont()
            .LogToTrace();
}
