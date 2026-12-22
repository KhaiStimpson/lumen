using System.Text.RegularExpressions;
using Lumen.Code.Symbols;

namespace Lumen.Code.TypeScript.Navigation;

/// <summary>Reads a <c>/** … */</c> comment: its text, <c>@param</c> and <c>@returns</c>. Other tags are left out.</summary>
internal static partial class TsDoc
{
    private const int MaxChars = 5000;

    public static DocComment Read(string comment)
    {
        if (comment.Length < 5)
        {
            return DocComment.Empty;
        }

        comment = comment.Length > MaxChars ? comment[..MaxChars] : comment[3..^2];
        List<string> summary = [];
        List<KeyValuePair<string, string>> parameters = [];
        string returns = "";
        string remarks = "";
        string tag = "";
        List<string> text = summary;
        foreach (string raw in comment.Split('\n'))
        {
            string line = raw.Trim().TrimStart('*').Trim();
            if (line.StartsWith('@'))
            {
                Close();
                tag = line.Split(' ', 2)[0];
                text = [line[tag.Length..].Trim()];
                continue;
            }

            text.Add(line);
        }

        Close();
        return new DocComment(Joined(summary), parameters, [], returns, remarks);

        void Close()
        {
            string body = tag.Length == 0 ? "" : Type().Replace(Joined(text), "");
            switch (tag)
            {
                case "@param" when Parameter().Match(body) is { Success: true } match:
                    parameters.Add(KeyValuePair.Create(match.Groups["name"].Value, match.Groups["text"].Value));
                    break;
                case "@returns" or "@return":
                    returns = body;
                    break;
                case "@remarks":
                    remarks = body;
                    break;
                case "@description":
                    summary.Add(body);
                    break;
                case "@deprecated":
                    remarks = body.Length == 0 ? "Deprecated." : $"Deprecated: {body}";
                    break;
            }

            tag = "";
        }
    }

    private static string Joined(List<string> lines) => string.Join(' ', lines.Where(l => l.Length > 0));

    [GeneratedRegex(@"^\{[^}]*\}\s*")]
    private static partial Regex Type();

    [GeneratedRegex(@"^\[?(?<name>[\w.$]+)(=[^\]]*)?\]?\s*(-\s*)?(?<text>.*)$")]
    private static partial Regex Parameter();
}
