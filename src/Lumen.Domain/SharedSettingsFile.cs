using System.Text.Json;
using System.Text.Json.Nodes;

namespace Lumen.Domain;

/// <summary>
/// The one settings file the app and the engine share. Each process owns some top-level keys (the app its
/// preferences, the engine <c>Inbox</c> and <c>Review</c>) and changes only those: it reads the file, replaces its
/// keys and swaps the result in, inside a named mutex, so neither writer drops the other's keys.
/// </summary>
public static class SharedSettingsFile
{
    private const string MutexName = @"Local\Sagaro.Review.Settings";

    private static readonly TimeSpan LockTimeout = TimeSpan.FromSeconds(5);

    private static readonly JsonDocumentOptions ReadOptions = new()
    {
        CommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };

    private static readonly JsonSerializerOptions WriteOptions = new() { WriteIndented = true };

    /// <summary>The file's top-level object; empty when the file is missing or isn't a JSON object.</summary>
    public static JsonObject Read(string path)
    {
        try
        {
            return File.Exists(path) && JsonNode.Parse(File.ReadAllText(path), documentOptions: ReadOptions) is JsonObject root
                ? root
                : [];
        }
        catch (JsonException)
        {
            return [];
        }
    }

    /// <summary>Reads the file, lets <paramref name="change"/> replace the caller's keys, and writes it back whole.</summary>
    public static void Update(string path, Action<JsonObject> change)
    {
        ArgumentNullException.ThrowIfNull(change);
        using Mutex mutex = new(initiallyOwned: false, MutexName);
        bool owned;
        try
        {
            owned = mutex.WaitOne(LockTimeout);
        }
        catch (AbandonedMutexException)
        {
            // The other process died holding the lock; the file is still whole, because writes are swapped in.
            owned = true;
        }

        try
        {
            JsonObject root = Read(path);
            change(root);
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
            string temporary = path + ".tmp";
            File.WriteAllText(temporary, root.ToJsonString(WriteOptions));
            File.Move(temporary, path, overwrite: true);
        }
        finally
        {
            if (owned)
            {
                mutex.ReleaseMutex();
            }
        }
    }

    /// <summary>Removes every key equal to <paramref name="key"/> ignoring case, so a renamed casing doesn't linger.</summary>
    public static void RemoveKey(JsonObject root, string key)
    {
        ArgumentNullException.ThrowIfNull(root);
        foreach (string existing in root.Select(kv => kv.Key).Where(k => string.Equals(k, key, StringComparison.OrdinalIgnoreCase)).ToList())
        {
            root.Remove(existing);
        }
    }
}
