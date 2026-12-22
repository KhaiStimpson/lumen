using System.Text.RegularExpressions;
using Lumen.Domain;
using static Lumen.Code.Flags.RedFlags;

namespace Lumen.Code.Flags;

/// <summary>Warnings silenced: <c>#pragma warning disable</c>, <c>[SuppressMessage]</c>, <c>NoWarn</c>, analyser severity lowered in .editorconfig, a rule turned off in an ESLint config.</summary>
public sealed partial class WarningsSilencedDetector : IRedFlagDetector
{
    /// <summary>A longer line in a lint config isn't one a person wrote, and the pattern would take too long on it.</summary>
    private const int MaxRuleChars = 1000;

    public IEnumerable<RedFlag> Detect(FlagFile file, FlagContext context)
    {
        string name = Path.GetFileName(file.Path);
        foreach (DiffLine line in file.AddedCode)
        {
            bool silenced = (file.IsCSharp && (Pragma().IsMatch(line.Text) || line.Text.Contains("SuppressMessage", StringComparison.Ordinal)))
                || (name.Equals(".editorconfig", StringComparison.OrdinalIgnoreCase) && Severity().IsMatch(line.Text))
                || (IsLintConfig(name) && line.Text.Length <= MaxRuleChars && RuleOff().IsMatch(line.Text) && !file.Removed.Any(r => r.Text.Length <= MaxRuleChars && RuleOff().Match(r.Text).Value == RuleOff().Match(line.Text).Value))
                || (IsBuildFile(file.Path) && line.Text.Contains("<NoWarn>", StringComparison.Ordinal));
            if (silenced)
            {
                yield return new RedFlag(FlagKind.WarningsSilenced, file.Path, DiffSide.Right, line.NewNumber!.Value, $"Warnings silenced: {InlineCode(line.Text)}.");
            }
        }
    }

    public static bool IsBuildFile(string path)
    {
        string name = Path.GetFileName(path);
        return name.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase) || name.EndsWith(".props", StringComparison.OrdinalIgnoreCase)
            || name.EndsWith(".targets", StringComparison.OrdinalIgnoreCase) || name.EndsWith(".vbproj", StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsLintConfig(string name) =>
        name.StartsWith(".eslintrc", StringComparison.OrdinalIgnoreCase) || name.StartsWith("eslint.config.", StringComparison.OrdinalIgnoreCase)
        || name.Equals(".oxlintrc.json", StringComparison.OrdinalIgnoreCase) || name is "biome.json" or "biome.jsonc";

    // A 0 also turns a rule off, but is as often an option's value.
    [GeneratedRegex(@"[""']?[\w@/-]+[""']?\s*:\s*\[?\s*[""']?off\b", RegexOptions.IgnoreCase)]
    private static partial Regex RuleOff();

    [GeneratedRegex(@"^\s*#\s*pragma\s+warning\s+disable")]
    private static partial Regex Pragma();

    [GeneratedRegex(@"severity\s*=\s*(none|silent|suggestion)\b", RegexOptions.IgnoreCase)]
    private static partial Regex Severity();
}
