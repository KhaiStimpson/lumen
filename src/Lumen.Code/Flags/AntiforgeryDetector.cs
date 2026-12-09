using System.Text.RegularExpressions;
using Lumen.Domain;
using Microsoft.CodeAnalysis;
using static Lumen.Code.Flags.RedFlags;

namespace Lumen.Code.Flags;

/// <summary>
/// Antiforgery off: <c>[IgnoreAntiforgeryToken]</c>, <c>asp-antiforgery="false"</c>, the convention filter in
/// Program.cs, and a jQuery POST that sends neither a serialised form nor the token header.
/// </summary>
public sealed partial class AntiforgeryDetector : IRedFlagDetector
{
    public IEnumerable<RedFlag> Detect(FlagFile file, FlagContext context)
    {
        foreach (DiffLine line in file.AddedCode)
        {
            if ((file.IsCSharp && line.Text.Contains("IgnoreAntiforgeryToken", StringComparison.Ordinal))
                || (IsMarkup(file.Path) && AspOff().IsMatch(line.Text)))
            {
                yield return new RedFlag(FlagKind.AntiforgeryOff, file.Path, DiffSide.Right, line.NewNumber!.Value, $"Antiforgery validation turned off: {InlineCode(line.Text)}.");
            }
        }

        if (!HasScript(file.Path) || file.HeadText is not { } head)
        {
            yield break;
        }

        HashSet<int> added = file.Added.Select(l => l.NewNumber!.Value).ToHashSet();
        bool fileHasToken = head.Contains("RequestVerificationToken", StringComparison.Ordinal);
        foreach (Match call in Post().Matches(head))
        {
            int line = LineAt(head, call.Index);
            if (!added.Contains(line) || IsCommentLine(LineText(head, line)))
            {
                continue;
            }

            string text = CallText(head, call.Index + call.Length - 1);
            bool isPost = call.Value.Contains("post", StringComparison.OrdinalIgnoreCase) || PostType().IsMatch(text);
            bool sendsForm = text.Contains("serialize", StringComparison.Ordinal) || text.Contains("FormData", StringComparison.Ordinal);
            bool sendsToken = text.Contains("RequestVerificationToken", StringComparison.Ordinal) || (fileHasToken && text.Contains("headers", StringComparison.Ordinal));
            if (isPost && !sendsForm && !sendsToken)
            {
                yield return new RedFlag(FlagKind.AntiforgeryOff, file.Path, DiffSide.Right, line,
                    "jQuery POST sends neither a serialised form nor a `RequestVerificationToken` header.");
            }
        }
    }

    [GeneratedRegex(@"asp-antiforgery\s*=\s*""false""", RegexOptions.IgnoreCase)]
    private static partial Regex AspOff();

    [GeneratedRegex(@"\$\.(post|ajax)\s*\(")]
    private static partial Regex Post();

    [GeneratedRegex(@"(type|method)\s*:\s*['""]post['""]", RegexOptions.IgnoreCase)]
    private static partial Regex PostType();
}
