using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace Lumen.Code;

/// <summary>
/// Every C# parse of pull-request text goes through here. Roslyn's parser and lexer recurse without a stack guard on
/// some shapes (generic argument scans, parentheses, nested interpolations, <c>not</c> patterns, nested <c>#if</c>,
/// doc-comment XML), and a stack overflow kills the engine: no catch can stop it. So a file is measured first, in one
/// pass and without recursion, and one nested past <see cref="MaxNesting"/> is not parsed: it reads as a file holding
/// only an <c>#error</c>, which every reader already treats as unreadable (no facts, no links, no proofs).
/// </summary>
/// <remarks>
/// The measure over-approximates Roslyn's nesting: brackets, angle brackets in a statement, <c>#if</c> blocks,
/// doc-comment elements and runs of one repeated word add up. Text read as a string or comment still counts what
/// it opens while it lasts, so a literal that ends somewhere else than Roslyn thinks it does can't hide nesting; and
/// closing brackets inside an <c>#if</c> block or an interpolation hole can't take the count below where it started.
/// Real code stays far below the bound (tens), and Roslyn overflows a 1.5 MB thread-pool stack only past several hundred.
/// </remarks>
internal static class CSharpSource
{
    public const int MaxNesting = 200;

    private const string Unreadable = "#error This file is nested too deeply to be read safely.\n";

    public static SyntaxTree Parse(string text, CSharpParseOptions options, string path = "") =>
        CSharpSyntaxTree.ParseText(Readable(text), options, path);

    /// <summary>The text itself, or the unreadable stand-in when it is nested too deeply: for text handed to a workspace.</summary>
    public static string Readable(string text) => IsTooDeep(text) ? Unreadable : text;

    public static bool IsTooDeep(string text) => new NestingScan(text).TooDeep();

    private enum Quote
    {
        Regular,
        Verbatim,
        Raw,
    }

    /// <summary>An interpolated string the scan is inside: its kind and whether it is in a hole (code) or its text.</summary>
    private sealed class Interpolation(Quote quote, int quotes, int dollars)
    {
        public Quote Quote { get; } = quote;

        public int Quotes { get; } = quotes;

        public int Dollars { get; } = dollars;

        public bool InHole { get; set; }

        public int HoleBraces { get; set; }

        public int HoleDepth { get; set; }
    }

    private sealed class NestingScan(string text)
    {
        private readonly Stack<Interpolation> _strings = new();
        private readonly Stack<int> _conditionalFloors = new();
        private int _depth;
        private int _angles;
        private int _conditionals;
        private int _doc;
        private int _run;
        private int _transient;
        private int _wordStart = -1;
        private int _wordLength;
        private bool _tooDeep;

        private int Score => _depth + _angles + _conditionals + _doc + _run + _transient;

        public bool TooDeep()
        {
            int i = 0;
            bool lineStart = true;
            while (i < text.Length && !_tooDeep)
            {
                if (_strings.TryPeek(out Interpolation? open) && !open.InHole)
                {
                    i = InterpolatedText(i, open);
                    continue;
                }

                char c = text[i];
                char next = At(i + 1);
                if (c == '\n')
                {
                    lineStart = true;
                    i++;
                    continue;
                }

                if (char.IsWhiteSpace(c))
                {
                    i++;
                    continue;
                }

                if (c == '#' && lineStart)
                {
                    i = Directive(i);
                    continue;
                }

                lineStart = false;
                if (c == '/' && next == '/')
                {
                    int eol = text.IndexOf('\n', i);
                    int end = eol < 0 ? text.Length : eol;
                    if (At(i + 2) == '/')
                    {
                        DocText(i + 3, end);
                    }
                    else
                    {
                        Literal(i + 2, end);
                    }

                    i = end;
                    continue;
                }

                if (c == '/' && next == '*')
                {
                    int close = text.IndexOf("*/", i + 2, StringComparison.Ordinal);
                    int end = close < 0 ? text.Length : close;
                    if (At(i + 2) == '*')
                    {
                        DocText(i + 3, end);
                    }
                    else
                    {
                        Literal(i + 2, end);
                    }

                    i = close < 0 ? text.Length : close + 2;
                    continue;
                }

                _doc = 0;
                if (StringStart(i) is { } after)
                {
                    i = after;
                    continue;
                }

                if (c == '\'')
                {
                    i = CharLiteral(i);
                    continue;
                }

                if (char.IsLetter(c) || c == '_' || (c == '@' && (char.IsLetter(next) || next == '_')))
                {
                    i = Word(c == '@' ? i + 1 : i);
                    continue;
                }

                _run = 0;
                _wordStart = -1;
                i = Punctuation(i, c, next);
            }

            return _tooDeep;
        }

        private int Punctuation(int i, char c, char next)
        {
            _strings.TryPeek(out Interpolation? hole);
            switch (c)
            {
                case '(' or '[':
                    Open();
                    break;
                case ')' or ']':
                    Close();
                    break;
                case '{':
                    _angles = 0;
                    if (hole is not null)
                    {
                        hole.HoleBraces++;
                    }

                    Open();
                    break;
                case '}' when hole is { HoleBraces: 0 }:
                    // The hole ends: whatever it left open (a format string's bracket) goes with it.
                    _depth = hole.HoleDepth;
                    hole.InHole = false;
                    _angles = 0;
                    return i + Math.Min(hole.Dollars, Run(i, '}'));
                case '}':
                    _angles = 0;
                    if (hole is not null)
                    {
                        hole.HoleBraces--;
                    }

                    Close();
                    break;
                case ';':
                    _angles = 0;
                    break;
                case '<' when next is '<' or '=':
                    return i + 2;
                case '<':
                    _angles++;
                    Check();
                    break;
                case '>':
                    _angles = Math.Max(0, _angles - 1);
                    break;
            }

            return i + 1;
        }

        private void Open()
        {
            _depth++;
            Check();
        }

        private void Close()
        {
            int floor = _conditionalFloors.TryPeek(out int conditional) ? conditional : 0;
            if (_strings.TryPeek(out Interpolation? hole) && hole.InHole)
            {
                floor = Math.Max(floor, hole.HoleDepth + 1);
            }

            _depth = Math.Max(floor, _depth - 1);
        }

        private void Check() => _tooDeep |= Score > MaxNesting;

        private int Word(int start)
        {
            int end = start;
            while (end < text.Length && (char.IsLetterOrDigit(text[end]) || text[end] == '_'))
            {
                end++;
            }

            bool same = _wordStart >= 0 && end - start == _wordLength && string.CompareOrdinal(text, start, text, _wordStart, _wordLength) == 0;
            _run = same ? _run + 1 : 1;
            _wordStart = start;
            _wordLength = end - start;
            Check();
            return end;
        }

        /// <summary>A preprocessor line: <c>#if</c> and <c>#endif</c> nest; the rest of the line is read as text.</summary>
        private int Directive(int at)
        {
            int eol = text.IndexOf('\n', at);
            int end = eol < 0 ? text.Length : eol;
            int k = at + 1;
            while (k < end && text[k] is ' ' or '\t')
            {
                k++;
            }

            if (IsKeyword(k, end, "if"))
            {
                _conditionals++;
                _conditionalFloors.Push(_depth);
                Check();
            }
            else if (IsKeyword(k, end, "endif") && _conditionals > 0)
            {
                _conditionals--;
                _conditionalFloors.Pop();
            }

            Literal(k, end);
            return end;
        }

        private bool IsKeyword(int at, int end, string word) =>
            at + word.Length <= end && string.CompareOrdinal(text, at, word, 0, word.Length) == 0
            && (at + word.Length == end || !char.IsLetterOrDigit(text[at + word.Length]));

        /// <summary>
        /// Text that isn't code (a comment, a string, a directive's line): what it opens counts while it lasts, and so do
        /// repeated words and <c>#if</c> lines, in case it isn't the literal Roslyn reads.
        /// </summary>
        private void Literal(int start, int end)
        {
            int open = 0;
            int run = 0;
            int lastWord = -1;
            int lastLength = 0;
            for (int k = start; k < end && !_tooDeep; k++)
            {
                char c = text[k];
                if (c is '(' or '[' or '{' or '<')
                {
                    open++;
                }
                else if (c is ')' or ']' or '}' or '>')
                {
                    open = Math.Max(0, open - 1);
                }
                else if (char.IsLetter(c) || c == '_')
                {
                    int w = k;
                    while (w < end && (char.IsLetterOrDigit(text[w]) || text[w] == '_'))
                    {
                        w++;
                    }

                    bool same = lastWord >= 0 && w - k == lastLength && string.CompareOrdinal(text, k, text, lastWord, lastLength) == 0;
                    run = same ? run + 1 : 1;
                    lastWord = k;
                    lastLength = w - k;
                    k = w - 1;
                }
                else if (c == '#' && k > start && text[k - 1] == '\n' && IsKeyword(k + 1, end, "if"))
                {
                    open++;
                }
                else if (!char.IsWhiteSpace(c))
                {
                    run = 0;
                    lastWord = -1;
                }

                _transient = open + run;
                Check();
            }

            _transient = 0;
        }

        /// <summary>A doc comment's XML: elements nest across its lines until code comes.</summary>
        private void DocText(int start, int end)
        {
            for (int k = start; k < end && !_tooDeep; k++)
            {
                if (text[k] == '<' && k + 1 < end && text[k + 1] == '/')
                {
                    _doc = Math.Max(0, _doc - 1);
                }
                else if (text[k] == '<' && k + 1 < end && (char.IsLetter(text[k + 1]) || text[k + 1] == '_'))
                {
                    _doc++;
                    Check();
                }
                else if (text[k] == '/' && k + 1 < end && text[k + 1] == '>')
                {
                    _doc = Math.Max(0, _doc - 1);
                }
            }

            Literal(start, end);
        }

        private int CharLiteral(int at)
        {
            int k = at + 1;
            while (k < text.Length && text[k] is not ('\'' or '\n'))
            {
                k += text[k] == '\\' ? 2 : 1;
            }

            int end = Math.Min(k, text.Length);
            Literal(at + 1, end);
            return end < text.Length && text[end] == '\'' ? end + 1 : end;
        }

        /// <summary>A string literal at <paramref name="at"/>: returns the index after it (or after an interpolated string's opening), or null if none starts here.</summary>
        private int? StringStart(int at)
        {
            int k = at;
            int dollars = 0;
            bool verbatim = false;
            while (k < text.Length && text[k] is '$' or '@')
            {
                dollars += text[k] == '$' ? 1 : 0;
                verbatim |= text[k] == '@';
                k++;
            }

            if (k >= text.Length || text[k] != '"' || k - at > dollars + 1)
            {
                return null;
            }

            int quotes = Run(k, '"');
            Quote quote = quotes >= 3 ? Quote.Raw : verbatim ? Quote.Verbatim : Quote.Regular;
            if (quote != Quote.Raw)
            {
                quotes = 1;
            }

            int contentStart = k + quotes;
            if (dollars > 0)
            {
                _strings.Push(new Interpolation(quote, quotes, dollars));
                return contentStart;
            }

            int end = StringEnd(contentStart, quote, quotes);
            Literal(contentStart, Math.Min(end, text.Length));
            return end;
        }

        /// <summary>The index after the closing quote of a plain (not interpolated) string whose text starts at <paramref name="k"/>.</summary>
        private int StringEnd(int k, Quote quote, int quotes)
        {
            while (k < text.Length)
            {
                char c = text[k];
                if (quote == Quote.Raw)
                {
                    if (c == '"' && Run(k, '"') >= quotes)
                    {
                        return k + quotes;
                    }
                }
                else if (quote == Quote.Regular && c == '\\')
                {
                    k += 2;
                    continue;
                }
                else if (quote == Quote.Regular && c == '\n')
                {
                    return k;
                }
                else if (c == '"')
                {
                    if (quote == Quote.Verbatim && At(k + 1) == '"')
                    {
                        k += 2;
                        continue;
                    }

                    return k + 1;
                }

                k++;
            }

            return text.Length;
        }

        /// <summary>An interpolated string's text up to its next hole (entered) or its end (left).</summary>
        private int InterpolatedText(int start, Interpolation open)
        {
            int k = start;
            while (k < text.Length)
            {
                char c = text[k];
                if (open.Quote == Quote.Raw)
                {
                    if (c == '"' && Run(k, '"') >= open.Quotes)
                    {
                        Literal(start, k);
                        _strings.Pop();
                        return k + open.Quotes;
                    }

                    if (c == '{' && Run(k, '{') is var braces && braces >= open.Dollars)
                    {
                        Literal(start, k);
                        return EnterHole(open, k + braces);
                    }

                    k++;
                    continue;
                }

                if (open.Quote == Quote.Regular && c == '\\')
                {
                    k += 2;
                    continue;
                }

                if ((open.Quote == Quote.Regular && c == '\n') || (c == '"' && !(open.Quote == Quote.Verbatim && At(k + 1) == '"')))
                {
                    Literal(start, k);
                    _strings.Pop();
                    return c == '"' ? k + 1 : k;
                }

                if (c is '"' or '{' or '}' && At(k + 1) == c)
                {
                    k += 2;
                    continue;
                }

                if (c == '{')
                {
                    Literal(start, k);
                    return EnterHole(open, k + 1);
                }

                k++;
            }

            Literal(start, text.Length);
            _strings.Pop();
            return text.Length;
        }

        private int EnterHole(Interpolation open, int after)
        {
            open.InHole = true;
            open.HoleBraces = 0;
            open.HoleDepth = _depth;
            _wordStart = -1;
            Open();
            return after;
        }

        private int Run(int at, char c)
        {
            int k = at;
            while (k < text.Length && text[k] == c)
            {
                k++;
            }

            return k - at;
        }

        private char At(int index) => index < text.Length ? text[index] : '\0';
    }
}
