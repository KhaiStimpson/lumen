using Lumen.Roslyn.Slicing;
using Lumen.TestSupport;

namespace Lumen.Analysis.Tests.Slicing;

/// <summary>Reads the Razor Pages fixture's base or head tree from disk as repository-relative sources.</summary>
internal static class FixtureSources
{
    public static IEnumerable<KeyValuePair<string, string>> Read(string tree)
    {
        string root = Path.Combine(FixtureRepository.FixtureDirectory, tree);
        foreach (string file in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories))
        {
            string relative = Path.GetRelativePath(root, file).Replace('\\', '/');
            yield return new(relative, RepositoryIndex.IsIndexed(relative) ? File.ReadAllText(file) : "");
        }
    }

    public static RepositoryIndex Index(string tree) => RepositoryIndex.Build(Read(tree));
}
