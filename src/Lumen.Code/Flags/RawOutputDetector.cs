using System.Text.RegularExpressions;
using Lumen.Domain;
using Microsoft.CodeAnalysis;
using static Lumen.Code.Flags.RedFlags;

namespace Lumen.Code.Flags;

/// <summary>Raw output: <c>@Html.Raw</c>, <c>new HtmlString(</c>, and jQuery <c>.html(</c>/<c>.append(</c>/<c>$(…)</c> built by concatenation.</summary>
public sealed partial class RawOutputDetector : IRedFlagDetector
{
    public IEnumerable<RedFlag> Detect(FlagFile file, FlagContext context)
    {
        foreach (DiffLine line in file.AddedCode)
        {
            if ((IsMarkup(file.Path) || file.IsCSharp) && (RazorRaw().Match(line.Text) is { Success: true } raw))
            {
                yield return new RedFlag(FlagKind.RawOutput, file.Path, DiffSide.Right, line.NewNumber!.Value, $"{InlineCode(raw.Value)} writes without encoding.");
            }
        }

        if (!HasScript(file.Path) || file.HeadText is not { } head)
        {
            yield break;
        }

        HashSet<int> added = file.Added.Select(l => l.NewNumber!.Value).ToHashSet();
        foreach (Match call in JQueryInsert().Matches(head))
        {
            int line = LineAt(head, call.Index);
            if (!added.Contains(line) || IsCommentLine(LineText(head, line)))
            {
                continue;
            }

            string argument = CallText(head, call.Index + call.Length - 1);
            if (BuiltMarkup(argument))
            {
                string method = call.Groups["m"].Success ? "." + call.Groups["m"].Value + "(" : "$(";
                yield return new RedFlag(FlagKind.RawOutput, file.Path, DiffSide.Right, line, $"`{method}` is given markup built by concatenation.");
            }
        }
    }

    /// <summary>A string with a tag in it, joined to something with <c>+</c> or a template literal with <c>${…}</c>.</summary>
    private static bool BuiltMarkup(string argument) =>
        (Tag().IsMatch(argument) && Concatenated().IsMatch(argument)) || TemplateMarkup().IsMatch(argument);

    [GeneratedRegex(@"@?Html\.Raw\s*\(|new\s+(Microsoft\.AspNetCore\.Html\.)?HtmlString\s*\(")]
    private static partial Regex RazorRaw();

    [GeneratedRegex(@"\.(?<m>html|append|prepend|after|before|replaceWith)\s*\(|\$\s*\(")]
    private static partial Regex JQueryInsert();

    [GeneratedRegex(@"['""][^'""]*<\w")]
    private static partial Regex Tag();

    [GeneratedRegex(@"['""]\s*\+|\+\s*['""]")]
    private static partial Regex Concatenated();

    [GeneratedRegex(@"`[^`]*<\w[^`]*\$\{[^`]*`")]
    private static partial Regex TemplateMarkup();
}
