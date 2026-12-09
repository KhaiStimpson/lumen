namespace Lumen.Roslyn.Symbols.Web;

/// <summary>What a piece of a view's C# becomes in its projection.</summary>
internal enum RazorCodeKind
{
    /// <summary>C# copied as it is (a code block's statements, a control-flow header, a closing brace).</summary>
    Chunk,

    /// <summary>An expression whose value is written (<c>@Model.Name</c>, <c>@(a + b)</c>, a C# attribute value).</summary>
    Expression,

    /// <summary>A tag helper's model expression (<c>asp-for="Input.Email"</c>): a lambda over the model.</summary>
    ModelExpression,

    /// <summary>Text the projection needs where markup stood (a template <c>@&lt;p&gt;…&lt;/p&gt;</c> becomes <c>null</c>).</summary>
    Literal,
}

/// <summary>Where a piece of C# goes: the render method's body, or the class (<c>@functions</c>, <c>@code</c>).</summary>
internal enum RazorCodePlace
{
    Body,
    Members,
}

internal sealed record RazorCode(RazorCodeKind Kind, RazorCodePlace Place, int Start, int Length, string Literal = "");

/// <summary>A directive line (<c>@model T</c>, <c>@inject T Name</c>, <c>@using N</c>…); <see cref="Parts"/> are its spans.</summary>
internal sealed record RazorDirective(string Keyword, int Start, int End, IReadOnlyList<(int Start, int Length)> Parts);

/// <summary>An attribute of a start tag; <see cref="ValueStart"/> is inside the quotes, -1 when it has no value.</summary>
internal sealed record RazorAttribute(string Name, int NameStart, int ValueStart, int ValueLength)
{
    public bool HasValue => ValueStart >= 0;
}

/// <summary>An element's start tag; <see cref="End"/> is after its end tag (or the start tag when it has none).</summary>
internal sealed class RazorElement(string name, int start, int nameStart, int tagEnd, bool selfClosing, IReadOnlyList<RazorAttribute> attributes)
{
    public string Name { get; } = name;

    public int Start { get; } = start;

    public int NameStart { get; } = nameStart;

    public int TagEnd { get; } = tagEnd;

    public bool SelfClosing { get; } = selfClosing;

    public IReadOnlyList<RazorAttribute> Attributes { get; } = attributes;

    public int End { get; set; } = tagEnd;

    /// <summary>The content between the tags of a script or style element (start, length); default otherwise.</summary>
    public (int Start, int Length) RawContent { get; set; } = (-1, 0);

    public RazorAttribute? Attribute(string name) => Attributes.FirstOrDefault(a => a.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
}

/// <summary>A region worth folding or listing: a section, a code block, a control-flow block, <c>@functions</c>.</summary>
internal sealed record RazorBlock(string Kind, string Label, int Start, int End, int LabelStart, int LabelLength);

internal enum RazorAttributeKind
{
    Markup,
    Expression,
    ModelExpression,
}

/// <summary>
/// One Razor view parsed the way Razor reads it, closely enough to find every piece of C# and every element: markup with
/// <c>@</c> transitions (implicit and explicit expressions, code blocks, control flow with markup inside, directives,
/// sections, <c>@functions</c>, comments, <c>@:</c> lines, <c>&lt;text&gt;</c>, templates) and tag helper attributes
/// whose values are C#. It never runs or compiles anything; malformed text degrades to fewer pieces, never an error.
/// </summary>
internal sealed class RazorDocument
{
    private static readonly HashSet<string> VoidElements = new(StringComparer.OrdinalIgnoreCase)
    {
        "area", "base", "br", "col", "embed", "hr", "img", "input", "link", "meta", "param", "source", "track", "wbr", "!doctype",
    };

    private static readonly HashSet<string> DirectiveWords = new(StringComparer.Ordinal)
    {
        "model", "inject", "inherits", "namespace", "page", "addTagHelper", "removeTagHelper", "tagHelperPrefix", "implements", "attribute", "layout",
        "typeparam", "rendermode", "preservewhitespace",
    };

    private readonly string _text;
    private readonly Func<string, string, RazorAttributeKind> _attributeKind;

    private RazorDocument(string text, Func<string, string, RazorAttributeKind> attributeKind)
    {
        _text = text;
        _attributeKind = attributeKind;
    }

    public string Text => _text;

    public List<RazorCode> Code { get; } = [];

    public List<RazorDirective> Directives { get; } = [];

    public List<RazorElement> Elements { get; } = [];

    public List<RazorBlock> Blocks { get; } = [];

    /// <summary>Spans the user reads as C# (expressions, code blocks, directive values): where C# colours apply.</summary>
    public List<(int Start, int Length)> CSharpSpans { get; } = [];

    /// <summary>The C# a tag helper attribute holds by default: <c>asp-for</c>, <c>asp-items</c>, a partial's <c>model</c> and <c>for</c>.</summary>
    public static RazorAttributeKind DefaultAttributeKind(string element, string attribute) => attribute switch
    {
        "asp-for" => RazorAttributeKind.ModelExpression,
        "for" when element == "partial" => RazorAttributeKind.ModelExpression,
        "model" when element == "partial" => RazorAttributeKind.Expression,
        "asp-items" or "asp-all-route-data" => RazorAttributeKind.Expression,
        _ => RazorAttributeKind.Markup,
    };

    public static RazorDocument Parse(string text, Func<string, string, RazorAttributeKind>? attributeKind = null)
    {
        RazorDocument document = new RazorDocument(text, attributeKind ?? DefaultAttributeKind);
        try
        {
            document.Markup(0, text.Length, stopAtBrace: false, RazorCodePlace.Body);
        }
        catch (Exception ex) when (ex is ArgumentOutOfRangeException or IndexOutOfRangeException)
        {
            // A view the parser can't follow keeps what was found up to there.
        }

        return document;
    }

    // ---------------------------------------------------------------- markup

    /// <summary>Markup from <paramref name="pos"/>: returns where it stopped (a closing brace when asked to stop at one).</summary>
    private int Markup(int pos, int end, bool stopAtBrace, RazorCodePlace place)
    {
        List<RazorElement> open = new List<RazorElement>();
        while (pos < end)
        {
            char c = _text[pos];
            if (c == '@')
            {
                pos = Transition(pos, place);
                continue;
            }

            if (c == '<')
            {
                if (Starts(pos, "<!--"))
                {
                    int close = _text.IndexOf("-->", pos + 4, StringComparison.Ordinal);
                    pos = close < 0 ? end : close + 3;
                    continue;
                }

                if (pos + 1 < end && (char.IsLetter(_text[pos + 1]) || _text[pos + 1] == '!'))
                {
                    RazorElement element = StartTag(pos, place);
                    pos = element.TagEnd;
                    if (IsRaw(element))
                    {
                        pos = RawContent(element, place);
                    }
                    else if (!element.SelfClosing && !VoidElements.Contains(element.Name))
                    {
                        open.Add(element);
                    }

                    continue;
                }

                if (pos + 1 < end && _text[pos + 1] == '/')
                {
                    pos = EndTag(pos, open);
                    continue;
                }
            }

            if (c == '}' && stopAtBrace)
            {
                return pos;
            }

            pos++;
        }

        return end;
    }

    private static bool IsRaw(RazorElement element) => !element.SelfClosing && element.Name.ToLowerInvariant() is "script" or "style";

    /// <summary>A start tag at <paramref name="pos"/>, its attributes and the C# in their values; returns the element.</summary>
    private RazorElement StartTag(int pos, RazorCodePlace place)
    {
        int nameStart = pos + 1;
        int k = nameStart;
        while (k < _text.Length && (char.IsLetterOrDigit(_text[k]) || _text[k] is '-' or '_' or ':' or '.' or '!'))
        {
            k++;
        }

        string name = _text[nameStart..k];
        string lower = name.ToLowerInvariant();
        List<RazorAttribute> attributes = new List<RazorAttribute>();
        bool selfClosing = false;
        while (k < _text.Length)
        {
            while (k < _text.Length && char.IsWhiteSpace(_text[k]))
            {
                k++;
            }

            if (k >= _text.Length)
            {
                break;
            }

            if (_text[k] == '>')
            {
                k++;
                break;
            }

            if (_text[k] == '/' && k + 1 < _text.Length && _text[k + 1] == '>')
            {
                selfClosing = true;
                k += 2;
                break;
            }

            if (_text[k] == '<')
            {
                break; // an unclosed tag: the next one starts here
            }

            if (_text[k] == '@' && k + 1 < _text.Length && _text[k + 1] is '(' or '{' or '*' or '@' || (_text[k] == '@' && k + 1 < _text.Length && char.IsLetter(_text[k + 1]) && !IsDirectiveAttribute(k)))
            {
                // <option @(selected ? "selected" : "")> or a Razor comment between attributes.
                k = Transition(k, place);
                continue;
            }

            int attrStart = k;
            while (k < _text.Length && !char.IsWhiteSpace(_text[k]) && _text[k] is not ('=' or '>' or '/' or '<' or '"' or '\''))
            {
                k++;
            }

            if (k == attrStart)
            {
                k++;
                continue;
            }

            string attrName = _text[attrStart..k];
            int afterName = k;
            while (k < _text.Length && char.IsWhiteSpace(_text[k]))
            {
                k++;
            }

            if (k >= _text.Length || _text[k] != '=')
            {
                attributes.Add(new RazorAttribute(attrName, attrStart, -1, 0));
                k = afterName;
                continue;
            }

            k++;
            while (k < _text.Length && char.IsWhiteSpace(_text[k]))
            {
                k++;
            }

            bool quoted = k < _text.Length && _text[k] is '"' or '\'';
            int valueStart = quoted ? k + 1 : k;
            int valueEnd = ValueEnd(k);
            if (valueEnd < 0)
            {
                break;
            }

            int contentEnd = quoted ? valueEnd - 1 : valueEnd;
            attributes.Add(new RazorAttribute(attrName, attrStart, valueStart, Math.Max(0, contentEnd - valueStart)));
            AttributeCode(lower, attrName, valueStart, contentEnd, place);
            k = valueEnd;
        }

        RazorElement element = new RazorElement(name, pos, nameStart, Math.Min(k, _text.Length), selfClosing, attributes);
        Elements.Add(element);
        return element;
    }

    /// <summary>A Blazor-style directive attribute (<c>@onclick=</c>, <c>@bind-Value</c>) rather than a transition.</summary>
    private bool IsDirectiveAttribute(int at)
    {
        int k = at + 1;
        while (k < _text.Length && (char.IsLetterOrDigit(_text[k]) || _text[k] is '-' or ':' or '_'))
        {
            k++;
        }

        while (k < _text.Length && _text[k] == ' ')
        {
            k++;
        }

        return k < _text.Length && _text[k] == '=';
    }

    private void AttributeCode(string element, string attribute, int start, int end, RazorCodePlace place)
    {
        RazorAttributeKind kind = _attributeKind(element, attribute.ToLowerInvariant());
        if (kind == RazorAttributeKind.Markup)
        {
            // Markup values still hold transitions: href="@Url.Page("/X")", class="row @(on ? "on" : "")".
            for (int i = start; i < end;)
            {
                i = _text[i] == '@' ? Math.Min(Math.Max(Transition(i, place, end), i + 1), Math.Max(end, i + 1)) : i + 1;
            }

            return;
        }

        // A C# value: "@Model.Lines" and "Input.Email" alike; an explicit "@(…)" keeps what's inside.
        int s = start;
        while (s < end && char.IsWhiteSpace(_text[s]))
        {
            s++;
        }

        int e = end;
        while (e > s && char.IsWhiteSpace(_text[e - 1]))
        {
            e--;
        }

        if (s < e && _text[s] == '@')
        {
            s++;
            if (s < e && _text[s] == '(' && _text[e - 1] == ')')
            {
                s++;
                e--;
            }
        }

        if (e > s)
        {
            Code.Add(new RazorCode(kind == RazorAttributeKind.ModelExpression ? RazorCodeKind.ModelExpression : RazorCodeKind.Expression, place, s, e - s));
            CSharpSpans.Add((s, e - s));
        }
    }

    /// <summary>The index after an attribute value at <paramref name="at"/> (quotes included); -1 if it runs away.</summary>
    private int ValueEnd(int at)
    {
        if (at >= _text.Length)
        {
            return -1;
        }

        char? quote = _text[at] is '"' or '\'' ? _text[at] : (char?)null;
        int depth = 0;
        for (int k = quote is null ? at : at + 1; k < _text.Length && k < at + 4000; k++)
        {
            char c = _text[k];
            if (c == '(')
            {
                depth++;
            }
            else if (c == ')' && depth > 0)
            {
                depth--;
            }
            else if (depth > 0 && c is '"' or '\'' && quote is { } q && c != q)
            {
                // A string of the other quote inside parentheses.
                int close = _text.IndexOf(c, k + 1);
                k = close < 0 ? k : close;
            }
            else if (depth == 0 && (quote is { } q2 ? c == q2 : char.IsWhiteSpace(c) || c == '>' || (c == '/' && k + 1 < _text.Length && _text[k + 1] == '>')))
            {
                return quote is null ? k : k + 1;
            }
            else if (depth == 0 && quote is null && c == '<')
            {
                return k;
            }
        }

        return -1;
    }

    /// <summary>A script or style element's content up to its end tag, with the transitions in it.</summary>
    private int RawContent(RazorElement element, RazorCodePlace place)
    {
        int start = element.TagEnd;
        int close = IndexOfIgnoreCase("</" + element.Name, start);
        int end = close < 0 ? _text.Length : close;
        element.RawContent = (start, end - start);
        for (int i = start; i < end;)
        {
            i = _text[i] == '@' ? Math.Max(Transition(i, place, end), i + 1) : i + 1;
        }

        if (close < 0)
        {
            element.End = _text.Length;
            return _text.Length;
        }

        int gt = _text.IndexOf('>', close);
        element.End = gt < 0 ? _text.Length : gt + 1;
        return element.End;
    }

    private int EndTag(int pos, List<RazorElement> open)
    {
        int k = pos + 2;
        int nameStart = k;
        while (k < _text.Length && (char.IsLetterOrDigit(_text[k]) || _text[k] is '-' or '_' or ':' or '.'))
        {
            k++;
        }

        string name = _text[nameStart..k];
        int gt = _text.IndexOf('>', k);
        int end = gt < 0 ? _text.Length : gt + 1;
        for (int i = open.Count - 1; i >= 0; i--)
        {
            if (open[i].Name.Equals(name, StringComparison.OrdinalIgnoreCase))
            {
                open[i].End = end;
                open.RemoveRange(i, open.Count - i);
                break;
            }
        }

        return end;
    }

    /// <summary>
    /// A whole element inside C# (<c>&lt;tr&gt;…&lt;/tr&gt;</c> in a <c>@foreach</c>), or <c>&lt;text&gt;…&lt;/text&gt;</c>:
    /// markup until its matching end tag, with the transitions in it.
    /// </summary>
    private int MarkupElement(int pos, RazorCodePlace place)
    {
        RazorElement first = StartTag(pos, place);
        if (first.SelfClosing || VoidElements.Contains(first.Name))
        {
            return first.TagEnd;
        }

        if (IsRaw(first))
        {
            return RawContent(first, place);
        }

        List<RazorElement> stack = new List<RazorElement> { first };
        int i = first.TagEnd;
        while (i < _text.Length && stack.Count > 0)
        {
            char c = _text[i];
            if (c == '@')
            {
                i = Transition(i, place);
                continue;
            }

            if (c == '<' && i + 1 < _text.Length)
            {
                if (Starts(i, "<!--"))
                {
                    int close = _text.IndexOf("-->", i + 4, StringComparison.Ordinal);
                    i = close < 0 ? _text.Length : close + 3;
                    continue;
                }

                if (char.IsLetter(_text[i + 1]))
                {
                    RazorElement element = StartTag(i, place);
                    i = element.TagEnd;
                    if (IsRaw(element))
                    {
                        i = RawContent(element, place);
                    }
                    else if (!element.SelfClosing && !VoidElements.Contains(element.Name))
                    {
                        stack.Add(element);
                    }

                    continue;
                }

                if (_text[i + 1] == '/')
                {
                    i = EndTag(i, stack);
                    continue;
                }
            }

            i++;
        }

        return i;
    }

    /// <summary>The rest of a line after <c>@:</c>: markup, with transitions.</summary>
    private int MarkupLine(int pos, RazorCodePlace place)
    {
        int eol = _text.IndexOf('\n', pos);
        int end = eol < 0 ? _text.Length : eol;
        for (int i = pos; i < end;)
        {
            i = _text[i] == '@' ? Math.Max(Transition(i, place, end), i + 1) : i + 1;
        }

        return end;
    }

    // ---------------------------------------------------------------- transitions

    /// <summary>An <c>@</c> in markup: returns the index after what it introduced.</summary>
    private int Transition(int pos, RazorCodePlace place, int limit = -1)
    {
        if (limit < 0)
        {
            limit = _text.Length;
        }

        int next = pos + 1;
        if (next >= limit)
        {
            return limit;
        }

        char c = _text[next];
        if (c == '@')
        {
            return next + 1;
        }

        if (pos > 0 && (char.IsLetterOrDigit(_text[pos - 1]) || _text[pos - 1] == '.') && c != '(' && c != '*')
        {
            return next; // name@host is an e-mail address
        }

        if (c == '*')
        {
            int close = _text.IndexOf("*@", next + 1, StringComparison.Ordinal);
            return close < 0 ? _text.Length : close + 2;
        }

        if (c == '{')
        {
            int close = CodeBlock(next + 1, place);
            Blocks.Add(new RazorBlock("code", "@{ }", pos, Math.Min(close + 1, _text.Length), pos, 2));
            return Math.Min(close + 1, _text.Length);
        }

        if (c == '(')
        {
            int close = Balanced(next);
            if (close > next + 1)
            {
                Code.Add(new RazorCode(RazorCodeKind.Expression, place, next + 1, close - next - 1));
                CSharpSpans.Add((next + 1, close - next - 1));
            }

            return Math.Min(close + 1, _text.Length);
        }

        if (!(char.IsLetter(c) || c == '_'))
        {
            return next;
        }

        string word = Word(next);
        switch (word)
        {
            case "if" or "foreach" or "for" or "while" or "switch" or "lock" or "do" or "try":
                return ControlFlow(pos, next, word, place);
            case "using":
                {
                    int k = next + word.Length;
                    while (k < _text.Length && _text[k] is ' ' or '\t')
                    {
                        k++;
                    }

                    return k < _text.Length && _text[k] == '(' ? ControlFlow(pos, next, word, place) : Directive(pos, word);
                }

            case "functions" or "code":
                {
                    int open = SkipWhitespace(next + word.Length);
                    if (open < _text.Length && _text[open] == '{')
                    {
                        int close = CodeBlock(open + 1, RazorCodePlace.Members);
                        Blocks.Add(new RazorBlock(word, "@" + word, pos, Math.Min(close + 1, _text.Length), pos, word.Length + 1));
                        return Math.Min(close + 1, _text.Length);
                    }

                    return next + word.Length;
                }

            case "section":
                return Section(pos, next, place);
            case "helper":
                return next + word.Length;
        }

        if (DirectiveWords.Contains(word))
        {
            return Directive(pos, word);
        }

        return ImplicitExpression(next, place, limit);
    }

    private int ImplicitExpression(int start, RazorCodePlace place, int limit)
    {
        int i = start;
        string word = Word(i);
        i += word.Length;
        if (word == "await")
        {
            while (i < limit && _text[i] == ' ')
            {
                i++;
            }

            i += Word(i).Length;
        }

        while (i < limit)
        {
            char c = _text[i];
            if (c is '(' or '[')
            {
                int close = Balanced(i);
                if (close >= limit)
                {
                    break;
                }

                i = close + 1;
            }
            else if (c == '.' && i + 1 < limit && (char.IsLetter(_text[i + 1]) || _text[i + 1] == '_'))
            {
                i += 1 + Word(i + 1).Length;
            }
            else if (c == '?' && i + 2 < limit && _text[i + 1] == '.' && (char.IsLetter(_text[i + 2]) || _text[i + 2] == '_'))
            {
                i += 2 + Word(i + 2).Length;
            }
            else if (c == '?' && i + 1 < limit && _text[i + 1] == '[')
            {
                int close = Balanced(i + 1);
                if (close >= limit)
                {
                    break;
                }

                i = close + 1;
            }
            else if (c == '!' && i + 1 < limit && _text[i + 1] is '.' or '[')
            {
                i++;
            }
            else
            {
                break;
            }
        }

        if (i > start)
        {
            Code.Add(new RazorCode(RazorCodeKind.Expression, place, start, i - start));
            CSharpSpans.Add((start, i - start));
        }

        return Math.Max(i, start + 1);
    }

    /// <summary><c>@if (…) { … } else { … }</c> and the other statements: header and closing brace as C#, the body as code.</summary>
    private int ControlFlow(int at, int keyword, string word, RazorCodePlace place)
    {
        int i = Header(keyword, word);
        if (i < 0)
        {
            return keyword + word.Length;
        }

        int end = Body(keyword, i, place);
        string label = _text[keyword..Math.Min(_text.Length, _text.IndexOf('\n', keyword) is var eol and >= 0 ? eol : _text.Length)].Trim().TrimEnd('{').Trim();
        int last = end;

        // else / else if, catch / finally, and do's while (…);
        while (true)
        {
            int j = SkipWhitespace(end);
            string next = j < _text.Length && char.IsLetter(_text[j]) ? Word(j) : "";
            bool continues = (word is "if" && next == "else") || (word is "try" && next is "catch" or "finally");
            if (word == "do" && next == "while")
            {
                int paren = SkipWhitespace(j + 5);
                if (paren < _text.Length && _text[paren] == '(')
                {
                    int close = Balanced(paren);
                    int semi = SkipWhitespace(close + 1);
                    int stop = semi < _text.Length && _text[semi] == ';' ? semi + 1 : Math.Min(close + 1, _text.Length);
                    Chunk(j, stop - j, place);
                    last = stop;
                }

                break;
            }

            if (!continues)
            {
                break;
            }

            int k = j + next.Length;
            if (next == "else")
            {
                int after = SkipWhitespace(k);
                if (after < _text.Length && Word(after) == "if")
                {
                    k = Header(after, "if");
                }
                else
                {
                    k = after < _text.Length && _text[after] == '{' ? after : -1;
                }
            }
            else
            {
                k = Header(j, next);
            }

            if (k < 0)
            {
                break;
            }

            // Header() returned the brace; the chunk runs from the keyword to it.
            end = Body(j, k, place);
            last = end;
        }

        Blocks.Add(new RazorBlock(word, label.Length > 60 ? label[..60] + "…" : label, at, last, at, word.Length + 1));
        return last;
    }

    /// <summary>The <c>{</c> after a statement's keyword and parenthesised part, or -1.</summary>
    private int Header(int keyword, string word)
    {
        int i = keyword + word.Length;
        if (word is not ("do" or "try" or "else" or "finally"))
        {
            i = SkipWhitespace(i);
            if (i < _text.Length && _text[i] == '(')
            {
                i = Balanced(i) + 1;
            }
            else if (word != "catch")
            {
                return -1;
            }
        }

        i = SkipWhitespace(i);
        return i < _text.Length && _text[i] == '{' ? i : -1;
    }

    /// <summary>The header chunk (keyword to <c>{</c>), the body's code, and the closing brace; returns after it.</summary>
    private int Body(int keyword, int brace, RazorCodePlace place)
    {
        Chunk(keyword, brace + 1 - keyword, place);
        int close = CodeBlock(brace + 1, place);
        if (close < _text.Length)
        {
            Chunk(close, 1, place);
            return close + 1;
        }

        Code.Add(new RazorCode(RazorCodeKind.Literal, place, _text.Length, 0, "}"));
        return _text.Length;
    }

    private int Section(int at, int keyword, RazorCodePlace place)
    {
        int nameStart = SkipWhitespace(keyword + "section".Length);
        string name = Word(nameStart);
        int open = SkipWhitespace(nameStart + name.Length);
        if (name.Length == 0 || open >= _text.Length || _text[open] != '{')
        {
            return keyword + "section".Length;
        }

        Directives.Add(new RazorDirective("section", at, open, [(nameStart, name.Length)]));
        int close = Markup(open + 1, _text.Length, stopAtBrace: true, place);
        int end = Math.Min(close + 1, _text.Length);
        Blocks.Add(new RazorBlock("section", "section " + name, at, end, nameStart, name.Length));
        return end;
    }

    /// <summary>A directive to the end of its line: <c>@model T</c>, <c>@inject T Name</c>, <c>@using N</c>…</summary>
    private int Directive(int at, string word)
    {
        int start = at + 1 + word.Length;
        int eol = _text.IndexOf('\n', start);
        int end = eol < 0 ? _text.Length : eol;
        int s = start;
        while (s < end && char.IsWhiteSpace(_text[s]))
        {
            s++;
        }

        int e = end;
        while (e > s && (char.IsWhiteSpace(_text[e - 1]) || _text[e - 1] == ';'))
        {
            e--;
        }

        List<(int, int)> parts = new List<(int, int)>();
        if (e > s)
        {
            if (word == "inject")
            {
                // "IFoo<Bar> Name": the last word is the property.
                int nameStart = e;
                while (nameStart > s && (char.IsLetterOrDigit(_text[nameStart - 1]) || _text[nameStart - 1] == '_'))
                {
                    nameStart--;
                }

                int typeEnd = nameStart;
                while (typeEnd > s && char.IsWhiteSpace(_text[typeEnd - 1]))
                {
                    typeEnd--;
                }

                if (typeEnd > s && nameStart < e)
                {
                    parts.Add((s, typeEnd - s));
                    parts.Add((nameStart, e - nameStart));
                }
            }
            else
            {
                parts.Add((s, e - s));
            }
        }

        if (word is "model" or "inject" or "inherits" or "using" or "implements" or "attribute" or "typeparam" or "namespace")
        {
            foreach ((int, int) part in parts)
            {
                CSharpSpans.Add(part);
            }
        }

        Directives.Add(new RazorDirective(word, at, end, parts));
        return end;
    }

    // ---------------------------------------------------------------- code

    /// <summary>
    /// C# from <paramref name="pos"/> to the brace closing the block it is in (returned, not consumed). Strings, chars and
    /// comments are skipped as C# lexes them; an element at the start of a statement, <c>@:</c> and <c>&lt;text&gt;</c>
    /// switch to markup until it ends.
    /// </summary>
    private int CodeBlock(int pos, RazorCodePlace place)
    {
        int depth = 1;
        int chunk = pos;
        char last = '{';
        int len = _text.Length;
        while (pos < len)
        {
            char c = _text[pos];
            char next = pos + 1 < len ? _text[pos + 1] : '\0';
            if (c == '/' && next == '/')
            {
                int eol = _text.IndexOf('\n', pos);
                pos = eol < 0 ? len : eol;
                continue;
            }

            if (c == '/' && next == '*')
            {
                int close = _text.IndexOf("*/", pos + 2, StringComparison.Ordinal);
                pos = close < 0 ? len : close + 2;
                continue;
            }

            if (c is '"' or '\'' || (c is '@' or '$' && next is '"' || (c is '$' && next == '@') || (c == '@' && next == '$')))
            {
                pos = SkipCSharpString(pos);
                last = '"';
                continue;
            }

            if (c == '{')
            {
                depth++;
            }
            else if (c == '}')
            {
                depth--;
                if (depth == 0)
                {
                    Chunk(chunk, pos - chunk, place);
                    return pos;
                }
            }
            else if (c == '@')
            {
                if (next == ':')
                {
                    Chunk(chunk, pos - chunk, place);
                    pos = MarkupLine(pos + 2, place);
                    chunk = pos;
                    last = ';';
                    continue;
                }

                if (next == '<')
                {
                    // A template (@<td>@item.Name</td>) stands for a delegate; its markup isn't C#.
                    Chunk(chunk, pos - chunk, place);
                    pos = MarkupElement(pos + 1, place);
                    Code.Add(new RazorCode(RazorCodeKind.Literal, place, pos, 0, "null"));
                    chunk = pos;
                    continue;
                }

                if (next == '*')
                {
                    Chunk(chunk, pos - chunk, place);
                    int close = _text.IndexOf("*@", pos + 2, StringComparison.Ordinal);
                    pos = close < 0 ? len : close + 2;
                    chunk = pos;
                    continue;
                }

                if (next is '(' or '{' || (char.IsLetter(next) && !IsVerbatimIdentifierContext(last)))
                {
                    // A transition inside code (Razor reports it, but it's common): read it as markup would.
                    Chunk(chunk, pos - chunk, place);
                    pos = Transition(pos, place);
                    chunk = pos;
                    last = ';';
                    continue;
                }
            }
            else if (c == '<' && last is ';' or '{' or '}' or ':' && (char.IsLetter(next) || next == '!'))
            {
                Chunk(chunk, pos - chunk, place);
                pos = Starts(pos, "<text>") ? TextTag(pos, place) : MarkupElement(pos, place);
                chunk = pos;
                last = ';';
                continue;
            }

            if (!char.IsWhiteSpace(c))
            {
                last = c;
            }

            pos++;
        }

        Chunk(chunk, len - chunk, place);
        return len;
    }

    /// <summary>"@class" as a C# verbatim identifier, after a dot or an operator in an expression.</summary>
    private static bool IsVerbatimIdentifierContext(char last) => last is '.' or '(' or ',' or '=' or '+' or '-' or '*' or '/' or '?' or '!' or '&' or '|' or '[';

    private int TextTag(int pos, RazorCodePlace place)
    {
        int start = pos + "<text>".Length;
        int close = IndexOfIgnoreCase("</text>", start);
        int end = close < 0 ? _text.Length : close;
        for (int i = start; i < end;)
        {
            i = _text[i] == '@' ? Math.Max(Transition(i, place, end), i + 1) : i + 1;
        }

        return close < 0 ? _text.Length : close + "</text>".Length;
    }

    private void Chunk(int start, int length, RazorCodePlace place)
    {
        if (length <= 0)
        {
            return;
        }

        Code.Add(new RazorCode(RazorCodeKind.Chunk, place, start, length));
        CSharpSpans.Add((start, length));
    }

    /// <summary>Past a C# string or char literal at <paramref name="pos"/> (regular, verbatim, interpolated, raw).</summary>
    private int SkipCSharpString(int pos)
    {
        int len = _text.Length;
        bool verbatim = false;
        bool interpolated = false;
        int i = pos;
        while (i < len && _text[i] is '@' or '$')
        {
            verbatim |= _text[i] == '@';
            interpolated |= _text[i] == '$';
            i++;
        }

        if (i >= len)
        {
            return len;
        }

        char quote = _text[i];
        if (quote == '"' && Starts(i, "\"\"\""))
        {
            int close = _text.IndexOf("\"\"\"", i + 3, StringComparison.Ordinal);
            return close < 0 ? len : close + 3;
        }

        i++;
        int braces = 0;
        while (i < len)
        {
            char c = _text[i];
            if (!verbatim && c == '\\')
            {
                i += 2;
                continue;
            }

            if (interpolated && c == '{')
            {
                if (i + 1 < len && _text[i + 1] == '{')
                {
                    i += 2;
                    continue;
                }

                braces++;
            }
            else if (interpolated && c == '}' && braces > 0)
            {
                braces--;
            }
            else if (braces > 0 && c == '"')
            {
                // A string inside an interpolation hole.
                i = SkipCSharpString(i);
                continue;
            }
            else if (c == quote && braces == 0)
            {
                if (verbatim && i + 1 < len && _text[i + 1] == quote)
                {
                    i += 2;
                    continue;
                }

                return i + 1;
            }
            else if (c == '\n' && !verbatim && quote == '\'')
            {
                return i;
            }

            i++;
        }

        return len;
    }

    /// <summary>The index of the bracket closing the one at <paramref name="open"/>, skipping C# strings; the end of text if none.</summary>
    private int Balanced(int open)
    {
        (char opener, char closer) = _text[open] switch { '{' => ('{', '}'), '(' => ('(', ')'), _ => ('[', ']') };
        int depth = 0;
        for (int k = open; k < _text.Length; k++)
        {
            char c = _text[k];
            if (c is '"' or '\'' || (c is '@' or '$' && k + 1 < _text.Length && _text[k + 1] is '"' or '$' or '@'))
            {
                k = SkipCSharpString(k) - 1;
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

        return _text.Length;
    }

    private string Word(int at)
    {
        int end = at;
        while (end < _text.Length && (char.IsLetterOrDigit(_text[end]) || _text[end] == '_'))
        {
            end++;
        }

        return _text[at..end];
    }

    private int SkipWhitespace(int at)
    {
        while (at < _text.Length && char.IsWhiteSpace(_text[at]))
        {
            at++;
        }

        return at;
    }

    private bool Starts(int at, string value) => at + value.Length <= _text.Length && string.CompareOrdinal(_text, at, value, 0, value.Length) == 0;

    private int IndexOfIgnoreCase(string value, int from) => from >= _text.Length ? -1 : _text.IndexOf(value, from, StringComparison.OrdinalIgnoreCase);
}
