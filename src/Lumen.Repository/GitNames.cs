namespace Lumen.Repository;

/// <summary>What may be named to git: full commit ids, and paths inside the repository. Anything else throws.</summary>
internal static class GitNames
{
    public static string Sha(string sha) =>
        sha is { Length: 40 or 64 } && sha.All(char.IsAsciiHexDigit) ? sha : throw new ArgumentException($"'{sha}' is not a full commit SHA.", nameof(sha));

    /// <summary>The path as git spells it, with '/' separators.</summary>
    public static string Relative(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        string normalized = path.Replace('\\', '/');
        string[] segments = normalized.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (normalized.StartsWith('/') || Path.IsPathRooted(path) || normalized.Contains('\0', StringComparison.Ordinal) || segments.Any(s => s is "." or ".."))
        {
            throw new ArgumentException($"Path '{path}' must be relative to the repository root, without '.' or '..'.", nameof(path));
        }

        return string.Join('/', segments);
    }
}
