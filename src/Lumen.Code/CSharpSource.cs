using System.Globalization;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace Lumen.Code;

/// <summary>
/// Every C# parse of pull-request text goes through here. Roslyn's parser and lexer recurse without a stack guard on
/// some shapes (generic argument scans, parentheses, nested interpolations, <c>not</c> patterns, nested <c>#if</c>,
/// doc-comment XML), and so do it and the compiler on long chains that open no bracket (<c>a?.b?.c</c>,
/// <c>a ?? b ?? c</c>, <c>var b = a; var c = b;</c>). A stack overflow kills the engine: no catch can stop it. So a file is
/// measured first, in one pass and without recursion, and one past <see cref="MaxNesting"/>, <see cref="MaxChain"/> or
/// <see cref="MaxInference"/> is not parsed: it reads as a file holding only an <c>#error</c>, which every reader already
/// treats as unreadable (no facts, no links, no proofs).
/// </summary>
/// <remarks>
/// The measure over-approximates Roslyn's nesting: brackets, angle brackets in a statement, <c>#if</c> blocks,
/// doc-comment elements and runs of one repeated word add up. Text read as a string or comment still counts what
/// it opens while it lasts, so a literal that ends somewhere else than Roslyn thinks it does can't hide nesting; and
/// closing brackets inside an <c>#if</c> block or an interpolation hole can't take the count below where it started.
/// Real code stays far below the bound (tens), and Roslyn overflows a 1.5 MB thread-pool stack only past several hundred.
/// A chain is the words and operators since the last separator, added up over every bracket still open. Roslyn reads
/// <c>a + b + c</c> in a loop, so a binary operator is no link and ends what its operand added; anything that may be a
/// prefix instead (<c>(int)-(int)-x</c>) still counts.
/// </remarks>
internal static class CSharpSource
{
    public const int MaxNesting = 200;

    /// <summary>Words and operators in one expression or statement. Roslyn gives up or overflows from about 1,000.</summary>
    public const int MaxChain = 600;

    /// <summary>
    /// Locals whose <c>var</c> type or <c>const</c> value is worked out through one another. Roslyn overflows from under 500.
    /// </summary>
    public const int MaxInference = 200;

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

    /// <summary>What is known about one open bracket (or the file itself): the statement or argument being read in it.</summary>
    private sealed class Level(bool isBlock, bool isCall = false)
    {
        public bool IsBlock { get; } = isBlock;

        /// <summary>A bracket right after a name or value; any other round one may be a cast.</summary>
        public bool IsCall { get; } = isCall;

        /// <summary>Words and operators since the last separator.</summary>
        public int Chain { get; set; }

        /// <summary>The part of the chain since the last operator that nests to its right: gone after a binary operator.</summary>
        public int Operand { get; set; }

        public int Angles { get; set; }

        /// <summary>Something no type argument can hold came after a <c>&lt;</c>: it is probably a comparison.</summary>
        public bool IsComparing { get; set; }

        /// <summary>What commas after such a comparison ended: it counts again if the angle bracket does close.</summary>
        public int Held { get; set; }

        /// <summary>The body of a class, struct or interface: it holds members, not statements.</summary>
        public bool IsType { get; init; }

        /// <summary>The statement is nothing but modifiers so far, so <c>class</c> would declare a type.</summary>
        public bool OnlyModifiers { get; set; } = true;

        public bool DeclaresType { get; set; }

        /// <summary>The word before the next <c>=</c> is the name of a local constant.</summary>
        public bool IsConst { get; set; }

        /// <summary>A block just closed here: the next word says whether the statement goes on.</summary>
        public bool AfterBlock { get; set; }

        /// <summary>The next word is the name of an inferred local; in <c>var (a, b)</c> every word is, until the bracket closes.</summary>
        public bool ExpectsName { get; set; }

        public bool IsDeconstruction { get; set; }

        /// <summary>An inferred local got its value, so a comma starts another one.</summary>
        public bool HasInitializer { get; set; }

        /// <summary>The longest inference among the locals this statement reads.</summary>
        public int Reads { get; set; }

        /// <summary>The inferred locals this statement declares.</summary>
        public List<string> Declaring { get; } = [];

        /// <summary>Those declared so far in this scope, each with what its name meant outside it (0: nothing).</summary>
        public Dictionary<string, int> Declared { get; } = new(StringComparer.Ordinal);
    }

    private sealed class NestingScan(string text)
    {
        /// <summary>Words that carry a statement on after a closing brace; any other word there starts a new one.</summary>
        private static readonly HashSet<string> Continuations = new(StringComparer.Ordinal)
        {
            "else", "with", "switch", "as", "is", "and", "or", "not", "when", "in", "from", "let", "where", "join", "on", "equals",
            "orderby", "ascending", "descending", "group", "by", "into", "select",
        };

        /// <summary>Words after which a sign is a prefix, not a binary operator.</summary>
        private static readonly HashSet<string> Prefixes = new(Continuations, StringComparer.Ordinal)
        {
            "await", "return", "throw", "new", "out", "ref", "case", "yield", "stackalloc", "do", "goto",
        };

        private static readonly HashSet<string> Modifiers = new(StringComparer.Ordinal)
        {
            "public", "internal", "private", "protected", "file", "static", "sealed", "abstract", "partial", "unsafe", "new", "ref", "readonly", "record",
        };

        private readonly List<Level> _levels = [new Level(isBlock: true)];
        private readonly Dictionary<string, int> _inferred = new(StringComparer.Ordinal);
        private int _longest;
        private bool _hidesNames;
        private string _word = "";
        private int _chain;
        private bool _afterOperand;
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
                    _afterOperand = !open.InHole;
                    continue;
                }

                char c = text[i];
                char next = At(i + 1);
                if (IsNewLine(c))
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
                    int end = LineEnd(i);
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
                    _afterOperand = true;
                    Compares(_levels[^1]);
                    i = after;
                    continue;
                }

                if (c == '\'')
                {
                    i = CharLiteral(i);
                    _afterOperand = true;
                    Compares(_levels[^1]);
                    continue;
                }

                if (char.IsLetter(c) || c == '_' || (c == '@' && (char.IsLetter(next) || next == '_')))
                {
                    i = Word(c == '@' ? i + 1 : i);
                    continue;
                }

                _run = 0;
                _wordStart = -1;
                if (char.IsAsciiDigit(c))
                {
                    i = WordEnd(i);
                    _afterOperand = true;
                    Compares(_levels[^1]);
                    continue;
                }

                i = Punctuation(i, c, next);
            }

            return _tooDeep;
        }

        private int Punctuation(int i, char c, char next)
        {
            _strings.TryPeek(out Interpolation? hole);
            Level level = _levels[^1];
            bool afterOperand = _afterOperand;
            _afterOperand = false;
            switch (c)
            {
                case '=' or '!' or '>' when next == '=':
                case '&' or '|' when next == c:
                    if (c == '>')
                    {
                        _angles = Math.Max(0, _angles - 1);
                        level.Angles = Math.Max(0, level.Angles - 1);
                    }

                    Binary(level, afterOperand);
                    return i + 2;
                case '=' when next == '>':
                    _angles = Math.Max(0, _angles - 1);
                    level.DeclaresType = false;
                    Compares(level);
                    Nest(level);
                    return i + 2;
                case '-' when next == '>':
                case '?' when next == '.':
                    Link();
                    return i + 2;
                case '+' or '-' or '*' or '/' or '%' or '&' or '|' or '^':
                    Binary(level, afterOperand);
                    break;
                case '.' or '!' or '~':
                    Link();
                    break;
                case '(':
                    Link();
                    level.DeclaresType = false;
                    Open(isBlock: false, isCall: afterOperand);

                    // var (a, b) = ...: the brackets hold names, not values.
                    _levels[^1].IsDeconstruction = level.ExpectsName || level.IsDeconstruction;
                    level.ExpectsName = false;
                    break;
                case '[':
                    // Lists of attributes before a declaration are not a chain, nor part of the member before them.
                    if (level is { AfterBlock: true, IsType: true })
                    {
                        EndStatement(level);
                    }

                    if (level.Chain > 0)
                    {
                        Link();
                    }

                    Open(isBlock: false);
                    break;
                case ')' or ']':
                    _afterOperand = c == ']' || level.IsCall;
                    Close();
                    break;
                case '{':
                    _angles = 0;
                    if (hole is not null)
                    {
                        hole.HoleBraces++;
                    }

                    // What the statement declared so far is in scope in its block.
                    Infer(level);
                    Open(isBlock: true, isType: level.DeclaresType);
                    break;
                case '}' when hole is { HoleBraces: 0 }:
                    // The hole ends: whatever it left open (a format string's bracket) goes with it.
                    LeaveTo(hole.HoleDepth);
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
                    _levels[^1].AfterBlock = true;
                    _afterOperand = true;
                    break;
                case ';':
                    _angles = 0;
                    EndStatement(level);
                    break;
                case ',':
                    Comma(level);
                    break;
                case ':' when hole is { HoleBraces: 0 } && _depth == hole.HoleDepth + 1 && next != ':':
                    // A format string is the literal's text again: a quote in it ends the literal.
                    LeaveTo(hole.HoleDepth);
                    hole.InHole = false;
                    _angles = 0;
                    break;
                case ':' when next == ':':
                    Link();
                    return i + 2;
                case '<' when next is '<' or '=':
                    Binary(level, afterOperand);
                    return i + 2;
                case '<':
                    _angles++;
                    level.Angles++;
                    Nest(level);
                    break;
                case '>':
                    _angles = Math.Max(0, _angles - 1);
                    level.Angles = Math.Max(0, level.Angles - 1);
                    Nest(level);
                    if (GoesOnAfterAngle(i + 1))
                    {
                        _chain += level.Held;
                        level.Chain += level.Held;
                        level.Held = 0;
                        Check();
                    }

                    break;
                case '=':
                    level.DeclaresType = false;
                    Compares(level);
                    if (level is { IsConst: true, Declaring.Count: 0 })
                    {
                        level.Declaring.Add(_word);
                    }

                    level.HasInitializer = level.Declaring.Count > 0;
                    Nest(level);
                    break;
                default:
                    // An escape or an invisible character: two spellings of one name, so names can't be told apart any more.
                    _hidesNames |= c == '\\' || (i > 0 && char.GetUnicodeCategory(c) == UnicodeCategory.Format);
                    Nest(level);
                    break;
            }

            return i + 1;
        }

        private void Open(bool isBlock, bool isCall = false, bool isType = false)
        {
            _depth++;
            _levels.Add(new Level(isBlock, isCall) { IsType = isType });
            Check();
        }

        /// <summary>A word, a dot, a call or a prefix: part of one operand.</summary>
        private void Link()
        {
            _levels[^1].Chain++;
            _levels[^1].Operand++;
            _chain++;
            Check();
        }

        /// <summary>An operator whose right side nests in it: it counts until the statement or argument ends.</summary>
        private void Nest(Level level)
        {
            Link();
            level.Operand = 0;
        }

        private void Binary(Level level, bool afterOperand)
        {
            if (!afterOperand)
            {
                Link();
                return;
            }

            _chain -= level.Operand;
            level.Chain -= level.Operand;
            level.Operand = 0;
        }

        private void EndChain(Level level)
        {
            _chain -= level.Chain;
            level.Chain = 0;
            level.Operand = 0;
            level.AfterBlock = false;
        }

        private void EndStatement(Level level)
        {
            EndChain(level);
            Infer(level);
            level.Declaring.Clear();
            level.Angles = 0;
            level.IsComparing = false;
            level.Held = 0;
            level.Reads = 0;
            level.ExpectsName = false;
            level.HasInitializer = false;
            level.OnlyModifiers = true;
            level.DeclaresType = false;
            level.IsConst = false;
            if (level.IsType)
            {
                // No member sees another's locals.
                Forget(level);
            }
        }

        private static void Compares(Level level) => level.IsComparing |= level.Angles > 0;

        /// <summary>Whether what follows a closing angle bracket could carry on a name or an expression.</summary>
        private bool GoesOnAfterAngle(int at)
        {
            while (at < text.Length && char.IsWhiteSpace(text[at]))
            {
                at++;
            }

            char c = At(at);
            return char.IsLetter(c) || c is '_' or '@' ? Continuations.Contains(text[at..WordEnd(at)]) : !char.IsAsciiDigit(c) && c is not ('"' or '\'' or '-');
        }

        /// <summary>A comma ends an argument, but not a type argument: <c>a.b&lt;c, d&gt;.e</c> goes on.</summary>
        private void Comma(Level level)
        {
            if (level.Angles > 0)
            {
                Link();
                if (level.IsComparing)
                {
                    level.Held += level.Chain;
                    EndChain(level);
                }

                return;
            }

            bool another = level.HasInitializer;
            if (another)
            {
                EndStatement(level);
                level.ExpectsName = true;
            }
            else
            {
                EndChain(level);
            }
        }

        /// <summary>Each local the statement declares is inferred through the locals it reads.</summary>
        private void Infer(Level level)
        {
            if (level.Declaring.Count == 0)
            {
                return;
            }

            int length = (_hidesNames ? _longest : level.Reads) + 1;
            _longest = Math.Max(_longest, length);
            foreach (string name in level.Declaring)
            {
                int known = _inferred.GetValueOrDefault(name);
                _inferred[name] = level.Declared.TryAdd(name, known) ? length : Math.Max(known, length);
            }

            _tooDeep |= length > MaxInference;
        }

        /// <summary>The scope's locals go, and what their names meant outside it counts again.</summary>
        private void Forget(Level level)
        {
            foreach ((string name, int outside) in level.Declared)
            {
                if (outside == 0)
                {
                    _inferred.Remove(name);
                }
                else
                {
                    _inferred[name] = outside;
                }
            }

            level.Declared.Clear();
        }

        /// <summary>Leaves the brackets past <paramref name="depth"/>: a block's locals go with it, a bracket's belong to what holds it.</summary>
        private void LeaveTo(int depth)
        {
            while (_levels.Count > depth + 1)
            {
                Level level = _levels[^1];
                _levels.RemoveAt(_levels.Count - 1);
                Level parent = _levels[^1];
                _chain -= level.Chain;
                parent.Reads = Math.Max(parent.Reads, level.Reads);
                if (level.IsBlock)
                {
                    Forget(level);
                }
                else
                {
                    foreach ((string name, int outside) in level.Declared)
                    {
                        parent.Declared.TryAdd(name, outside);
                    }

                    parent.Declaring.AddRange(level.Declaring);
                }
            }

            _depth = depth;
        }

        private void Close()
        {
            int floor = _conditionalFloors.TryPeek(out int conditional) ? conditional : 0;
            if (_strings.TryPeek(out Interpolation? hole) && hole.InHole)
            {
                floor = Math.Max(floor, hole.HoleDepth + 1);
            }

            LeaveTo(Math.Max(floor, _depth - 1));
        }

        private void Check() => _tooDeep |= Score > MaxNesting || _chain > MaxChain;

        private int Word(int start)
        {
            int end = WordEnd(start);
            Follow(start, end);
            bool same = _wordStart >= 0 && end - start == _wordLength && string.CompareOrdinal(text, start, text, _wordStart, _wordLength) == 0;
            _run = same ? _run + 1 : 1;
            _wordStart = start;
            _wordLength = end - start;
            Check();
            return end;
        }

        /// <summary>One more word of the statement: a link in its chain, and perhaps a local it declares or reads.</summary>
        private void Follow(int start, int end)
        {
            Level level = _levels[^1];
            string word = text[start..end];
            bool isKeyword = start == 0 || text[start - 1] != '@';
            if (level.AfterBlock && !(isKeyword && Continuations.Contains(word)))
            {
                EndStatement(level);
            }
            else if (isKeyword && word == "case")
            {
                // Labels of one switch section stand side by side.
                EndChain(level);
            }

            level.AfterBlock = false;
            bool afterOperand = _afterOperand;
            _afterOperand = !(isKeyword && Prefixes.Contains(word));
            if (isKeyword && word == "or")
            {
                // a or b or c is read in a loop, like a + b + c.
                Binary(level, afterOperand);
            }
            else if (isKeyword && Continuations.Contains(word))
            {
                Nest(level);
            }
            else
            {
                Link();
            }

            level.DeclaresType |= isKeyword && level.OnlyModifiers && (word is "class" or "struct" or "interface");
            level.OnlyModifiers &= isKeyword && Modifiers.Contains(word);
            _word = word;
            if (isKeyword && word == "const")
            {
                // The compiler works out constant fields in a loop, but local constants by recursion.
                level.IsConst = !level.IsType;
            }
            else if (isKeyword && word == "var")
            {
                level.ExpectsName = true;
            }
            else if (level.ExpectsName || level.IsDeconstruction)
            {
                level.ExpectsName = false;
                level.Declaring.Add(word);
            }
            else if (_inferred.TryGetValue(word, out int length))
            {
                level.Reads = Math.Max(level.Reads, length);
            }
        }

        private int WordEnd(int start)
        {
            int end = start;
            while (end < text.Length && (char.IsLetterOrDigit(text[end]) || text[end] == '_'))
            {
                end++;
            }

            return end;
        }

        /// <summary>What ends a line for Roslyn, which is more than <c>\n</c>.</summary>
        private static bool IsNewLine(char c) => c is '\n' or '\r' or '\u0085' or '\u2028' or '\u2029';

        private int LineEnd(int at)
        {
            int end = at;
            while (end < text.Length && !IsNewLine(text[end]))
            {
                end++;
            }

            return end;
        }

        /// <summary>A preprocessor line: <c>#if</c> and <c>#endif</c> nest; the rest of the line is read as text.</summary>
        private int Directive(int at)
        {
            int end = LineEnd(at);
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
                else if (c == '#' && k > start && IsNewLine(text[k - 1]) && IsKeyword(k + 1, end, "if"))
                {
                    open++;
                }
                else if (c == '#' && _conditionals > 0 && StartsLine(k, start) && EndsInactiveCode(k + 1, end))
                {
                    // Where the block is not compiled there is no literal here, and what follows is code this scan can't see.
                    _tooDeep = true;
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

        /// <summary>In code that isn't compiled only these directives do anything; <c>#nullable</c> or <c>#region</c> don't.</summary>
        private bool EndsInactiveCode(int at, int end)
        {
            while (at < end && (text[at] is ' ' or '\t'))
            {
                at++;
            }

            return IsKeyword(at, end, "endif") || IsKeyword(at, end, "else") || IsKeyword(at, end, "elif");
        }

        private bool StartsLine(int at, int start)
        {
            int k = at - 1;
            while (k >= start && text[k] is ' ' or '\t')
            {
                k--;
            }

            return k >= start && IsNewLine(text[k]);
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
            while (k < text.Length && text[k] != '\'' && !IsNewLine(text[k]))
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
                else if (quote == Quote.Regular && IsNewLine(c))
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

                if ((open.Quote == Quote.Regular && IsNewLine(c)) || (c == '"' && !(open.Quote == Quote.Verbatim && At(k + 1) == '"')))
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
            Open(isBlock: true);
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
