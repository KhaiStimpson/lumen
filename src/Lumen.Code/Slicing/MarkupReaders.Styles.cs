using System.Text;
using System.Text.RegularExpressions;

namespace Lumen.Code.Slicing;

public static partial class MarkupReaders
{
    public static StyleFile ReadStyle(string path, string text)
    {
        string[] lines = Lines(StripCssComments(text));
        List<MarkupRef> imports = new();
        List<MarkupRef> ids = new();
        for (int i = 0; i < lines.Length; i++)
        {
            string line = lines[i];
            string trimmed = line.TrimStart();
            if (trimmed.StartsWith("//", StringComparison.Ordinal))
            {
                continue;
            }

            Match at = StyleImport().Match(line);
            if (at.Success)
            {
                // `@import 'a', 'b';` imports both; `url(...)` is the plain-CSS form.
                foreach (Match target in StyleImportTarget().Matches(line[(at.Index + at.Length)..]))
                {
                    string value = target.Groups["q"].Success ? target.Groups["q"].Value : target.Groups["u"].Value;
                    if (value.Length > 0 && !value.Contains("://", StringComparison.Ordinal) && !value.StartsWith("//", StringComparison.Ordinal) && !value.StartsWith("sass:", StringComparison.Ordinal))
                    {
                        imports.Add(new MarkupRef(value, i + 1));
                    }
                }

                continue;
            }

            // One selector of a list split over lines: `#order-lines,` with no declaration on it.
            if (trimmed.EndsWith(',') && !trimmed.Contains(';', StringComparison.Ordinal) && !trimmed.Contains('{', StringComparison.Ordinal) && !trimmed.StartsWith('@') && !trimmed.Contains("#{", StringComparison.Ordinal)
                && !trimmed.Contains(": ", StringComparison.Ordinal))
            {
                ids.AddRange(SelectorIds(trimmed, i + 1));
                continue;
            }

            // A selector is the text before a `{`, back to the previous `;`, `{` or `}`: declarations never reach it.
            int start = 0;
            for (int brace = line.IndexOf('{', StringComparison.Ordinal); brace >= 0; brace = line.IndexOf('{', brace + 1))
            {
                int from = Math.Max(start, line.LastIndexOfAny([';', '{', '}'], Math.Max(0, brace - 1)) + 1);
                string selector = line[Math.Min(from, brace)..brace];
                if (!selector.TrimStart().StartsWith('@') && !selector.Contains("#{", StringComparison.Ordinal))
                {
                    ids.AddRange(SelectorIds(selector, i + 1));
                }

                start = brace + 1;
            }
        }

        return new StyleFile(path) { Imports = imports, IdSelectors = ids };
    }

    /// <summary>Ids in a selector; a name that could be a hex colour (<c>#fff</c>, <c>#facade</c>) is left out.</summary>
    private static IEnumerable<MarkupRef> SelectorIds(string selector, int line) =>
        SelectorId().Matches(selector).Select(m => m.Groups["id"].Value)
            .Where(id => !(id.Length is 3 or 4 or 6 or 8 && id.All(char.IsAsciiHexDigit)))
            .Select(id => new MarkupRef(id, line));

    /// <summary>Block comments blanked out (line breaks kept, so line numbers hold); an unclosed one runs to the end.</summary>
    private static string StripCssComments(string text)
    {
        int open = text.IndexOf("/*", StringComparison.Ordinal);
        if (open < 0)
        {
            return text;
        }

        StringBuilder result = new(text.Length);
        int copied = 0;
        while (open >= 0)
        {
            int close = text.IndexOf("*/", open + 2, StringComparison.Ordinal);
            int end = close < 0 ? text.Length : close + 2;
            result.Append(text, copied, open - copied);
            foreach (char c in text.AsSpan(open, end - open))
            {
                if (c == '\n')
                {
                    result.Append('\n');
                }
            }

            copied = end;
            open = end < text.Length ? text.IndexOf("/*", end, StringComparison.Ordinal) : -1;
        }

        return result.Append(text, copied, text.Length - copied).ToString();
    }

    [GeneratedRegex(@"^\s*@(?:use|forward|import)\b")]
    private static partial Regex StyleImport();

    [GeneratedRegex(@"['""](?<q>[^'""]+)['""]|url\(\s*['""]?(?<u>[^'""\)\s]+)")]
    private static partial Regex StyleImportTarget();

    // `#id` not followed by more name characters; `#{…}` (Sass interpolation) is skipped by the caller.
    [GeneratedRegex(@"#(?<id>[A-Za-z][\w\-]*)")]
    private static partial Regex SelectorId();
}
