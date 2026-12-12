using System.Text.Json.Nodes;
using Lumen.App.Services;
using Lumen.Domain;

namespace Lumen.App.Tests;

public sealed class AppSettingsTests
{
    [Theory]
    [InlineData("{\"RecentPullRequests\":null}")]
    [InlineData("{\"RecentPullRequests\":[null,\" \",\"acme/billing#42\",\"acme/billing#42\"]}")]
    public void MalformedRecentListsDoNotPreventOpeningTheApplication(string json)
    {
        string path = Path.Combine(Path.GetTempPath(), $"lumen-app-settings-{Guid.NewGuid():N}.json");
        try
        {
            File.WriteAllText(path, json);
            AppSettings settings = AppSettings.Load(path);
            Assert.NotNull(settings.RecentPullRequests);
            Assert.All(settings.RecentPullRequests, entry => Assert.False(string.IsNullOrWhiteSpace(entry)));
            Assert.Equal(settings.RecentPullRequests.Count, settings.RecentPullRequests.Distinct().Count());
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void AFreshInstallWritesTheSharedSettingsFile()
    {
        using TempFolder folder = new();
        string path = ReviewDataPaths.SettingsIn(folder.Path);

        Assert.False(AppSettings.MigrateFromLegacy(path, System.IO.Path.Combine(folder.Path, "no-legacy")));
        new AppSettings { Theme = "Dark" }.Save(path);

        JsonObject saved = SharedSettingsFile.Read(path);
        Assert.Equal("Dark", (string?)saved["Theme"]);
        Assert.Equal("System", (string?)saved["ReducedMotion"]);
        Assert.Equal(360, (double?)saved["InspectorWidth"]);
    }

    [Fact]
    public void LegacyLumenSettingsAreMigratedOnceAndLeftInPlace()
    {
        using TempFolder folder = new();
        string legacy = System.IO.Path.Combine(folder.Path, "Lumen");
        Directory.CreateDirectory(System.IO.Path.Combine(legacy, "review", "acme"));
        string appJson = System.IO.Path.Combine(legacy, "app.json");
        string engineJson = System.IO.Path.Combine(legacy, "settings.json");
        string overrides = System.IO.Path.Combine(legacy, "review", "acme", "shop.json");
        File.WriteAllText(appJson, """{ "Theme": "Light", "ReducedMotion": true, "RightPaneWidth": 400, "LeftPaneWidth": 300 }""");
        File.WriteAllText(engineJson, """
            {
              "jev": { "enabled": true },
              "inbox": { "watchedRepositories": ["acme/shop"], "savedViews": [{ "name": "Mine", "query": "author:me" }] },
              "review": { "mechanicalPaths": ["src/Generated/**"] }
            }
            """);
        File.WriteAllText(overrides, """{ "mechanicalPaths": ["db/**"] }""");
        string path = ReviewDataPaths.SettingsIn(System.IO.Path.Combine(folder.Path, "Sagaro", "Review"));

        Assert.True(AppSettings.MigrateFromLegacy(path, legacy));

        AppSettings settings = AppSettings.Load(path);
        Assert.Equal("On", settings.ReducedMotion);
        Assert.Equal(400, settings.InspectorWidth);
        Assert.Equal(300, settings.LeftPaneWidth);
        Assert.Equal("Light", settings.Theme);
        JsonObject saved = SharedSettingsFile.Read(path);
        Assert.Equal("Mine", (string?)saved["Inbox"]!["SavedViews"]![0]!["Name"]);
        Assert.Equal("src/Generated/**", (string?)saved["Review"]!["MechanicalPaths"]![0]);
        Assert.False(saved.ContainsKey("jev"));
        Assert.False(saved.ContainsKey("RightPaneWidth"));
        Assert.True(File.Exists(System.IO.Path.Combine(folder.Path, "Sagaro", "Review", "review", "acme", "shop.json")));
        Assert.True(File.Exists(appJson));
        Assert.True(File.Exists(engineJson));
        Assert.True(File.Exists(overrides));

        // A second start finds the new file and leaves it alone.
        new AppSettings { Theme = "Dark" }.Save(path);
        Assert.False(AppSettings.MigrateFromLegacy(path, legacy));
        Assert.Equal("Dark", AppSettings.Load(path).Theme);
    }

    [Fact]
    public void SavingTheAppKeysKeepsTheEnginesSections()
    {
        using TempFolder folder = new();
        string path = ReviewDataPaths.SettingsIn(folder.Path);
        File.WriteAllText(path, """{ "Inbox": { "PollSeconds": 60 }, "Theme": "Light" }""");

        AppSettings settings = AppSettings.Load(path);
        settings.Theme = "Dark";
        settings.Save(path);

        JsonObject saved = SharedSettingsFile.Read(path);
        Assert.Equal(60, (int?)saved["Inbox"]!["PollSeconds"]);
        Assert.Equal("Dark", (string?)saved["Theme"]);
    }

    [Theory]
    [InlineData("null", "System")]
    [InlineData("true", "On")]
    [InlineData("false", "Off")]
    [InlineData("\"Off\"", "Off")]
    public void ReducedMotionReadsTheOldAndNewValues(string json, string expected)
    {
        using TempFolder folder = new();
        string path = ReviewDataPaths.SettingsIn(folder.Path);
        File.WriteAllText(path, $$"""{ "ReducedMotion": {{json}} }""");

        Assert.Equal(expected, AppSettings.Load(path).ReducedMotion);
    }

    private sealed class TempFolder : IDisposable
    {
        public string Path { get; } = Directory.CreateDirectory(
            System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"sagaro-settings-{Guid.NewGuid():N}")).FullName;

        public void Dispose() => Directory.Delete(Path, recursive: true);
    }
}
