using System.Text.RegularExpressions;

namespace Lumen.Code.Slicing;

public static partial class MarkupReaders
{
    private static readonly HashSet<string> HtmlElements = new(StringComparer.OrdinalIgnoreCase)
    {
        "a", "abbr", "address", "article", "aside", "audio", "b", "blockquote", "body", "br", "button", "canvas", "caption", "code", "col",
        "colgroup", "dd", "details", "div", "dl", "dt", "em", "fieldset", "figure", "footer", "form", "h1", "h2", "h3", "h4", "h5", "h6",
        "head", "header", "hr", "html", "i", "iframe", "img", "input", "label", "legend", "li", "link", "main", "meta", "nav", "ol",
        "optgroup", "option", "output", "p", "pre", "progress", "script", "section", "select", "small", "span", "strong", "style", "sub",
        "summary", "sup", "svg", "table", "tbody", "td", "template", "textarea", "tfoot", "th", "thead", "time", "title", "tr", "u", "ul",
        "video", "partial", "environment", "cache", "text",
    };

    public static RazorFile ReadRazor(string path, string text)
    {
        string[] lines = Lines(text);
        Match page = PageDirective().Match(text);
        Match model = ModelDirective().Match(text);
        Match layout = LayoutAssignment().Match(text);
        bool noLayout = NoLayoutAssignment().IsMatch(text);
        Match ns = NamespaceDirective().Match(text);
        return new RazorFile(path)
        {
            PageRoute = page.Success ? page.Groups["route"].Value : null,
            Model = model.Success ? model.Groups["type"].Value.Trim() : null,
            Layout = layout.Success ? layout.Groups["name"].Value : null,
            LayoutLine = layout.Success ? LineOf(text, layout.Index) : 0,
            NoLayout = !layout.Success && noLayout,
            RendersBody = RenderBody().IsMatch(text),
            Namespace = ns.Success ? ns.Groups["ns"].Value.Trim() : null,
            Usings = [.. UsingDirective().Matches(text).Select(m => m.Groups["ns"].Value.Trim())],
            Partials = Find(lines, PartialTag(), "name").Concat(Find(lines, PartialCall(), "name")).ToList(),
            ViewComponents = Find(lines, VcTag(), "name").Select(r => r with { Value = Pascal(r.Value) }).Concat(Find(lines, VcCall(), "name")).ToList(),
            Elements = [.. Find(lines, ElementTag(), "name").Where(r => r.Value.Contains('-', StringComparison.Ordinal) && !r.Value.StartsWith("vc:", StringComparison.Ordinal) && !HtmlElements.Contains(r.Value))],
            Scripts = Find(lines, ScriptSrc(), "src").Concat(Find(lines, SrcInclude(), "src")).Concat(Find(lines, StylesheetHref(), "href")).ToList(),
            PageLinks = Find(lines, AspPage(), "page").Concat(Find(lines, UrlPageLiteral(), "page")).Concat(Find(lines, RedirectToPageLiteral(), "page")).ToList(),
            DynamicPageLinks = Find(lines, UrlPageDynamic(), "expr"),
            Handlers = Find(lines, AspPageHandler(), "handler").Concat(Find(lines, UrlPageHandler(), "handler")).ToList(),
            Injected = Find(lines, InjectDirective(), "type"),
            Ids = Find(lines, IdAttribute(), "id"),
            AjaxUrls = Find(lines, AjaxLiteral(), "url").Where(r => r.Value.Contains("handler=", StringComparison.OrdinalIgnoreCase)).ToList(),
            CodeNames = CodeNames(text),
            HandlerTargets = HandlerTargets(text),
            ElementAttributes = ElementAttributes(text),
        };
    }

    /// <summary>
    /// Distinct "element attribute" pairs from every start tag, names lower-cased. Values are skipped the way Razor
    /// reads them: a quote inside parentheses (<c>href="@Url.Page("/X")"</c>, <c>class="@(on ? "a" : "b")"</c>) doesn't
    /// end the value. A tag that doesn't close sensibly is dropped rather than guessed.
    /// </summary>
    internal static List<MarkupRef> ElementAttributes(string text)
    {
        List<MarkupRef> found = new();
        HashSet<string> seen = new(StringComparer.Ordinal);
        int line = 1;
        int counted = 0;
        int LineAt(int offset)
        {
            for (; counted < offset; counted++)
            {
                if (text[counted] == '\n')
                {
                    line++;
                }
            }

            return line;
        }

        static bool NameChar(char c) => char.IsLetterOrDigit(c) || c is '-' or '_' or ':' or '.' or '@';
        List<(string, int)> pairs = new();
        for (int i = text.IndexOf('<'); i >= 0 && i < text.Length; i = text.IndexOf('<', i + 1))
        {
            if (i + 1 >= text.Length || !char.IsLetter(text[i + 1]))
            {
                continue;
            }

            int k = i + 1;
            while (k < text.Length && NameChar(text[k]))
            {
                k++;
            }

            string element = text[(i + 1)..k].ToLowerInvariant();
            pairs.Clear();
            bool closed = false;
            while (k < text.Length)
            {
                while (k < text.Length && char.IsWhiteSpace(text[k]))
                {
                    k++;
                }

                if (k >= text.Length || text[k] == '<')
                {
                    break;
                }

                if (text[k] == '>' || (text[k] == '/' && k + 1 < text.Length && text[k + 1] == '>'))
                {
                    closed = true;
                    break;
                }

                int nameStart = k;
                while (k < text.Length && NameChar(text[k]))
                {
                    k++;
                }

                if (k == nameStart)
                {
                    break;
                }

                pairs.Add((text[nameStart..k].ToLowerInvariant(), nameStart));
                int afterName = k;
                while (k < text.Length && char.IsWhiteSpace(text[k]))
                {
                    k++;
                }

                if (k >= text.Length || text[k] != '=')
                {
                    k = afterName;
                    continue;
                }

                k++;
                while (k < text.Length && char.IsWhiteSpace(text[k]))
                {
                    k++;
                }

                k = ValueEnd(text, k);
                if (k < 0)
                {
                    break;
                }
            }

            if (!closed)
            {
                continue;
            }

            foreach ((string attribute, int at) in pairs)
            {
                string pair = element + " " + attribute;
                if (seen.Add(pair))
                {
                    found.Add(new MarkupRef(pair, LineAt(at)));
                }
            }
        }

        return found;
    }

    /// <summary>The index after an attribute value starting at <paramref name="at"/>, or -1 if it runs away (2,000 characters).</summary>
    private static int ValueEnd(string text, int at)
    {
        if (at >= text.Length)
        {
            return -1;
        }

        char? quote = text[at] is '"' or '\'' ? text[at] : (char?)null;
        int depth = 0;
        for (int k = quote is null ? at : at + 1; k < text.Length && k < at + 2000; k++)
        {
            char c = text[k];
            if (c == '(')
            {
                depth++;
            }
            else if (c == ')' && depth > 0)
            {
                depth--;
            }
            else if (depth == 0 && (quote is { } q ? c == q : char.IsWhiteSpace(c) || c == '>' || (c == '/' && k + 1 < text.Length && text[k + 1] == '>')))
            {
                return quote is null ? k : k + 1;
            }
        }

        return -1;
    }

    /// <summary>
    /// Each <c>asp-page-handler="X"</c> with the <c>asp-page</c> of the same element, and each
    /// <c>Url.Page("page", "X")</c>. The element is the one whose <c>&lt;</c> opens before the attribute and whose
    /// <c>&gt;</c> (outside quotes) closes after it.
    /// </summary>
    internal static List<HandlerRef> HandlerTargets(string text)
    {
        List<HandlerRef> found = new();
        foreach (Match m in AspPageHandler().Matches(text))
        {
            int start = text.LastIndexOf('<', m.Index);
            int end = TagEnd(text, m.Index + m.Length);
            string? page = null;
            if (start >= 0 && AspPageAny().Match(text[start..end]) is { Success: true } p)
            {
                page = p.Groups["page"].Value;
            }

            found.Add(new HandlerRef(m.Groups["handler"].Value, page, LineOf(text, m.Index)));
        }

        foreach (Match m in UrlPageWithHandler().Matches(text))
        {
            found.Add(new HandlerRef(m.Groups["handler"].Value, m.Groups["page"].Value, LineOf(text, m.Index)));
        }

        return found;
    }

    /// <summary>The index just after the <c>&gt;</c> that ends the tag <paramref name="from"/> is in, skipping quoted values.</summary>
    private static int TagEnd(string text, int from)
    {
        char? quote = null;
        for (int k = from; k < text.Length; k++)
        {
            char c = text[k];
            if (quote is { } q)
            {
                if (c == q)
                {
                    quote = null;
                }
            }
            else if (c is '"' or '\'')
            {
                quote = c;
            }
            else if (c == '>')
            {
                return k + 1;
            }
            else if (c == '<')
            {
                return k;
            }
        }

        return text.Length;
    }

    /// <summary>
    /// Names that look like types in the view's C#: <c>@{ }</c>, <c>@functions</c> and <c>@code</c> blocks, <c>@( )</c>
    /// and <c>@Name.Member</c> expressions, <c>@if</c>/<c>@foreach</c> headers and <c>&lt;partial model="…"&gt;</c>. Only
    /// <c>new X(…)</c>, <c>X.Member</c> where X isn't a member itself, <c>typeof(X)</c>, <c>nameof(X)</c>, <c>is X</c>
    /// and <c>as X</c> count, each name once at its first line. Markup text is never read, so a word in a paragraph
    /// can't link. The resolver links a name only when it resolves to one type the view can see.
    /// </summary>
    internal static List<MarkupRef> CodeNames(string text)
    {
        List<MarkupRef> found = new();
        HashSet<string> seen = new(StringComparer.Ordinal);
        void Take(int start, int end)
        {
            if (end <= start)
            {
                return;
            }

            string code = text[start..end];
            foreach (Match m in TypeUse().Matches(code))
            {
                string name = m.Groups["t"].Value;
                if (!RazorMembers.Contains(name) && seen.Add(name))
                {
                    found.Add(new MarkupRef(name, LineOf(text, start + m.Groups["t"].Index)));
                }
            }
        }

        int i = 0;
        while ((i = text.IndexOf('@', i)) >= 0)
        {
            int at = i;
            i++;
            if (i >= text.Length)
            {
                break;
            }

            // @@ is a literal @; name@host is an e-mail address; @* … *@ is a comment.
            if (text[i] == '@' || (at > 0 && (char.IsLetterOrDigit(text[at - 1]) || text[at - 1] == '.')))
            {
                i++;
                continue;
            }

            if (text[i] == '*')
            {
                int close = text.IndexOf("*@", i + 1, StringComparison.Ordinal);
                i = close < 0 ? text.Length : close + 2;
                continue;
            }

            if (text[i] is '{' or '(')
            {
                int end = Balanced(text, i);
                Take(i + 1, end);
                i = end;
                continue;
            }

            string word = Word(text, i);
            switch (word)
            {
                case "functions" or "code":
                    int open = text.IndexOf('{', i);
                    if (open >= 0 && text.AsSpan(i + word.Length, open - i - word.Length).IsWhiteSpace())
                    {
                        int end = Balanced(text, open);
                        Take(open + 1, end);
                        i = end;
                    }

                    continue;
                case "if" or "foreach" or "for" or "while" or "switch" or "using" or "lock":
                    int paren = i + word.Length;
                    while (paren < text.Length && text[paren] is ' ' or '\t')
                    {
                        paren++;
                    }

                    if (paren < text.Length && text[paren] == '(')
                    {
                        int end = Balanced(text, paren);
                        Take(paren + 1, end);
                        i = end;
                    }

                    continue;
                case "page" or "model" or "inject" or "namespace" or "addTagHelper" or "removeTagHelper" or "tagHelperPrefix" or "section" or "inherits" or "implements" or "layout" or "attribute" or "typeparam" or "rendermode" or "preservewhitespace":
                    continue;
                case "await":
                    i += word.Length;
                    while (i < text.Length && text[i] == ' ')
                    {
                        i++;
                    }

                    break;
            }

            // An implicit expression: Name(.Name | (…) | […])* with no spaces.
            int start = i;
            int j = i;
            while (j < text.Length)
            {
                if (char.IsLetterOrDigit(text[j]) || text[j] == '_')
                {
                    j++;
                }
                else if (text[j] == '.' && j + 1 < text.Length && (char.IsLetter(text[j + 1]) || text[j + 1] == '_'))
                {
                    j++;
                }
                else if (text[j] is '(' or '[' && j > start)
                {
                    // An unclosed bracket runs to the end of the view.
                    j = Math.Min(Balanced(text, j) + 1, text.Length);
                }
                else
                {
                    break;
                }
            }

            Take(start, Math.Min(j, text.Length));
            i = Math.Max(j, i);
        }

        // <partial model="new X(…)" /> and for="…": tag helper attributes are C#.
        foreach (Match m in PartialModelAttribute().Matches(text))
        {
            Take(m.Groups["code"].Index, m.Groups["code"].Index + m.Groups["code"].Length);
        }

        return found;
    }

    /// <summary>The index of the bracket closing the one at <paramref name="open"/>, skipping strings; the end of text if none.</summary>
    private static int Balanced(string text, int open)
    {
        (char opener, char closer) = text[open] switch { '{' => ('{', '}'), '(' => ('(', ')'), _ => ('[', ']') };
        int depth = 0;
        for (int k = open; k < text.Length; k++)
        {
            char c = text[k];
            if (c is '"' or '\'')
            {
                // A string or char literal: skip to its unescaped end on the same line.
                char q = c;
                k++;
                while (k < text.Length && text[k] != q && text[k] != '\n')
                {
                    k += text[k] == '\\' ? 2 : 1;
                }

                continue;
            }

            if (c == opener)
            {
                depth++;
            }
            else if (c == closer && --depth == 0)
            {
                return k;
            }
        }

        return text.Length;
    }

    private static string Word(string text, int at)
    {
        int end = at;
        while (end < text.Length && (char.IsLetterOrDigit(text[end]) || text[end] == '_'))
        {
            end++;
        }

        return text[at..end];
    }

    /// <summary>What a Razor view's code names that isn't a type: the page's own members and the framework's helpers.</summary>
    private static readonly HashSet<string> RazorMembers = new(StringComparer.Ordinal)
    {
        "Model", "Html", "Url", "ViewData", "ViewBag", "TempData", "ViewContext", "Context", "User", "Component", "Json", "Layout", "Request",
        "Response", "Path", "PageContext", "RouteData", "ModelState", "Output", "Section", "IsSectionDefined", "RenderBody", "RenderSection",
        "RenderSectionAsync", "Write", "WriteLiteral", "Microsoft", "System",
    };

    [GeneratedRegex(@"^\s*@page(?:\s+""(?<route>[^""]*)"")?\s*$", RegexOptions.Multiline)]
    private static partial Regex PageDirective();

    [GeneratedRegex(@"^\s*@model\s+(?<type>[\w\.<>,\s\[\]?]+?)\s*$", RegexOptions.Multiline)]
    private static partial Regex ModelDirective();

    [GeneratedRegex(@"^\s*@namespace\s+(?<ns>[\w\.]+)", RegexOptions.Multiline)]
    private static partial Regex NamespaceDirective();

    [GeneratedRegex(@"^\s*@using\s+(?<ns>[\w\.]+)\s*$", RegexOptions.Multiline)]
    private static partial Regex UsingDirective();

    /// <summary><c>Layout = "..."</c> as a statement: at the start of a line or after <c>{</c> or <c>;</c>, never <c>x.Layout</c> or text.</summary>
    [GeneratedRegex(@"(?<=^[ \t]*|[{;][ \t]*)Layout\s*=\s*""(?<name>[^""]+)""", RegexOptions.Multiline)]
    private static partial Regex LayoutAssignment();

    [GeneratedRegex(@"(?<=^[ \t]*|[{;][ \t]*)Layout\s*=\s*null\s*;", RegexOptions.Multiline)]
    private static partial Regex NoLayoutAssignment();

    /// <summary>A type used in code: <c>new X(</c>, <c>X.Member</c> (X not itself a member), <c>typeof(X)</c>, <c>nameof(X</c>, <c>is X</c>, <c>as X</c>.</summary>
    [GeneratedRegex(@"\bnew\s+(?<t>[A-Z]\w*)\s*[\(\{<\[]|(?<![\w\.@""'])(?<t>[A-Z]\w*)\s*\.\s*[A-Za-z_]|\b(?:typeof|nameof)\(\s*(?<t>[A-Z]\w*)|\b(?:is|as)\s+(?<t>[A-Z]\w*)\b")]
    private static partial Regex TypeUse();

    // These read a tag's attributes up to its `>`. Without backtracking, an unclosed `<partial` or `<script` repeated
    // can't make every one of them rescan to the end of the text: the matching stays linear.
    [GeneratedRegex(@"<partial\b[^>]*?\b(?:model|for)\s*=\s*""@?(?<code>[^""]+)""", RegexOptions.NonBacktracking, MatchTimeoutMilliseconds)]
    private static partial Regex PartialModelAttribute();

    [GeneratedRegex(@"\bRenderBody\s*\(\s*\)")]
    private static partial Regex RenderBody();

    [GeneratedRegex(@"<partial\s+[^>]*name\s*=\s*""(?<name>[^""]+)""", RegexOptions.NonBacktracking, MatchTimeoutMilliseconds)]
    private static partial Regex PartialTag();

    [GeneratedRegex(@"Html\.(?:Render)?Partial(?:Async)?\(\s*""(?<name>[^""]+)""")]
    private static partial Regex PartialCall();

    [GeneratedRegex(@"<vc:(?<name>[\w\-]+)")]
    private static partial Regex VcTag();

    [GeneratedRegex(@"Component\.InvokeAsync\(\s*""(?<name>[^""]+)""")]
    private static partial Regex VcCall();

    [GeneratedRegex(@"<(?<name>[a-z][\w\-:]*)[\s/>]")]
    private static partial Regex ElementTag();
    [GeneratedRegex(@"asp-src-include\s*=\s*""(?<src>[^""]+)""")]
    private static partial Regex SrcInclude();

    [GeneratedRegex(@"\basp-page\s*=\s*""(?<page>[^""@]+)""")]
    private static partial Regex AspPage();

    [GeneratedRegex(@"Url\.Page\(\s*""(?<page>[^""]+)""")]
    private static partial Regex UrlPageLiteral();

    [GeneratedRegex(@"RedirectToPage\(\s*""(?<page>[^""]+)""")]
    private static partial Regex RedirectToPageLiteral();

    [GeneratedRegex(@"Url\.Page\(\s*(?<expr>[^""\s][^,\)]*)")]
    private static partial Regex UrlPageDynamic();

    [GeneratedRegex(@"\basp-page-handler\s*=\s*""(?<handler>[^""@]+)""")]
    private static partial Regex AspPageHandler();

    [GeneratedRegex(@"Url\.Page\(\s*""[^""]*""\s*,\s*""(?<handler>[^""]+)""")]
    private static partial Regex UrlPageHandler();

    [GeneratedRegex(@"Url\.Page\(\s*""(?<page>[^""]*)""\s*,\s*""(?<handler>[^""]+)""")]
    private static partial Regex UrlPageWithHandler();

    /// <summary><c>asp-page="…"</c>, literal or <c>@</c>-dynamic.</summary>
    [GeneratedRegex(@"\basp-page\s*=\s*""(?<page>[^""]*)""")]
    private static partial Regex AspPageAny();

    [GeneratedRegex(@"^\s*@inject\s+(?<type>[\w\.<>]+)\s+\w+", RegexOptions.Multiline)]
    private static partial Regex InjectDirective();

    [GeneratedRegex(@"\bid\s*=\s*""(?<id>[A-Za-z][\w\-]*)""")]
    private static partial Regex IdAttribute();
}
