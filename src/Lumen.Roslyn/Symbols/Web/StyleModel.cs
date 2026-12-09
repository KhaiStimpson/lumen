using System.Text;
using System.Text.RegularExpressions;

namespace Lumen.Roslyn.Symbols.Web;

/// <summary>A <c>.class</c> or <c>#id</c> in a rule's selector.</summary>
internal sealed record StyleSelector(int Start, int Length, string Name, bool IsClass);

/// <summary>A Sass or Less variable, mixin or function, defined (<c>$gap: 4px;</c>, <c>@mixin card</c>) or used.</summary>
internal sealed record StyleName(int Start, int Length, string Name, StyleNameKind Kind, bool IsDefinition);

internal enum StyleNameKind
{
    Variable,
    Mixin,
    Function,
}

/// <summary>An <c>@use</c>, <c>@forward</c> or <c>@import</c> target (the text inside the quotes).</summary>
internal sealed record StyleImportRef(int Start, int Length, string Spec);

/// <summary>
/// One stylesheet read for navigation: rules and at-rule blocks with their nesting (outline and
/// folds), the classes and ids each selector names, Sass and Less variables, mixins and functions, and imports. A
/// tolerant scanner, not a compiler: comments and strings are skipped and interpolation (<c>#{…}</c>) is never read as a
/// selector.
/// </summary>
internal sealed partial class StyleModel
{
    public List<StyleSelector> Selectors { get; } = [];

    public List<StyleName> Names { get; } = [];

    public List<StyleImportRef> Imports { get; } = [];

    public List<ScriptOutline> Outline { get; } = [];

    public List<(int Start, int End, CodeFoldKind Kind, string Label, int MinimumLines)> Folds { get; } = [];

    public static StyleModel Analyze(string text, bool sass, bool less)
    {
        StyleModel model = new StyleModel();
        string clean = Blank(text, sass || less, model);
        List<(int Start, int OutlineIndex)> stack = new List<(int Start, int OutlineIndex)>();
        int statement = 0;
        for (int i = 0; i < clean.Length; i++)
        {
            char c = clean[i];
            if (c == '#' && i + 1 < clean.Length && clean[i + 1] == '{')
            {
                // Sass interpolation: skip to its brace.
                int close = clean.IndexOf('}', i + 2);
                i = close < 0 ? clean.Length : close;
                continue;
            }

            if (c == '{')
            {
                string prelude = clean[statement..i];
                int outline = Prelude(model, text, prelude, statement, stack.Count, sass, less);
                stack.Add((i, outline));
                statement = i + 1;
            }
            else if (c == '}')
            {
                if (stack.Count > 0)
                {
                    (int start, int outline) = stack[^1];
                    stack.RemoveAt(stack.Count - 1);
                    model.Folds.Add((start, i + 1, CodeFoldKind.Block, "{…}", 2));
                    if (outline >= 0)
                    {
                        model.Outline[outline] = model.Outline[outline] with { End = i + 1 };
                    }
                }

                statement = i + 1;
            }
            else if (c == ';')
            {
                Statement(model, clean[statement..i], statement, sass, less);
                statement = i + 1;
            }
        }

        // Variables and mixins used in values and arguments (definitions were found per statement).
        foreach (Match m in (less ? LessVariable() : SassVariable()).Matches(clean))
        {
            if ((sass || less) && !model.Names.Any(n => n.Start == m.Groups["n"].Index))
            {
                if (less && LessAtRules.Contains(m.Groups["n"].Value))
                {
                    continue;
                }

                model.Names.Add(new StyleName(m.Groups["n"].Index, m.Groups["n"].Length, m.Groups["n"].Value, StyleNameKind.Variable, IsDefinition: false));
            }
        }

        return model;
    }

    private static readonly HashSet<string> LessAtRules = new(StringComparer.OrdinalIgnoreCase)
    {
        "media", "import", "charset", "namespace", "supports", "document", "page", "font-face", "keyframes", "viewport", "counter-style", "font-feature-values", "plugin", "layer", "container",
    };

    /// <summary>A rule's prelude before <c>{</c>: a selector or an at-rule. Returns its outline index, or -1.</summary>
    private static int Prelude(StyleModel model, string text, string prelude, int offset, int depth, bool sass, bool less)
    {
        int trimmedStart = 0;
        while (trimmedStart < prelude.Length && char.IsWhiteSpace(prelude[trimmedStart]))
        {
            trimmedStart++;
        }

        string body = prelude[trimmedStart..].TrimEnd();
        if (body.Length == 0)
        {
            return -1;
        }

        int at = offset + trimmedStart;
        if (body.StartsWith('@'))
        {
            Match word = AtWord().Match(body);
            string keyword = word.Success ? word.Groups["w"].Value : "";
            if (keyword is "mixin" or "function" && NameAfter().Match(body, word.Length) is { Success: true } name)
            {
                model.Names.Add(new StyleName(at + name.Groups["n"].Index, name.Groups["n"].Length, name.Groups["n"].Value, keyword == "mixin" ? StyleNameKind.Mixin : StyleNameKind.Function, IsDefinition: true));
                model.Outline.Add(new ScriptOutline("@" + keyword + " " + name.Groups["n"].Value, CodeSymbolKind.Method, at + name.Groups["n"].Index, name.Groups["n"].Length, at + body.Length, depth, Collapse(body)));
                return model.Outline.Count - 1;
            }

            if (keyword == "include" && NameAfter().Match(body, word.Length) is { Success: true } include)
            {
                model.Names.Add(new StyleName(at + include.Groups["n"].Index, include.Groups["n"].Length, include.Groups["n"].Value, StyleNameKind.Mixin, IsDefinition: false));
                return -1;
            }

            if (keyword is "media" or "supports" or "keyframes" or "-webkit-keyframes" or "font-face" or "layer" or "container" or "page" or "document")
            {
                model.Outline.Add(new ScriptOutline(Collapse(body), CodeSymbolKind.StyleRule, at, Math.Min(body.Length, 1 + keyword.Length), at + body.Length, depth, Collapse(body)));
                return model.Outline.Count - 1;
            }

            return -1;
        }

        // Keyframe stops (0%, from, to) are part of their @keyframes, not rules of their own.
        if (KeyframeStop().IsMatch(body))
        {
            return -1;
        }

        // A selector list: every .class and #id in it, outside attribute selectors and strings.
        foreach (Match m in SelectorToken().Matches(body))
        {
            bool isClass = m.Groups["k"].Value == ".";
            string name = m.Groups["n"].Value;
            if (!isClass && name.Length is 3 or 4 or 6 or 8 && name.All(char.IsAsciiHexDigit))
            {
                continue;
            }

            if (InsideBrackets(body, m.Index))
            {
                continue;
            }

            model.Selectors.Add(new StyleSelector(at + m.Groups["n"].Index, name.Length, name, isClass));
        }

        model.Outline.Add(new ScriptOutline(Collapse(body), CodeSymbolKind.StyleRule, at, FirstLineLength(body), at + body.Length, depth, Collapse(body)));
        _ = text;
        _ = sass;
        _ = less;
        return model.Outline.Count - 1;
    }

    /// <summary>A statement before <c>;</c>: a variable definition, an import, an include.</summary>
    private static void Statement(StyleModel model, string statement, int offset, bool sass, bool less)
    {
        int lead = 0;
        while (lead < statement.Length && char.IsWhiteSpace(statement[lead]))
        {
            lead++;
        }

        string body = statement[lead..];
        int at = offset + lead;
        if (sass && SassDefinition().Match(body) is { Success: true } sassVar)
        {
            model.Names.Add(new StyleName(at + sassVar.Groups["n"].Index, sassVar.Groups["n"].Length, sassVar.Groups["n"].Value, StyleNameKind.Variable, IsDefinition: true));
            return;
        }

        if (less && LessDefinition().Match(body) is { Success: true } lessVar && !LessAtRules.Contains(lessVar.Groups["n"].Value))
        {
            model.Names.Add(new StyleName(at + lessVar.Groups["n"].Index, lessVar.Groups["n"].Length, lessVar.Groups["n"].Value, StyleNameKind.Variable, IsDefinition: true));
            return;
        }

        Match word = AtWord().Match(body);
        if (!word.Success)
        {
            return;
        }

        switch (word.Groups["w"].Value)
        {
            case "use" or "forward" or "import":
                foreach (Match target in ImportTarget().Matches(body, word.Length))
                {
                    Group group = target.Groups["q"].Success ? target.Groups["q"] : target.Groups["u"];
                    string value = group.Value;
                    if (value.Length > 0 && !value.Contains("://", StringComparison.Ordinal) && !value.StartsWith("//", StringComparison.Ordinal) && !value.StartsWith("sass:", StringComparison.Ordinal))
                    {
                        model.Imports.Add(new StyleImportRef(at + group.Index, group.Length, value));
                    }
                }

                break;
            case "include":
                if (NameAfter().Match(body, word.Length) is { Success: true } include)
                {
                    model.Names.Add(new StyleName(at + include.Groups["n"].Index, include.Groups["n"].Length, include.Groups["n"].Value, StyleNameKind.Mixin, IsDefinition: false));
                }

                break;
        }
    }

    private static bool InsideBrackets(string text, int index)
    {
        int depth = 0;
        for (int i = 0; i < index; i++)
        {
            depth += text[i] == '[' ? 1 : text[i] == ']' ? -1 : 0;
        }

        return depth > 0;
    }

    private static int FirstLineLength(string text)
    {
        int eol = text.IndexOfAny(['\r', '\n', ',']);
        return eol < 0 ? text.Length : Math.Max(1, eol);
    }

    private static string Collapse(string text)
    {
        string collapsed = Whitespace().Replace(text, " ").Trim();
        return collapsed.Length > 80 ? collapsed[..80] + "…" : collapsed;
    }

    /// <summary>Comments and strings blanked with spaces (line breaks kept), so offsets hold; block comments become folds.</summary>
    private static string Blank(string text, bool lineComments, StyleModel model)
    {
        StringBuilder result = new StringBuilder(text);
        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            if (c == '/' && i + 1 < text.Length && text[i + 1] == '*')
            {
                int close = text.IndexOf("*/", i + 2, StringComparison.Ordinal);
                int end = close < 0 ? text.Length : close + 2;
                model.Folds.Add((i, end, CodeFoldKind.Comment, "/* … */", 2));
                Clear(result, text, i, end);
                i = end - 1;
            }
            else if (lineComments && c == '/' && i + 1 < text.Length && text[i + 1] == '/' && (i == 0 || text[i - 1] != ':'))
            {
                int eol = text.IndexOf('\n', i);
                int end = eol < 0 ? text.Length : eol;
                Clear(result, text, i, end);
                i = end - 1;
            }
            else if (c is '"' or '\'')
            {
                int close = i + 1;
                while (close < text.Length && text[close] != c && text[close] != '\n')
                {
                    close += text[close] == '\\' ? 2 : 1;
                }

                // Keep the quotes, blank the content: imports read it from the original text by offset.
                for (int k = i + 1; k < Math.Min(close, text.Length); k++)
                {
                    result[k] = text[k] == '\n' ? '\n' : 'x';
                }

                i = Math.Min(close, text.Length - 1);
            }
        }

        // Imports need their strings: put them back on @use / @import / @forward lines.
        foreach (Match m in ImportLine().Matches(text))
        {
            for (int k = m.Index; k < m.Index + m.Length; k++)
            {
                result[k] = text[k];
            }
        }

        return result.ToString();
    }

    private static void Clear(StringBuilder result, string text, int start, int end)
    {
        for (int k = start; k < end; k++)
        {
            result[k] = text[k] is '\n' or '\r' ? text[k] : ' ';
        }
    }

    [GeneratedRegex(@"^@(?<w>[\w-]+)")]
    private static partial Regex AtWord();

    [GeneratedRegex(@"\G\s+(?<n>[A-Za-z_][\w-]*)")]
    private static partial Regex NameAfter();

    [GeneratedRegex(@"(?<![\w-])(?<k>[.#])(?<n>-?[A-Za-z_][\w-]*)")]
    private static partial Regex SelectorToken();

    [GeneratedRegex(@"^\$(?<n>[A-Za-z_][\w-]*)\s*:")]
    private static partial Regex SassDefinition();

    [GeneratedRegex(@"^@(?<n>[A-Za-z_][\w-]*)\s*:")]
    private static partial Regex LessDefinition();

    [GeneratedRegex(@"\$(?<n>[A-Za-z_][\w-]*)")]
    private static partial Regex SassVariable();

    [GeneratedRegex(@"(?<![\w@])@(?<n>[A-Za-z_][\w-]*)(?!\s*\()")]
    private static partial Regex LessVariable();

    [GeneratedRegex(@"['""](?<q>[^'""]+)['""]|url\(\s*['""]?(?<u>[^'""\)\s]+)")]
    private static partial Regex ImportTarget();

    [GeneratedRegex(@"^[ \t]*@(?:use|forward|import)\b[^;\n]*", RegexOptions.Multiline)]
    private static partial Regex ImportLine();

    [GeneratedRegex(@"\s+")]
    private static partial Regex Whitespace();

    [GeneratedRegex(@"^(?:\d+(?:\.\d+)?%|from|to)(?:\s*,\s*(?:\d+(?:\.\d+)?%|from|to))*$")]
    private static partial Regex KeyframeStop();
}
