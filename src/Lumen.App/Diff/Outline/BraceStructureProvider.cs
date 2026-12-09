using System.Text.RegularExpressions;

namespace Lumen.App.Diff.Outline;

/// <summary>
/// Structure without a compiler: braces (skipping strings and comments) for C#, JavaScript/TypeScript, CSS/SCSS and
/// the C# parts of Razor; <c>#region</c> markers; multi-line comments; runs of <c>using</c>/<c>import</c> lines; and
/// Razor markup elements by indentation. Names come from the line that opens each block. Good enough to fold and to
/// name the enclosing type and member; the engine's outline replaces it where it can (see
/// <see cref="ICodeStructureProvider"/>).
/// </summary>
public sealed partial class BraceStructureProvider : ICodeStructureProvider
{
    public static readonly BraceStructureProvider Instance = new();

    private enum Language
    {
        None,
        CSharp,
        Script,
        Style,
        Razor,
    }

    private static readonly HashSet<string> ControlWords = new(StringComparer.Ordinal)
    {
        "if", "else", "for", "foreach", "while", "do", "switch", "try", "catch", "finally", "using", "lock", "fixed",
        "unsafe", "checked", "unchecked", "return", "new", "get", "set", "init", "add", "remove", "await", "yield",
        "when", "with", "case", "default", "throw", "typeof", "nameof", "sizeof", "base", "this", "where",
    };

    public ValueTask<CodeStructure> GetStructureAsync(string path, LineSide side, string text, CancellationToken cancellationToken) =>
        ValueTask.FromResult(Read(path, text));

    /// <summary>The structure of <paramref name="text"/>, read as the language <paramref name="path"/>'s extension names.</summary>
    public static CodeStructure Read(string path, string text)
    {
        Language language = LanguageOf(path);
        if (language == Language.None || text.Length == 0)
        {
            return CodeStructure.Empty;
        }

        string[] lines = text.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
        List<StructureRange> ranges = new List<StructureRange>();
        Braces(lines, language, ranges);
        Regions(lines, ranges);
        Imports(lines, language, ranges);
        if (language == Language.Razor)
        {
            Markup(lines, ranges);
        }

        // One range per start line and kind: a brace block and its region marker can coincide.
        return new CodeStructure(ranges.DistinctBy(r => (r.StartLine, r.EndLine)));
    }

    private static Language LanguageOf(string path) => Path.GetExtension(path).ToLowerInvariant() switch
    {
        ".cs" or ".csx" => Language.CSharp,
        ".js" or ".jsx" or ".mjs" or ".cjs" or ".ts" or ".tsx" or ".mts" or ".cts" or ".json" => Language.Script,
        ".css" or ".scss" or ".less" => Language.Style,
        ".cshtml" or ".razor" => Language.Razor,
        _ => Language.None,
    };

    /// <summary>Walks the text once, matching braces outside strings and comments.</summary>
    private static void Braces(string[] lines, Language language, List<StructureRange> ranges)
    {
        Stack<(int Line, int HeaderLine)> open = new Stack<(int Line, int HeaderLine)>();
        bool inBlockComment = false;
        int blockCommentStart = 0;
        bool inVerbatim = false;
        bool inTemplate = false;
        (int Start, int End) lineComments = (Start: 0, End: 0);
        string? lineCommentStyle = language == Language.Style ? null : "//";

        for (int index = 0; index < lines.Length; index++)
        {
            string line = lines[index];
            int number = index + 1;
            char? quote = null;
            string trimmed = line.TrimStart();

            // Runs of documentation (///) or line comments fold as one comment.
            bool isLineComment = !inBlockComment && !inVerbatim && !inTemplate && lineCommentStyle is not null && trimmed.StartsWith(lineCommentStyle, StringComparison.Ordinal)
                && !RegionStart().IsMatch(trimmed) && !RegionEnd().IsMatch(trimmed);
            if (isLineComment)
            {
                lineComments = lineComments.End == number - 1 && lineComments.Start > 0 ? (lineComments.Start, number) : (number, number);
            }
            else
            {
                FlushComments(ranges, lineComments);
                lineComments = (0, 0);
            }

            for (int i = 0; i < line.Length; i++)
            {
                char c = line[i];
                char next = i + 1 < line.Length ? line[i + 1] : '\0';
                if (inBlockComment)
                {
                    if (c == '*' && next == '/')
                    {
                        inBlockComment = false;
                        i++;
                        if (number > blockCommentStart)
                        {
                            ranges.Add(new StructureRange(blockCommentStart, number, StructureKind.Comment, "/* … */"));
                        }
                    }

                    continue;
                }

                if (inVerbatim)
                {
                    if (c == '"' && next == '"')
                    {
                        i++;
                    }
                    else if (c == '"')
                    {
                        inVerbatim = false;
                    }

                    continue;
                }

                if (inTemplate)
                {
                    if (c == '\\')
                    {
                        i++;
                    }
                    else if (c == '`')
                    {
                        inTemplate = false;
                    }

                    continue;
                }

                if (quote is { } q)
                {
                    if (c == '\\' && language != Language.Style)
                    {
                        i++;
                    }
                    else if (c == q)
                    {
                        quote = null;
                    }

                    continue;
                }

                if (c == '/' && next == '*')
                {
                    inBlockComment = true;
                    blockCommentStart = number;
                    i++;
                    continue;
                }

                if (lineCommentStyle is not null && c == '/' && next == '/')
                {
                    break;
                }

                if (language == Language.Razor && c == '@' && next == '*')
                {
                    // Razor comment @* … *@: treat like a block comment ending at "*@".
                    (int Line, int Column) end = FindRazorCommentEnd(lines, index, i + 2);
                    if (end.Line > index)
                    {
                        ranges.Add(new StructureRange(number, end.Line + 1, StructureKind.Comment, "@* … *@"));
                        index = end.Line;
                        line = lines[index];
                        number = index + 1;
                    }

                    i = end.Column;
                    continue;
                }

                switch (c)
                {
                    case '@' when next == '"' && language is Language.CSharp or Language.Razor:
                        inVerbatim = true;
                        i++;
                        break;
                    case '$' or '@' when next is '@' or '$' && i + 2 < line.Length && line[i + 2] == '"' && language is Language.CSharp or Language.Razor:
                        inVerbatim = true;
                        i += 2;
                        break;
                    case '`' when language == Language.Script:
                        inTemplate = true;
                        break;
                    case '"':
                        quote = '"';
                        break;

                    // In Razor markup an apostrophe is usually prose ("don't"), so only C# and scripts track ' strings.
                    case '\'' when language is not Language.Razor:
                        quote = '\'';
                        break;
                    case '{':
                        open.Push((number, HeaderLine(lines, index, i)));
                        break;
                    case '}' when open.Count > 0:
                        (int openLine, int headerLine) = open.Pop();
                        if (number > openLine || number > headerLine)
                        {
                            (StructureKind kind, string name) = Classify(lines, headerLine - 1, openLine - 1, language);
                            ranges.Add(new StructureRange(headerLine, number, kind, name));
                        }

                        break;
                }
            }
        }

        FlushComments(ranges, lineComments);
    }

    private static void FlushComments(List<StructureRange> ranges, (int Start, int End) run)
    {
        if (run.Start > 0 && run.End > run.Start)
        {
            ranges.Add(new StructureRange(run.Start, run.End, StructureKind.Comment, "// …"));
        }
    }

    private static (int Line, int Column) FindRazorCommentEnd(string[] lines, int line, int column)
    {
        for (int l = line; l < lines.Length; l++)
        {
            int at = lines[l].IndexOf("*@", l == line ? Math.Min(column, lines[l].Length) : 0, StringComparison.Ordinal);
            if (at >= 0)
            {
                return (l, at + 1);
            }
        }

        return (lines.Length - 1, lines[^1].Length);
    }

    /// <summary>
    /// The line a block belongs to: the brace's own line when code precedes it, else (Allman style) the previous
    /// non-blank line.
    /// </summary>
    private static int HeaderLine(string[] lines, int index, int column)
    {
        if (!string.IsNullOrWhiteSpace(lines[index][..column]))
        {
            return ParameterListStart(lines, index, column) + 1;
        }

        for (int i = index - 1; i >= 0; i--)
        {
            string text = lines[i].Trim();
            if (text.Length == 0)
            {
                continue;
            }

            // An attribute line or a line that already closed itself isn't a header.
            return text.EndsWith(';') || text.EndsWith('}') || text.EndsWith('{') ? index + 1 : ParameterListStart(lines, i, lines[i].Length) + 1;
        }

        return index + 1;
    }

    /// <summary>
    /// A parameter list over several lines ("Foo(" … "int b)") starts on the line holding its "(": that line names the
    /// member. Returns the index of the line where the parentheses before <paramref name="column"/> balance.
    /// </summary>
    private static int ParameterListStart(string[] lines, int index, int column)
    {
        int depth = 0;
        for (int i = index; i >= 0 && i > index - 30; i--)
        {
            string text = i == index ? lines[i][..Math.Min(column, lines[i].Length)] : lines[i];
            depth += text.Count(c => c == ')') - text.Count(c => c == '(');
            if (depth <= 0)
            {
                return i;
            }
        }

        return index;
    }

    private static (StructureKind Kind, string Name) Classify(string[] lines, int headerIndex, int braceIndex, Language language)
    {
        string header = lines[headerIndex].Trim();
        int brace = header.IndexOf('{', StringComparison.Ordinal);
        string head = (brace >= 0 ? header[..brace] : header).Trim();

        if (language == Language.Style)
        {
            return head.StartsWith('@')
                ? (StructureKind.Block, Shorten(head))
                : (StructureKind.Type, Shorten(head.Length == 0 ? "{ }" : head));
        }

        if (language == Language.Razor && RazorBlock().Match(head) is { Success: true } razor)
        {
            return (StructureKind.Type, "@" + razor.Groups[1].Value);
        }

        if (NamespaceDeclaration().Match(head) is { Success: true } ns)
        {
            return (StructureKind.Namespace, "namespace " + ns.Groups[1].Value);
        }

        if (TypeDeclaration().Match(head) is { Success: true } type)
        {
            return (StructureKind.Type, type.Groups[1].Value + " " + type.Groups[2].Value);
        }

        if (FunctionDeclaration().Match(head) is { Success: true } function)
        {
            return (StructureKind.Member, function.Groups[1].Value + "()");
        }

        if (ArrowFunction().Match(head) is { Success: true } arrow)
        {
            return (StructureKind.Member, arrow.Groups[1].Value + "()");
        }

        string firstWord = LeadingWord().Match(head) is { Success: true } w ? w.Groups[1].Value : "";

        // C# accessors (get, set, add, remove) are blocks; in a script "add(item) {" is a method.
        bool isControl = ControlWords.Contains(firstWord) && !(language == Language.Script && firstWord is "get" or "set" or "add" or "remove" or "init");
        if (isControl || head.StartsWith('}'))
        {
            return (StructureKind.Block, Shorten(head.Length == 0 ? "{ }" : head));
        }

        // A method or constructor: a name directly before the parameter list.
        // A lambda passed to a call ("services.Configure(o =>") or a member call ("x.Run(") is a block, not a member.
        bool isLambdaOrCall = head.Contains("=>", StringComparison.Ordinal);
        if (!isLambdaOrCall && MethodDeclaration().Match(head) is { Success: true } method && (!ControlWords.Contains(method.Groups[1].Value) || language == Language.Script)
            && (method.Index == 0 || head[method.Index - 1] != '.'))
        {
            return (StructureKind.Member, method.Groups[1].Value + "()");
        }

        // A property: "public int Count" followed by "{ get; … }" (on the same line or the next).
        string after = brace >= 0 ? header[(brace + 1)..] : braceIndex + 1 < lines.Length ? lines[braceIndex + 1] : "";
        if (language == Language.CSharp || language == Language.Razor)
        {
            if (PropertyDeclaration().Match(head) is { Success: true } property
                && (Accessor().IsMatch(after) || (braceIndex != headerIndex && Accessor().IsMatch(lines[braceIndex][(lines[braceIndex].IndexOf('{', StringComparison.Ordinal) + 1)..]))
                    || (braceIndex + 1 < lines.Length && Accessor().IsMatch(lines[braceIndex + 1]))))
            {
                return (StructureKind.Member, property.Groups[1].Value);
            }
        }

        return (StructureKind.Block, Shorten(head.Length == 0 ? "{ }" : head));
    }

    private static string Shorten(string text) => text.Length <= 60 ? text : text[..57] + "…";

    /// <summary><c>#region Name</c> … <c>#endregion</c>, also as <c>// #region</c> and <c>/* #region */</c>.</summary>
    private static void Regions(string[] lines, List<StructureRange> ranges)
    {
        Stack<(int Line, string Name)> open = new Stack<(int Line, string Name)>();
        for (int i = 0; i < lines.Length; i++)
        {
            string text = lines[i].Trim();
            if (RegionStart().Match(text) is { Success: true } start)
            {
                string name = start.Groups[1].Value.Trim().TrimEnd('*', '/').Trim();
                open.Push((i + 1, name.Length == 0 ? "#region" : name));
            }
            else if (RegionEnd().IsMatch(text) && open.Count > 0)
            {
                (int line, string name) = open.Pop();
                ranges.Add(new StructureRange(line, i + 1, StructureKind.Region, name));
            }
        }
    }

    /// <summary>Three or more consecutive <c>using</c> / <c>import</c> / <c>@using</c> lines.</summary>
    private static void Imports(string[] lines, Language language, List<StructureRange> ranges)
    {
        int start = 0;
        int end = 0;
        for (int i = 0; i <= lines.Length; i++)
        {
            string text = i < lines.Length ? lines[i].TrimStart() : "";
            bool isImport = text.Length > 0 && language switch
            {
                Language.CSharp => text.StartsWith("using ", StringComparison.Ordinal) && text.EndsWith(';') && !text.Contains('(', StringComparison.Ordinal),
                Language.Razor => text.StartsWith("@using ", StringComparison.Ordinal),
                Language.Script => text.StartsWith("import ", StringComparison.Ordinal),
                Language.Style => text.StartsWith("@import ", StringComparison.Ordinal) || text.StartsWith("@use ", StringComparison.Ordinal),
                _ => false,
            };
            if (isImport)
            {
                start = start == 0 ? i + 1 : start;
                end = i + 1;
            }
            else if (i < lines.Length && text.Length == 0 && start > 0)
            {
                // Blank lines inside a run don't end it.
            }
            else
            {
                if (start > 0 && end - start >= 2)
                {
                    ranges.Add(new StructureRange(start, end, StructureKind.Imports, language == Language.Script ? "import …" : "using …"));
                }

                start = end = 0;
            }
        }
    }

    /// <summary>Razor markup: an element opened at the start of a line and closed, at the same indent, lines later.</summary>
    private static void Markup(string[] lines, List<StructureRange> ranges)
    {
        for (int i = 0; i < lines.Length; i++)
        {
            if (OpeningTag().Match(lines[i]) is not { Success: true } tag)
            {
                continue;
            }

            string indent = tag.Groups[1].Value;
            string name = tag.Groups[2].Value;
            if (lines[i].Contains("</" + name, StringComparison.OrdinalIgnoreCase) || lines[i].TrimEnd().EndsWith("/>", StringComparison.Ordinal))
            {
                continue;
            }

            string close = "</" + name;
            for (int j = i + 1; j < lines.Length; j++)
            {
                string line = lines[j];
                if (line.Length > 0 && !string.IsNullOrWhiteSpace(line) && (line.Length - line.TrimStart().Length) < indent.Length)
                {
                    break;
                }

                if (line.StartsWith(indent + close, StringComparison.OrdinalIgnoreCase))
                {
                    if (j > i + 1)
                    {
                        ranges.Add(new StructureRange(i + 1, j + 1, StructureKind.Markup, "<" + name + ">"));
                    }

                    break;
                }
            }
        }
    }

    [GeneratedRegex(@"^(?:#|//\s*#|/\*\s*#)region\b(.*)$")]
    private static partial Regex RegionStart();

    [GeneratedRegex(@"^(?:#|//\s*#|/\*\s*#)endregion\b")]
    private static partial Regex RegionEnd();

    [GeneratedRegex(@"^@(code|functions)\b")]
    private static partial Regex RazorBlock();

    [GeneratedRegex(@"\bnamespace\s+([\w.]+)")]
    private static partial Regex NamespaceDeclaration();

    [GeneratedRegex(@"\b(class|struct|interface|record|enum)\s+(?:class\s+|struct\s+)?([A-Za-z_]\w*)")]
    private static partial Regex TypeDeclaration();

    [GeneratedRegex(@"\bfunction\s*\*?\s*([A-Za-z_$][\w$]*)\s*\(")]
    private static partial Regex FunctionDeclaration();

    [GeneratedRegex(@"\b([A-Za-z_$][\w$]*)\s*[=:]\s*(?:async\s+)?(?:\([^)]*\)|[A-Za-z_$][\w$]*)\s*(?::\s*[^=]+)?=>")]
    private static partial Regex ArrowFunction();

    [GeneratedRegex(@"^([A-Za-z_]\w*)")]
    private static partial Regex LeadingWord();

    [GeneratedRegex(@"([A-Za-z_]\w*)\s*(?:<[^()]*>)?\s*\([^;]*\)?\s*(?::\s*[^{]*)?(?:=>.*)?$")]
    private static partial Regex MethodDeclaration();

    [GeneratedRegex(@"([A-Za-z_]\w*)\s*$")]
    private static partial Regex PropertyDeclaration();

    [GeneratedRegex(@"^\s*(?:(?:public|private|protected|internal|readonly)\s+)*(?:get|set|init)\b")]
    private static partial Regex Accessor();

    [GeneratedRegex(@"^(\s*)<([A-Za-z][\w.-]*)(?=[\s>])")]
    private static partial Regex OpeningTag();
}
