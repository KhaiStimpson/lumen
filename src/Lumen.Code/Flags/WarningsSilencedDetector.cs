using System.Text.RegularExpressions;
using Lumen.Domain;
using static Lumen.Code.Flags.RedFlags;

namespace Lumen.Code.Flags;

/// <summary>Warnings silenced: <c>#pragma warning disable</c>, <c>[SuppressMessage]</c>, <c>NoWarn</c>, analyser severity lowered in .editorconfig.</summary>
public sealed partial class WarningsSilencedDetector : IRedFlagDetector
{
    public IEnumerable<RedFlag> Detect(FlagFile file, FlagContext context)
    {
        string name = Path.GetFileName(file.Path);
        foreach (DiffLine line in file.AddedCode)
        {
            bool silenced = (file.IsCSharp && (Pragma().IsMatch(line.Text) || line.Text.Contains("SuppressMessage", StringComparison.Ordinal)))
                || (name.Equals(".editorconfig", StringComparison.OrdinalIgnoreCase) && Severity().IsMatch(line.Text))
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

    [GeneratedRegex(@"^\s*#\s*pragma\s+warning\s+disable")]
    private static partial Regex Pragma();

    [GeneratedRegex(@"severity\s*=\s*(none|silent|suggestion)\b", RegexOptions.IgnoreCase)]
    private static partial Regex Severity();
}
