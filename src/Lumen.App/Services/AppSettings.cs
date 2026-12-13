using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Lumen.Domain;

namespace Lumen.App.Services;

/// <summary>
/// Small per-user preferences: the app's top-level keys of <c>%LOCALAPPDATA%\Sagaro\Review\settings.json</c>, which
/// the engine shares for its <c>Inbox</c> and <c>Review</c> sections (<see cref="SharedSettingsFile"/>). Never holds
/// credentials.
/// </summary>
public sealed class AppSettings
{
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    /// <summary>The engine's sections of the shared file; the app never writes them (except when migrating).</summary>
    private static readonly string[] EngineSections = ["Inbox", "Review"];

    /// <summary>The default inspector width (Sagaro standard section 3) and its minimum.</summary>
    public const double DefaultInspectorWidth = 360;

    public const double MinimumInspectorWidth = 300;

    public List<string> RecentPullRequests { get; set; } = [];

    /// <summary>"System", "Light" or "Dark".</summary>
    public string Theme { get; set; } = "System";

    /// <summary>"System" follows Windows; "On" or "Off" overrides it. Earlier versions wrote null, true or false.</summary>
    [JsonConverter(typeof(ReducedMotionConverter))]
    public string ReducedMotion { get; set; } = "System";

    /// <summary>The docked inspector's width, one value for every view (inbox, review and Feedback).</summary>
    public double InspectorWidth { get; set; } = DefaultInspectorWidth;

    /// <summary>The review view's list pane (slices and files); null uses the built-in default.</summary>
    public double? LeftPaneWidth { get; set; }

    /// <summary>Side-by-side diffs, remembered per user.</summary>
    public bool SplitView { get; set; }

    /// <summary>Changed tests in one Tests slice; false reads each with the code it tests.</summary>
    public bool TestsInOneSlice { get; set; }

    /// <summary>Code zoom in percent (Ctrl+wheel, Ctrl+plus / minus / 0), 50–300.</summary>
    public int CodeZoom { get; set; } = 100;

    public int TabSize { get; set; } = 4;

    public bool MemberLenses { get; set; } = true;

    /// <summary>Wrap long lines in the unified diff (Ctrl+E, W).</summary>
    public bool WordWrap { get; set; }

    /// <summary>The inbox filter, grouping and sort as last left.</summary>
    public string? InboxQuery { get; set; }

    public string? InboxGroupBy { get; set; }

    public string? InboxSortBy { get; set; }

    /// <summary>Review or Feedback, chosen by hand, per pull request ("owner/name#n"); a pull request opens there next time.</summary>
    public Dictionary<string, string> PullRequestModes { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Pull requests whose Feedback the user has opened ("owner/name#n"): their "Already reviewed" card stays away.</summary>
    public List<string> FeedbackSeen { get; set; } = [];

    public static string DefaultPath => ReviewDataPaths.SettingsIn(ReviewDataPaths.Root);

    /// <summary>Null follows the OS; true or false overrides it.</summary>
    [JsonIgnore]
    public bool? ReducedMotionOverride => ReducedMotion switch
    {
        "On" => true,
        "Off" => false,
        _ => null,
    };

    public static AppSettings Load(string path)
    {
        try
        {
            AppSettings settings = JsonSerializer.Deserialize<AppSettings>(SharedSettingsFile.Read(path)) ?? new();
            settings.RecentPullRequests = [.. (settings.RecentPullRequests ?? [])
                .Where(reference => !string.IsNullOrWhiteSpace(reference))
                .Select(reference => reference.Trim())
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Take(8)];
            settings.PullRequestModes = new Dictionary<string, string>(settings.PullRequestModes ?? [], StringComparer.OrdinalIgnoreCase);
            settings.FeedbackSeen ??= [];
            settings.ReducedMotion = settings.ReducedMotion is "On" or "Off" ? settings.ReducedMotion : "System";
            settings.InspectorWidth = settings.InspectorWidth >= MinimumInspectorWidth ? settings.InspectorWidth : DefaultInspectorWidth;
            return settings;
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            return new();
        }
    }

    /// <summary>Writes the app's keys into the shared file; the engine's sections stay as they are.</summary>
    public void Save(string path)
    {
        try
        {
            JsonObject mine = JsonSerializer.SerializeToNode(this, Json)!.AsObject();
            SharedSettingsFile.Update(path, root =>
            {
                foreach ((string key, JsonNode? value) in mine)
                {
                    SharedSettingsFile.RemoveKey(root, key);
                    root[key] = value?.DeepClone();
                }

                SharedSettingsFile.RemoveKey(root, "RightPaneWidth");
            });
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Preferences are best-effort.
        }
    }

    /// <summary>
    /// First run after the move to Sagaro: when <paramref name="path"/> doesn't exist yet, builds it once from the old
    /// <c>%LOCALAPPDATA%\Lumen</c> stores (the app's app.json, the engine's settings.json and its per-repository
    /// review\ overrides) and leaves every old file in place. Returns true when it migrated something.
    /// </summary>
    public static bool MigrateFromLegacy(string path, string legacyRoot)
    {
        string appJson = Path.Combine(legacyRoot, "app.json");
        string engineJson = Path.Combine(legacyRoot, "settings.json");
        string overrides = Path.Combine(legacyRoot, "review");
        if (File.Exists(path) || !(File.Exists(appJson) || File.Exists(engineJson) || Directory.Exists(overrides)))
        {
            return false;
        }

        try
        {
            JsonObject root = SharedSettingsFile.Read(appJson);
            if (root.TryGetPropertyValue("RightPaneWidth", out JsonNode? right))
            {
                root.Remove("RightPaneWidth");
                double width = right is JsonValue value && value.TryGetValue(out double w) ? w : 0;
                root[nameof(InspectorWidth)] = width >= MinimumInspectorWidth ? width : DefaultInspectorWidth;
            }

            if (root.TryGetPropertyValue(nameof(ReducedMotion), out JsonNode? motion))
            {
                root[nameof(ReducedMotion)] = motion is JsonValue flag && flag.TryGetValue(out bool reduced) ? (reduced ? "On" : "Off") : "System";
            }

            JsonObject engine = SharedSettingsFile.Read(engineJson);
            foreach (string section in EngineSections)
            {
                // Only the engine's own sections move; the removed AI sections stay behind.
                if (engine.FirstOrDefault(kv => string.Equals(kv.Key, section, StringComparison.OrdinalIgnoreCase)).Value is JsonObject found)
                {
                    root[section] = PascalKeys(found);
                }
            }

            SharedSettingsFile.Update(path, target =>
            {
                foreach ((string key, JsonNode? value) in root)
                {
                    target[key] = value?.DeepClone();
                }
            });

            if (Directory.Exists(overrides))
            {
                string destination = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(path))!, "review");
                foreach (string file in Directory.EnumerateFiles(overrides, "*.json", SearchOption.AllDirectories))
                {
                    string copy = Path.Combine(destination, Path.GetRelativePath(overrides, file));
                    Directory.CreateDirectory(Path.GetDirectoryName(copy)!);
                    File.Copy(file, copy, overwrite: false);
                }
            }

            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Best effort: the app starts with defaults rather than not at all.
            return false;
        }
    }

    private static JsonNode? Pascal(JsonNode? node) => node switch
    {
        JsonObject inner => PascalKeys(inner),
        JsonArray array => new JsonArray([.. array.Select(Pascal)]),
        _ => node?.DeepClone(),
    };

    private static JsonObject PascalKeys(JsonObject source)
    {
        JsonObject result = [];
        foreach ((string key, JsonNode? value) in source)
        {
            string pascal = key.Length == 0 ? key : char.ToUpperInvariant(key[0]) + key[1..];
            result[pascal] = Pascal(value);
        }

        return result;
    }

    /// <summary>Remembers a hand-made Review / Feedback choice for the pull request.</summary>
    public void RememberMode(string reference, string mode)
    {
        PullRequestModes[reference] = mode;

        // Kept to the pull requests worth remembering: the most recent choices.
        while (PullRequestModes.Count > 200)
        {
            PullRequestModes.Remove(PullRequestModes.Keys.First());
        }
    }

    public void RememberFeedbackSeen(string reference)
    {
        if (!FeedbackSeen.Contains(reference, StringComparer.OrdinalIgnoreCase))
        {
            FeedbackSeen.Add(reference);
            if (FeedbackSeen.Count > 200)
            {
                FeedbackSeen.RemoveAt(0);
            }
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

    /// <summary>Reads "System" / "On" / "Off", and the null / true / false earlier versions wrote.</summary>
    private sealed class ReducedMotionConverter : JsonConverter<string>
    {
        public override bool HandleNull => true;

        public override string Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) => reader.TokenType switch
        {
            JsonTokenType.True => "On",
            JsonTokenType.False => "Off",
            JsonTokenType.String => reader.GetString() ?? "System",
            _ => "System",
        };

        public override void Write(Utf8JsonWriter writer, string value, JsonSerializerOptions options) => writer.WriteStringValue(value);
    }
}
