namespace Lumen.Domain.Display;

/// <summary>The parts of a repository path ('/' separators), for display.</summary>
public static class PathNames
{
    public static string FileName(string path) => path[(path.LastIndexOf('/') + 1)..];

    /// <summary>The folders in front of the file name; empty for a file at the root.</summary>
    public static string Directory(string path) => path.LastIndexOf('/') is var slash and > 0 ? path[..slash] : "";
}
