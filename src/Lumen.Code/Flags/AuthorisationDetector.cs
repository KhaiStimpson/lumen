using System.Text.RegularExpressions;
using Lumen.Domain;
using Microsoft.CodeAnalysis;
using static Lumen.Code.Flags.RedFlags;

namespace Lumen.Code.Flags;

/// <summary>
/// Authorisation loosened: an <c>Authorize*</c> convention removed, <c>AllowAnonymousTo*</c> added, the fallback
/// policy changed, <c>[Authorize]</c> removed, or <c>[AllowAnonymous]</c> added.
/// </summary>
public sealed partial class AuthorisationDetector : IRedFlagDetector
{
    public IEnumerable<RedFlag> Detect(FlagFile file, FlagContext context)
    {
        if (!file.IsCSharp)
        {
            yield break;
        }

        foreach (DiffLine line in file.Removed.Where(l => !file.StillAdded(l.Text) && !IsCommentLine(l.Text)))
        {
            if (Convention().IsMatch(line.Text))
            {
                yield return new RedFlag(FlagKind.AuthorisationLoosened, file.Path, DiffSide.Left, line.OldNumber!.Value, $"Authorisation convention removed: {InlineCode(line.Text)}.");
            }
            else if (AuthorizeAttribute().IsMatch(line.Text))
            {
                yield return new RedFlag(FlagKind.AuthorisationLoosened, file.Path, DiffSide.Left, line.OldNumber!.Value, $"{InlineCode(line.Text)} removed.");
            }
            else if (line.Text.Contains("FallbackPolicy", StringComparison.Ordinal))
            {
                yield return new RedFlag(FlagKind.AuthorisationLoosened, file.Path, DiffSide.Left, line.OldNumber!.Value, $"Fallback policy changed: {InlineCode(line.Text)} removed.");
            }
        }

        foreach (DiffLine line in file.AddedCode)
        {
            if (line.Text.Contains("AllowAnonymousTo", StringComparison.Ordinal) || AllowAnonymous().IsMatch(line.Text))
            {
                yield return new RedFlag(FlagKind.AuthorisationLoosened, file.Path, DiffSide.Right, line.NewNumber!.Value, $"Anonymous access added: {InlineCode(line.Text)}.");
            }
            else if (line.Text.Contains("FallbackPolicy", StringComparison.Ordinal) && !file.Removed.Any(r => RedFlag.Normalise(r.Text) == RedFlag.Normalise(line.Text)))
            {
                yield return new RedFlag(FlagKind.AuthorisationLoosened, file.Path, DiffSide.Right, line.NewNumber!.Value, $"Fallback policy changed: {InlineCode(line.Text)}.");
            }
        }
    }

    [GeneratedRegex(@"\bAuthorize(Area)?(Folder|Page)\s*\(")]
    private static partial Regex Convention();

    [GeneratedRegex(@"\[\s*Authorize\b")]
    private static partial Regex AuthorizeAttribute();

    [GeneratedRegex(@"\[\s*AllowAnonymous\b")]
    private static partial Regex AllowAnonymous();
}
