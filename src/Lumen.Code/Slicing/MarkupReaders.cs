using System.Text.Json;
using System.Text.RegularExpressions;

namespace Lumen.Code.Slicing;

public static partial class MarkupReaders
{
    /// <summary>A backstop: a pattern that still runs this long on one file gives up, and the file keeps what else was read.</summary>
    private const int MatchTimeoutMilliseconds = 2_000;

    /// <summary>bundleconfig.json / compilerconfig.json: an array of { outputFileName|outputFile, inputFiles|inputFile }.</summary>
    public static BuildConfigFile ReadBuildConfig(string path, string text)
    {
        List<BuildOutput> outputs = new();
        using JsonDocument json = System.Text.Json.JsonDocument.Parse(text, new System.Text.Json.JsonDocumentOptions { CommentHandling = System.Text.Json.JsonCommentHandling.Skip, AllowTrailingCommas = true });
        if (json.RootElement.ValueKind != System.Text.Json.JsonValueKind.Array)
        {
            return new BuildConfigFile(path);
        }

        string[] lines = Lines(text);
        foreach (JsonElement entry in json.RootElement.EnumerateArray().Where(e => e.ValueKind == System.Text.Json.JsonValueKind.Object))
        {
            string? output = null;
            List<string> inputs = new();
            foreach (JsonProperty property in entry.EnumerateObject())
            {
                if (property.Name is "outputFileName" or "outputFile" && property.Value.ValueKind == System.Text.Json.JsonValueKind.String)
                {
                    output = property.Value.GetString();
                }
                else if (property.Name is "inputFiles" or "inputFile")
                {
                    inputs.AddRange(property.Value.ValueKind == System.Text.Json.JsonValueKind.Array
                        ? property.Value.EnumerateArray().Where(v => v.ValueKind == System.Text.Json.JsonValueKind.String).Select(v => v.GetString()!)
                        : property.Value.ValueKind == System.Text.Json.JsonValueKind.String ? [property.Value.GetString()!] : []);
                }
            }

            if (output is { Length: > 0 } && inputs.Count > 0)
            {
                int line = Array.FindIndex(lines, l => l.Contains(output, StringComparison.Ordinal)) + 1;
                outputs.Add(new BuildOutput(output.Replace('\\', '/'), [.. inputs.Select(i => i.Replace('\\', '/'))], line));
            }
        }

        return new BuildConfigFile(path) { Outputs = outputs };
    }

    public static WebFormsFile ReadWebForms(string path, string text)
    {
        string[] lines = Lines(text);
        Match directive = WebFormsDirective().Match(text);
        string? Attr(string name) => directive.Success && Regex.Match(directive.Value, name + "\\s*=\\s*\"(?<v>[^\"]+)\"", RegexOptions.IgnoreCase) is { Success: true } m ? m.Groups["v"].Value : null;
        return new WebFormsFile(path)
        {
            CodeBehind = Attr("CodeBehind") ?? Attr("CodeFile"),
            Inherits = Attr("Inherits"),
            MasterPage = Attr("MasterPageFile"),
            MasterPageLine = directive.Success ? LineOf(text, directive.Index) : 0,
            Registers = Find(lines, RegisterSrc(), "src"),
            Scripts = Find(lines, ScriptSrc(), "src").Concat(Find(lines, ScriptReference(), "src")).Concat(Find(lines, StylesheetHref(), "href")).ToList(),
        };
    }

    /// <summary>1-based line of a character offset.</summary>
    private static int LineOf(string text, int offset)
    {
        int line = 1;
        for (int i = 0; i < offset && i < text.Length; i++)
        {
            if (text[i] == '\n')
            {
                line++;
            }
        }

        return line;
    }

    private static string[] Lines(string text) => text.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');

    private static List<MarkupRef> Find(string[] lines, Regex pattern, string group)
    {
        List<MarkupRef> found = new();
        for (int i = 0; i < lines.Length; i++)
        {
            foreach (Match m in pattern.Matches(lines[i]))
            {
                found.Add(new MarkupRef(m.Groups[group].Value, i + 1));
            }
        }

        return found;
    }

    /// <summary>"cart-summary" → "CartSummary".</summary>
    public static string Pascal(string kebab) =>
        string.Concat(kebab.Replace("vc:", "", StringComparison.Ordinal).Split('-', StringSplitOptions.RemoveEmptyEntries).Select(p => char.ToUpperInvariant(p[0]) + p[1..]));

    [GeneratedRegex(@"<script\b[^>]*\bsrc\s*=\s*\\?[""'](?<src>[^""'\\]+)\\?[""']", RegexOptions.IgnoreCase | RegexOptions.NonBacktracking, MatchTimeoutMilliseconds)]
    private static partial Regex ScriptSrc();

    [GeneratedRegex(@"<link\b[^>]*\bhref\s*=\s*""(?<href>[^""]+\.css)""", RegexOptions.IgnoreCase | RegexOptions.NonBacktracking, MatchTimeoutMilliseconds)]
    private static partial Regex StylesheetHref();

    [GeneratedRegex(@"(?:\$\.(?:post|get|getJSON|ajax)|fetch|\burl\s*:)\s*\(?\s*(?<q>['""`])(?<url>[^'""`]+)\k<q>")]
    private static partial Regex AjaxLiteral();

    [GeneratedRegex(@"<%@\s*(?:Page|Control|Master)\b[^%]*%>", RegexOptions.IgnoreCase)]
    private static partial Regex WebFormsDirective();

    [GeneratedRegex(@"<%@\s*Register\b[^%]*\bSrc\s*=\s*""(?<src>[^""]+)""", RegexOptions.IgnoreCase)]
    private static partial Regex RegisterSrc();

    /// <summary><c>&lt;asp:ScriptReference Path="~/Scripts/orders.js" /&gt;</c> inside a ScriptManager.</summary>
    [GeneratedRegex(@"<asp:ScriptReference\b[^>]*\bPath\s*=\s*""(?<src>[^""]+)""", RegexOptions.IgnoreCase)]
    private static partial Regex ScriptReference();
}
