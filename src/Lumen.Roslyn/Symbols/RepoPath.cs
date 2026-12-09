using System.Text;
using System.Text.RegularExpressions;

namespace Lumen.Roslyn.Symbols;

/// <summary>Repository-relative paths with '/' separators, as the checkout lists them.</summary>
internal static class RepoPath
{
    /// <summary>Stands for the repository root inside MSBuild property values ($(MSBuildThisFileDirectory)), so paths built from them stay repository-relative.</summary>
    public const char RootMarker = '\u0001';

    public static string Normalize(string path) => path.Replace('\\', '/').TrimStart('/');

    public static string DirectoryOf(string path)
    {
        int slash = path.LastIndexOf('/');
        return slash < 0 ? "" : path[..slash];
    }

    /// <summary>Joins a directory and a relative path, folding "." and ".."; null when it climbs above the repository.</summary>
    public static string? Combine(string directory, string relative)
    {
        relative = relative.Trim().Replace('\\', '/');
        int marker = relative.LastIndexOf(RootMarker);
        if (marker >= 0)
        {
            directory = "";
            relative = relative[(marker + 1)..].TrimStart('/');
        }

        if (relative.Length == 0)
        {
            return null;
        }

        if (Path.IsPathRooted(relative) || relative.Contains(':', StringComparison.Ordinal))
        {
            return null;
        }

        List<string> parts = new List<string>(directory.Length == 0 ? [] : directory.Split('/'));
        foreach (string segment in relative.Split('/'))
        {
            switch (segment)
            {
                case "" or ".":
                    continue;
                case "..":
                    if (parts.Count == 0)
                    {
                        return null;
                    }

                    parts.RemoveAt(parts.Count - 1);
                    continue;
                default:
                    parts.Add(segment);
                    break;
            }
        }

        return string.Join('/', parts);
    }

    /// <summary>True when <paramref name="path"/> is inside <paramref name="directory"/> ("" is the repository root).</summary>
    public static bool IsUnder(string path, string directory) =>
        directory.Length == 0 || (path.Length > directory.Length && path[directory.Length] == '/' && path.StartsWith(directory, StringComparison.OrdinalIgnoreCase));

    /// <summary>Build output, dependencies and tool folders: never source.</summary>
    public static bool IsIgnored(string path) =>
        path.Split('/')[..^1].Any(s => s.ToLowerInvariant() is "bin" or "obj" or ".git" or ".vs" or "node_modules" or "packages");

    /// <summary>An MSBuild glob ("**/*.cs", "Generated\**", "Foo.cs") as a regex over repository-relative paths.</summary>
    public static Regex Glob(string directory, string pattern)
    {
        string full = Combine(directory, pattern) ?? pattern;
        StringBuilder regex = new StringBuilder("^");
        for (int i = 0; i < full.Length; i++)
        {
            char c = full[i];
            if (c == '*' && i + 1 < full.Length && full[i + 1] == '*')
            {
                // "**/" matches any number of folders, including none.
                bool slash = i + 2 < full.Length && full[i + 2] == '/';
                regex.Append(slash ? "(?:.*/)?" : ".*");
                i += slash ? 2 : 1;
            }
            else if (c == '*')
            {
                regex.Append("[^/]*");
            }
            else if (c == '?')
            {
                regex.Append("[^/]");
            }
            else
            {
                regex.Append(Regex.Escape(c.ToString()));
            }
        }

        return new Regex(regex.Append('$').ToString(), RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));
    }
}
