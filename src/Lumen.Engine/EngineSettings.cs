using System.Text.Json;
using System.Text.Json.Nodes;
using Lumen.Domain;
using Lumen.Triage;

namespace Lumen.Engine;

/// <summary>
/// The engine's sections, <c>Inbox</c> and <c>Review</c>, of <c>{dataDir}/settings.json</c>, read at engine start. The
/// app keeps its own keys in the same file (<see cref="SharedSettingsFile"/>); the engine never touches them. Holds
/// preferences only — never credentials.
/// </summary>
public sealed record EngineSettings
{
    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        WriteIndented = true,
    };

    /// <summary>The keys this version understands in the engine's sections. Anything else in them is dropped.</summary>
    private static readonly Dictionary<string, string[]> KnownKeys = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Inbox"] = ["WatchedRepositories", "PollSeconds", "SavedViews"],
        ["Review"] = ["MechanicalPaths", "SkippedPaths"],
    };

    /// <summary>Sections of removed features (Cloud AI, JEV, agents), dropped by name. Other top-level keys are the app's.</summary>
    private static readonly string[] RemovedSections = ["privacy", "jev", "agents", "fastModel"];

    public InboxPreferences Inbox { get; init; } = new();

    /// <summary>The global review defaults; repositories override them in their own files (see ReviewSettingsStore).</summary>
    public ReviewSettings Review { get; init; } = new();

    public static string PathIn(string dataDirectory) => ReviewDataPaths.SettingsIn(dataDirectory);

    /// <summary>Missing or unreadable settings fall back to the safe defaults rather than stopping the engine.</summary>
    public static EngineSettings Load(string dataDirectory)
    {
        string path = PathIn(dataDirectory);
        try
        {
            return File.Exists(path)
                ? (JsonSerializer.Deserialize<EngineSettings>(File.ReadAllText(path), Json) ?? new()).Normalised()
                : new();
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            return new();
        }
    }

    /// <summary>
    /// Loads the settings and, when the file holds keys this version doesn't know (the removed Cloud AI, JEV, agents
    /// and peer-pattern settings), writes it back without them. Returns the settings either way.
    /// </summary>
    public static EngineSettings LoadAndDropUnknownKeys(string dataDirectory)
    {
        EngineSettings settings = Load(dataDirectory);
        try
        {
            string path = PathIn(dataDirectory);
            if (File.Exists(path) && HasUnknownKeys(File.ReadAllText(path)))
            {
                settings.Save(dataDirectory);
            }
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            // Best effort: unknown keys are ignored on load anyway.
        }

        return settings;
    }

    /// <summary>True when the JSON has a removed section, or a key the engine's sections don't know.</summary>
    public static bool HasUnknownKeys(string json)
    {
        if (JsonNode.Parse(json, documentOptions: new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true }) is not JsonObject root)
        {
            return false;
        }

        foreach ((string? section, JsonNode? value) in root)
        {
            if (RemovedSections.Contains(section, StringComparer.OrdinalIgnoreCase))
            {
                return true;
            }

            if (!KnownKeys.TryGetValue(section, out string[]? keys))
            {
                continue;
            }

            if (value is JsonObject obj && obj.Any(kv => !keys.Contains(kv.Key, StringComparer.OrdinalIgnoreCase)))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>Hand-edited JSON can contain null sections or values outside the ranges the settings UI permits.</summary>
    private EngineSettings Normalised()
    {
        ReviewSettings review = Review ?? new ReviewSettings();
        InboxPreferences inbox = Inbox ?? new InboxPreferences();
        return this with
        {
            Inbox = inbox with
            {
                WatchedRepositories = inbox.WatchedRepositories ?? [],
                SavedViews = [.. (inbox.SavedViews ?? []).Where(v => v is not null && !string.IsNullOrWhiteSpace(v.Name))
                    .Select(v => new SavedInboxViewPreference(v.Name.Trim(), v.Query?.Trim() ?? ""))
                    .DistinctBy(v => v.Name, StringComparer.OrdinalIgnoreCase)],
            },
            Review = review with
            {
                MechanicalPaths = Clean(review.MechanicalPaths),
                SkippedPaths = Clean(review.SkippedPaths),
            },
        };
    }

    private static List<string> Clean(IEnumerable<string>? entries) =>
        [.. (entries ?? []).Where(e => !string.IsNullOrWhiteSpace(e)).Select(e => e.Trim()).Distinct(StringComparer.Ordinal)];

    /// <summary>Replaces the engine's sections in the shared file (and drops removed ones); the app's keys stay.</summary>
    public void Save(string dataDirectory) =>
        SharedSettingsFile.Update(PathIn(dataDirectory), root =>
        {
            foreach (string section in KnownKeys.Keys.Concat(RemovedSections))
            {
                SharedSettingsFile.RemoveKey(root, section);
            }

            root[nameof(Inbox)] = JsonSerializer.SerializeToNode(Inbox, Json);
            root[nameof(Review)] = JsonSerializer.SerializeToNode(Review, Json);
        });
}
