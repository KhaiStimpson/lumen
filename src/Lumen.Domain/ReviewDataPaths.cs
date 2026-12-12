namespace Lumen.Domain;

/// <summary>
/// Where Sagaro Review keeps its data: <c>%LOCALAPPDATA%\Sagaro\Review</c>, shared by the app and the engine.
/// Earlier versions used <c>%LOCALAPPDATA%\Lumen</c>; only its settings are read once, to migrate them.
/// </summary>
public static class ReviewDataPaths
{
    public const string SettingsFileName = "settings.json";

    public static string Root { get; } = Path.Combine(LocalApplicationData, "Sagaro", "Review");

    /// <summary>The folder earlier versions used. Nothing reads, moves or deletes it, apart from the settings migration.</summary>
    public static string LegacyRoot { get; } = Path.Combine(LocalApplicationData, "Lumen");

    public static string SettingsIn(string root) => Path.Combine(root, SettingsFileName);

    private static string LocalApplicationData => Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
}
