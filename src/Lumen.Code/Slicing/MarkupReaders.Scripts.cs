using System.Text;
using System.Text.RegularExpressions;
using Lumen.Code.Symbols.Web;

namespace Lumen.Code.Slicing;

public static partial class MarkupReaders
{
    public static ScriptFile ReadScript(string path, string text)
    {
        string[] lines = Lines(text);
        List<MarkupRef> literal = new();
        List<MarkupRef> built = new();
        for (int i = 0; i < lines.Length; i++)
        {
            foreach (Match m in AjaxLiteral().Matches(lines[i]))
            {
                // A literal followed by `+`, or a template with `${…}`, before its `?` is only the start of a URL built at
                // run time: the page is unknown. Values added to the query leave the page and handler literal.
                string url = m.Groups["url"].Value;
                int query = url.IndexOf('?', StringComparison.Ordinal) is var q and >= 0 ? q : url.Length;
                int hole = url.IndexOf("${", StringComparison.Ordinal);
                if ((lines[i][(m.Index + m.Length)..].TrimStart().StartsWith('+') && query == url.Length) || (hole >= 0 && hole < query))
                {
                    built.Add(new MarkupRef(UrlPattern(lines[i], m.Groups["url"].Index - 1), i + 1));
                }
                else if (url.Contains("handler=", StringComparison.OrdinalIgnoreCase) || url.StartsWith('/'))
                {
                    literal.Add(new MarkupRef(url, i + 1));
                }
            }
        }

        HashSet<int> resolvedLines = literal.Concat(built).Select(r => r.Line).ToHashSet();
        List<MarkupRef> loose = new();
        for (int i = 0; i < lines.Length; i++)
        {
            if (resolvedLines.Contains(i + 1))
            {
                continue;
            }

            foreach (Match m in AjaxCall().Matches(lines[i]))
            {
                // `$.post(url + '?handler=Save')`: the literal part still names the handler.
                string pattern = UrlPattern(lines[i], m.Index + m.Length);
                if (pattern.Trim('*').Length > 0 && (pattern.Contains("handler=", StringComparison.OrdinalIgnoreCase) || pattern.StartsWith('/')))
                {
                    built.Add(new MarkupRef(pattern, i + 1));
                }
                else
                {
                    loose.Add(new MarkupRef(m.Groups["call"].Value, i + 1));
                }
            }
        }
        return new ScriptFile(path)
        {
            AjaxUrls = literal,
            LooseAjax = loose,
            BuiltUrls = built,
            IdSelectors = ScriptIds(lines),
            Imports = ModuleImports(lines),
            Defines = GlobalDefinitions(lines),
            Uses = GlobalUses(lines),
        };
    }

    private static List<MarkupRef> GlobalDefinitions(string[] lines)
    {
        List<MarkupRef> found = new();
        for (int i = 0; i < lines.Length; i++)
        {
            Match m = GlobalDefinition().Match(lines[i]);
            if (m.Success && m.Groups["plugin"].Success)
            {
                found.Add(new MarkupRef("$.fn." + m.Groups["plugin"].Value, i + 1));
            }
            else if (m.Success && !ScriptModel.BuiltInRoots.Contains(m.Groups["name"].Value.Split('.')[0]) && !m.Groups["name"].Value.Contains(".prototype", StringComparison.Ordinal))
            {
                found.Add(new MarkupRef(m.Groups["name"].Value, i + 1));
            }
        }

        return found;
    }

    private static List<MarkupRef> GlobalUses(string[] lines)
    {
        List<MarkupRef> found = new();
        for (int i = 0; i < lines.Length; i++)
        {
            string line = lines[i];
            string trimmed = line.TrimStart();
            if (trimmed.StartsWith("//", StringComparison.Ordinal) || trimmed.StartsWith('*'))
            {
                continue;
            }

            foreach (Match m in DottedName().Matches(line))
            {
                if (!ScriptModel.BuiltInRoots.Contains(m.Groups["name"].Value.Split('.')[0]))
                {
                    found.Add(new MarkupRef(m.Groups["name"].Value, i + 1));
                }
            }

            foreach (Match m in MethodCall().Matches(line))
            {
                found.Add(new MarkupRef("$.fn." + m.Groups["name"].Value, i + 1));
            }
        }

        // The first use of each name is enough: links are per name, and a big script calls `.on(` hundreds of times.
        return [.. found.DistinctBy(r => r.Value)];
    }

    /// <summary>
    /// Element ids a script selects: <c>getElementById('x')</c>, and every <c>#x</c> in a selector passed to jQuery,
    /// <c>querySelector</c>, a traversal (<c>.find</c>, <c>.closest</c>…) or a delegated <c>.on(event, selector)</c>.
    /// </summary>
    private static List<MarkupRef> ScriptIds(string[] lines)
    {
        List<MarkupRef> found = new();
        for (int i = 0; i < lines.Length; i++)
        {
            string line = lines[i];
            if (!line.Contains('#', StringComparison.Ordinal) && !line.Contains("ById", StringComparison.Ordinal))
            {
                continue;
            }

            foreach (Match m in GetElementById().Matches(line))
            {
                found.Add(new MarkupRef(m.Groups["id"].Value, i + 1));
            }

            foreach (Match m in SelectorArgument().Matches(line))
            {
                // Colours never reach these calls (.css('color', '#fff') isn't one), so every #name is an id.
                foreach (Match id in SelectorIdToken().Matches(m.Groups["sel"].Value))
                {
                    found.Add(new MarkupRef(id.Groups["id"].Value, i + 1));
                }
            }
        }

        return found;
    }

    /// <summary>
    /// The URL expression starting at the quote at <paramref name="start"/>: string literals kept, everything between
    /// them (variables, calls, <c>${…}</c>) one <c>*</c>, up to the first <c>,</c>, <c>)</c> or <c>;</c> outside a string.
    /// </summary>
    private static string UrlPattern(string line, int start)
    {
        StringBuilder pattern = new();
        int i = start;
        while (i < line.Length && line[i] is not (',' or ')' or ';' or '}'))
        {
            char c = line[i];
            if (c is '\'' or '"' or '`')
            {
                int end = line.IndexOf(c, i + 1);
                string content = end < 0 ? line[(i + 1)..] : line[(i + 1)..end];
                pattern.Append(TemplateHole().Replace(content, "*"));
                i = end < 0 ? line.Length : end + 1;
            }
            else if (c is '+' || char.IsWhiteSpace(c))
            {
                i++;
            }
            else
            {
                int depth = 0;
                while (i < line.Length && (depth > 0 || line[i] is not (',' or ')' or ';' or '+' or '}' or '\'' or '"' or '`')))
                {
                    depth += line[i] == '(' ? 1 : line[i] == ')' ? -1 : 0;
                    i++;
                }

                if (pattern.Length == 0 || pattern[^1] != '*')
                {
                    pattern.Append('*');
                }
            }
        }

        return pattern.ToString();
    }

    /// <summary>Module specifiers that point at a file (start with ./, ../ or /), skipping comment lines.</summary>
    private static List<MarkupRef> ModuleImports(string[] lines)
    {
        List<MarkupRef> found = new();
        for (int i = 0; i < lines.Length; i++)
        {
            string line = lines[i].TrimStart();
            if (line.StartsWith("//", StringComparison.Ordinal) || line.StartsWith('*') || line.StartsWith("/*", StringComparison.Ordinal)
                || !(line.Contains("import", StringComparison.Ordinal) || line.Contains("from", StringComparison.Ordinal) || line.Contains("require", StringComparison.Ordinal)))
            {
                continue;
            }

            foreach (Match m in ModuleSpecifier().Matches(lines[i]))
            {
                string spec = m.Groups["spec"].Value;
                if ((spec.StartsWith("./", StringComparison.Ordinal) || spec.StartsWith("../", StringComparison.Ordinal) || (spec.StartsWith('/') && !spec.StartsWith("//", StringComparison.Ordinal)))
                    && !spec.Contains("${", StringComparison.Ordinal))
                {
                    found.Add(new MarkupRef(spec, i + 1));
                }
            }
        }

        return found;
    }

    [GeneratedRegex(@"(?<call>\$\.(?:post|get|getJSON|ajax)|fetch)\s*\(")]
    private static partial Regex AjaxCall();

    // `Shop.OrderLines = …`, `window.App.orders = …` (not `==`), or `$.fn.bulkSelect = …` / `jQuery.fn.x = …`.
    [GeneratedRegex(@"^\s*(?:(?:\$|jQuery)\.fn\.(?<plugin>[A-Za-z_]\w*)|(?:window\.)?(?<name>[A-Z][\w$]*(?:\.[A-Za-z_$][\w$]*)+))\s*=(?!=)")]
    private static partial Regex GlobalDefinition();

    // A dotted name under a capitalised root, not itself a member (`x.Shop.y`) or part of a longer word.
    [GeneratedRegex(@"(?<![\w$.])(?:window\.)?(?<name>[A-Z][\w$]*(?:\.[A-Za-z_$][\w$]*)+)")]
    private static partial Regex DottedName();

    // `.name(`: a method call that may be a jQuery plugin; matched against plugins some script defines.
    [GeneratedRegex(@"\.(?<name>[A-Za-z_]\w*)\(")]
    private static partial Regex MethodCall();

    [GeneratedRegex(@"\$\{[^}]*\}")]
    private static partial Regex TemplateHole();

    [GeneratedRegex(@"getElementById\(\s*['""](?<id>[A-Za-z][\w\-]*)['""]\s*\)")]
    private static partial Regex GetElementById();

    // A selector string given to jQuery, querySelector(All), a traversal or filter, or as the delegate of .on/.off/.one.
    [GeneratedRegex(@"(?:(?<![\w.])\$|\bjQuery|\bquerySelector(?:All)?|\.(?:find|closest|children|parents|parentsUntil|siblings|next|nextAll|prev|prevAll|is|not|filter|has|add)|\.(?:on|off|one|delegate)\(\s*['""][^'""]*['""]\s*,)\s*\(?\s*(?<q>['""])(?<sel>[^'""]*#[^'""]*)\k<q>")]
    private static partial Regex SelectorArgument();

    // `#id` in a selector, not inside an attribute value ([href="#x"]) or a URL.
    [GeneratedRegex(@"(?<![\w\-/=""'])#(?<id>[A-Za-z][\w\-]*)")]
    private static partial Regex SelectorIdToken();

    // import x from '…' / export { x } from '…' (also the closing line of a multi-line import), import '…', import('…'), require('…').
    [GeneratedRegex(@"(?:\bfrom\s*|^\s*import\s*|\bimport\s*\(\s*|\brequire\s*\(\s*)(?<q>['""`])(?<spec>[^'""`\s]+)\k<q>")]
    private static partial Regex ModuleSpecifier();
}
