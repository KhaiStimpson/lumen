using System.Text.Json;

namespace Lumen.App.Services;

/// <summary>Small per-user preferences. Never holds credentials (TDD §39A).</summary>
public sealed class AppSettings
{
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    public List<string> RecentPullRequests { get; set; } = [];

    /// <summary>"System", "Light" or "Dark".</summary>
    public string Theme { get; set; } = "System";

    /// <summary>Null follows the OS setting; true/false overrides it (TDD §25.4).</summary>
    public bool? ReducedMotion { get; set; }

    /// <summary>Widths of the review view's left and right panes; null uses the built-in default.</summary>
    public double? LeftPaneWidth { get; set; }

    public double? RightPaneWidth { get; set; }

    /// <summary>Side-by-side diffs (plan v2 M6), remembered per user.</summary>
    public bool SplitView { get; set; }

    /// <summary>Changed tests in one Tests slice; false reads each with the code it tests.</summary>
    public bool TestsInOneSlice { get; set; }

    /// <summary>Code zoom in percent (Ctrl+wheel, Ctrl+plus / minus / 0), 50–300.</summary>
    public int CodeZoom { get; set; } = 100;

    /// <summary>Columns per tab stop in code.</summary>
    public int TabSize { get; set; } = 4;

    /// <summary>Member lenses above changed types and members in the diff.</summary>
    public bool MemberLenses { get; set; } = true;

    /// <summary>Wrap long lines in the unified diff (Ctrl+E, W).</summary>
    public bool WordWrap { get; set; }

    /// <summary>Check GitHub releases for a new version at start (docs/updates.md).</summary>
    public bool CheckForUpdates { get; set; } = true;

    /// <summary>Also offer prereleases (v0.4.0-beta.1) as updates.</summary>
    public bool IncludePrereleases { get; set; }

    public static string DefaultPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Lumen", "app.json");

    public static AppSettings Load(string path)
    {
        try
        {
            var settings = File.Exists(path) ? JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(path)) ?? new() : new();
            settings.RecentPullRequests = [.. (settings.RecentPullRequests ?? [])
                .Where(reference => !string.IsNullOrWhiteSpace(reference))
                .Select(reference => reference.Trim())
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Take(8)];
            return settings;
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            return new();
        }
    }

    public void Save(string path)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, JsonSerializer.Serialize(this, Json));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Preferences are best-effort.
        }
    }

    public void RememberPullRequest(string reference)
    {
        RecentPullRequests.Remove(reference);
        RecentPullRequests.Insert(0, reference);
        if (RecentPullRequests.Count > 8)
        {
            RecentPullRequests.RemoveRange(8, RecentPullRequests.Count - 8);
        }
    }
}
