using System.Text.RegularExpressions;
using Lumen.Domain;
using Microsoft.CodeAnalysis;
using static Lumen.Code.Flags.RedFlags;

namespace Lumen.Code.Flags;

/// <summary>
/// Dependencies and build: a NuGet package added or upgraded, a new CDN <c>&lt;script src&gt;</c>, other project or
/// <c>Directory.Build.*</c> changes, and pipeline YAML.
/// </summary>
public sealed partial class DependenciesDetector : IRedFlagDetector
{
    public IEnumerable<RedFlag> Detect(FlagFile file, FlagContext context)
    {
        if (WarningsSilencedDetector.IsBuildFile(file.Path))
        {
            // A package can be listed once per target framework: its versions pair up in order.
            Dictionary<string, Queue<string>> removedPackages = file.Removed.Select(l => Package().Match(l.Text)).Where(m => m.Success)
                .GroupBy(m => m.Groups["id"].Value, m => m.Groups["v"].Value, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => new Queue<string>(g), StringComparer.OrdinalIgnoreCase);
            bool other = false;
            foreach (DiffLine line in file.AddedCode)
            {
                if (Package().Match(line.Text) is { Success: true } package)
                {
                    string id = package.Groups["id"].Value;
                    string version = package.Groups["v"].Value;
                    yield return removedPackages.TryGetValue(id, out Queue<string>? versions) && (versions.Count > 1 ? versions.Dequeue() : versions.Peek()) is { } was
                        ? new RedFlag(FlagKind.DependenciesAndBuild, file.Path, DiffSide.Right, line.NewNumber!.Value, $"Package `{id}` upgraded: {was} → {version}.")
                        : new RedFlag(FlagKind.DependenciesAndBuild, file.Path, DiffSide.Right, line.NewNumber!.Value, $"Package `{id}` {version} added.");
                }
                else if (!other && !string.IsNullOrWhiteSpace(line.Text) && !line.Text.Contains("<NoWarn>", StringComparison.Ordinal))
                {
                    other = true;
                    yield return new RedFlag(FlagKind.DependenciesAndBuild, file.Path, DiffSide.Right, line.NewNumber!.Value, $"Build file changed: {InlineCode(line.Text)}.");
                }
            }

            yield break;
        }

        if (IsPipeline(file.Path) && file.File.Hunks.SelectMany(h => h.Lines).FirstOrDefault(l => l.Kind != DiffLineKind.Context && !string.IsNullOrWhiteSpace(l.Text)) is { } first)
        {
            yield return first.Kind == DiffLineKind.Added
                ? new RedFlag(FlagKind.DependenciesAndBuild, file.Path, DiffSide.Right, first.NewNumber!.Value, "Pipeline changed.")
                : new RedFlag(FlagKind.DependenciesAndBuild, file.Path, DiffSide.Left, first.OldNumber!.Value, "Pipeline changed.");
            yield break;
        }

        if (IsMarkup(file.Path))
        {
            foreach (DiffLine line in file.AddedCode.Where(l => CdnScript().IsMatch(l.Text)))
            {
                yield return new RedFlag(FlagKind.DependenciesAndBuild, file.Path, DiffSide.Right, line.NewNumber!.Value, $"Script loaded from another site: `{CdnScript().Match(line.Text).Groups["src"].Value}`.");
            }
        }
    }

    public static bool IsPipeline(string path) =>
        Regex.IsMatch(path, @"(^|/)(\.github/workflows/[^/]+|azure-pipelines[^/]*|\.gitlab-ci|bitbucket-pipelines|[^/]*\.pipeline)\.ya?ml$", RegexOptions.IgnoreCase);

    [GeneratedRegex(@"<Package(Reference|Version)\s+(Include|Update)\s*=\s*""(?<id>[^""]+)""[^>]*?Version\s*=\s*""(?<v>[^""]+)""", RegexOptions.IgnoreCase)]
    private static partial Regex Package();

    [GeneratedRegex(@"<script[^>]+src\s*=\s*[""'](?<src>(https?:)?//[^""']+)[""']", RegexOptions.IgnoreCase)]
    private static partial Regex CdnScript();
}
