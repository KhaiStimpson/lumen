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
        string fileName = Path.GetFileName(file.Path);
        bool isEnv = IsEnv(fileName);
        if (!isEnv && !SetsVariables(fileName))
        {
            yield break;
        }

        // A variable that was there and got another value isn't newly exposed.
        HashSet<string> before = file.Removed.SelectMany(l => Names(l.Text, isEnv)).ToHashSet(StringComparer.Ordinal);
        foreach (DiffLine line in file.Added)
        {
            foreach (string name in Names(line.Text, isEnv).Where(n => !before.Contains(n)))
            {
                // The name instead of the line: the value stays out of what is stored.
                yield return new RedFlag(FlagKind.SecretExposed, file.Path, DiffSide.Right, line.NewNumber!.Value, SecretNames.Message(name)) { NormalisedLine = name };
            }
        }
    }

    private static bool IsEnv(string name) => name.StartsWith(".env", StringComparison.OrdinalIgnoreCase) || name.EndsWith(".env", StringComparison.OrdinalIgnoreCase);

    private static bool SetsVariables(string name) =>
        name.EndsWith(".yml", StringComparison.OrdinalIgnoreCase) || name.EndsWith(".yaml", StringComparison.OrdinalIgnoreCase)
        || name.Contains("Dockerfile", StringComparison.OrdinalIgnoreCase);

    private static IEnumerable<string> Names(string line, bool isEnv) =>
        line.TrimStart().StartsWith('#') ? [] : (isEnv ? EnvVariable() : Variable()).Matches(line).Select(m => m.Value).Where(SecretNames.IsExposed).Distinct(StringComparer.Ordinal);

    [GeneratedRegex(@"(?<=^\s*(export\s+)?)VITE_\w+(?=\s*[=:])")]
    private static partial Regex EnvVariable();

    // Where one is given a value: "NAME=", "NAME:", "ARG NAME". On the other side of the "=" it would be a value.
    [GeneratedRegex(@"(?<!=\s*[""']?)\bVITE_\w+\b(?=[""']?\s*[=:])|(?<=^\s*(ARG|ENV)\s+)VITE_\w+", RegexOptions.IgnoreCase)]
    private static partial Regex Variable();
}
