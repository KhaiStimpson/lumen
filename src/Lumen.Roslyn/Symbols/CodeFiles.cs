using Microsoft.CodeAnalysis;

namespace Lumen.Roslyn.Symbols;

/// <summary>
/// The files a workspace is built from: every path at one side of the review, and a way to read several at once.
/// <see cref="RootPath"/> is only used to find assemblies an old-style project names by hint path, in a clone on this
/// machine; it is empty for a pull request, whose files are not on disk.
/// </summary>
public sealed record CodeFiles(
    string RootPath,
    IReadOnlyList<string> Paths,
    Func<IReadOnlyList<string>, CancellationToken, Task<IReadOnlyDictionary<string, string>>> ReadAsync)
{
    /// <summary>
    /// Reads files of the side as bytes: the assemblies an old-style project names by hint path, when the repository
    /// holds them. Without it those are only found on disk under <see cref="RootPath"/>, or in the NuGet cache.
    /// </summary>
    public Func<IReadOnlyList<string>, CancellationToken, Task<IReadOnlyDictionary<string, byte[]>>>? ReadBytesAsync { get; init; }

    /// <summary>Every file under a directory except .git (for tests and tools; the engine reads through the checkout).</summary>
    public static CodeFiles FromDirectory(string root)
    {
        root = Path.GetFullPath(root);
        List<string> paths = Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories)
            .Select(f => Path.GetRelativePath(root, f).Replace('\\', '/'))
            .Where(f => !f.StartsWith(".git/", StringComparison.Ordinal))
            .ToList();
        return new CodeFiles(root, paths, async (wanted, ct) =>
        {
            Dictionary<string, string> texts = new(StringComparer.Ordinal);
            foreach (string path in wanted)
            {
                ct.ThrowIfCancellationRequested();
                try
                {
                    texts[path] = await File.ReadAllTextAsync(Path.Combine(root, path), ct).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                }
            }

            return texts;
        });
    }
}
