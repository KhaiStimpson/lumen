using System.Text.RegularExpressions;
using Lumen.Code.Flags.Scripts;
using Lumen.Domain;

namespace Lumen.Code.Flags;

/// <summary>
/// A secret in a <c>VITE_</c> variable, where one is set: <c>.env</c> files, pipelines, compose files and Dockerfiles.
/// Where TypeScript reads one is found by <see cref="Scripts.ScriptDetector"/>.
/// </summary>
public sealed partial class SecretExposedDetector : IRedFlagDetector
{
    public IEnumerable<RedFlag> Detect(FlagFile file, FlagContext context)
    {
        if (!SetsVariables(Path.GetFileName(file.Path)))
        {
            yield break;
        }

        // A variable that was there and got another value isn't newly exposed.
        HashSet<string> before = file.Removed.SelectMany(l => Names(l.Text)).ToHashSet(StringComparer.Ordinal);
        foreach (DiffLine line in file.Added)
        {
            foreach (string name in Names(line.Text).Where(n => !before.Contains(n)))
            {
                // The name instead of the line: the value stays out of what is stored.
                yield return new RedFlag(FlagKind.SecretExposed, file.Path, DiffSide.Right, line.NewNumber!.Value, SecretNames.Message(name)) { NormalisedLine = name };
            }
        }
    }

    private static bool SetsVariables(string name) =>
        name.StartsWith(".env", StringComparison.OrdinalIgnoreCase) || name.EndsWith(".env", StringComparison.OrdinalIgnoreCase)
        || name.EndsWith(".yml", StringComparison.OrdinalIgnoreCase) || name.EndsWith(".yaml", StringComparison.OrdinalIgnoreCase)
        || name.Contains("Dockerfile", StringComparison.OrdinalIgnoreCase);

    private static IEnumerable<string> Names(string line) =>
        line.TrimStart().StartsWith('#') ? [] : Variable().Matches(line).Select(m => m.Value).Where(SecretNames.IsExposed).Distinct(StringComparer.Ordinal);

    // Where one is given a value: "NAME=", "NAME:", "ARG NAME". On the other side of the "=" it would be a value.
    [GeneratedRegex(@"(?<!=\s*[""']?)\bVITE_\w+\b(?=[""']?\s*[=:])|(?<=^\s*(ARG|ENV)\s+)VITE_\w+", RegexOptions.IgnoreCase)]
    private static partial Regex Variable();
}
