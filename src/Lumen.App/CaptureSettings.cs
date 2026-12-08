namespace Lumen.App;

/// <summary>
/// Capture mode's throwaway settings (docs/code-area.md, "Part 4 as built"): each run gets its own folder under
/// <c>%TEMP%\lumen-capture</c> so screenshots never touch the user's app.json; the run removes it when it ends, and the
/// next run sweeps folders an earlier run left behind (a crash, a killed process).
/// </summary>
internal static class CaptureSettings
{
    /// <summary>Folders older than this are an earlier run's leftovers.</summary>
    public static readonly TimeSpan Stale = TimeSpan.FromHours(1);

    public static string Root => Path.Combine(Path.GetTempPath(), "lumen-capture");

    /// <summary>A new run's settings file (its folder isn't created until the settings are saved).</summary>
    public static string NewPath() => Path.Combine(Root, Guid.NewGuid().ToString("N"), "app.json");

    /// <summary>Removes this run's folder and any stale ones; best effort, never throws.</summary>
    public static void CleanUp(string? settingsPath, DateTime? now = null)
    {
        if (settingsPath is not null && Path.GetDirectoryName(settingsPath) is { } folder && IsUnderRoot(folder))
        {
            TryDelete(folder);
        }

        if (!Directory.Exists(Root))
        {
            return;
        }

        var cutoff = (now ?? DateTime.UtcNow) - Stale;
        foreach (var stale in Directory.EnumerateDirectories(Root).Where(d => Directory.GetLastWriteTimeUtc(d) < cutoff))
        {
            TryDelete(stale);
        }
    }

    private static bool IsUnderRoot(string folder) =>
        Path.GetFullPath(folder).StartsWith(Path.GetFullPath(Root) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);

    private static void TryDelete(string folder)
    {
        try
        {
            Directory.Delete(folder, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Another run may still hold it; the next sweep gets it.
        }
    }
}
