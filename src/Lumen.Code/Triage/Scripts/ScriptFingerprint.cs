using System.Text.RegularExpressions;
using Lumen.Code.TypeScript;

namespace Lumen.Code.Triage.Scripts;

/// <summary>
/// A TypeScript or JSX file as its tree (<see cref="Tokens"/>) and its comments. Left out is what can't change the
/// program: spaces, quotes around a plain text, semicolons and commas that only end something, and the line breaks JSX
/// drops. The tree shows where a line break or a missing semicolon does change it.
/// </summary>
internal sealed partial class ScriptFingerprint
{
    private readonly List<ScriptToken> _tokens = [];
    private readonly List<string> _comments = [];
    private int _end;

    /// <summary>The word before, which at the top of the file might as well be a semicolon.</summary>
    private string _last = ";";

    private ScriptFingerprint(TypeScriptTree tree)
    {
        Tree = tree;
        foreach (int statement in tree.Children(0))
        {
            Statements.Add((statement, _tokens.Count));
            Read(statement);
        }
    }

    public TypeScriptTree Tree { get; }

    public IReadOnlyList<ScriptToken> Tokens => _tokens;

    /// <summary>What is at the top of the file, and its first token.</summary>
    public List<(int Node, int From)> Statements { get; } = [];

    /// <summary>With their spaces collapsed, so moving a comment in is no change to it.</summary>
    public IReadOnlyList<string> Comments => _comments;

    /// <summary>Null when the file isn't TypeScript or JSX, can't be read, or has errors: then it proves nothing.</summary>
    public static ScriptFingerprint? Of(string path, string text) =>
        TypeScriptSource.Parse(path, text) is { HasErrors: false, Nodes.Count: > 0 } tree ? new ScriptFingerprint(tree) : null;

    /// <summary>A comment that tells a tool something: the type checker, a linter, a bundler. To change or move one is to change what it does.</summary>
    [GeneratedRegex(@"@ts-|@jsx|@internal|@jest|@vitest|@vite|[@#]__|@flow|@license|@preserve|eslint|tslint|jshint|jslint|oxlint|biome|prettier|istanbul|\bc8\b|\bv8\b|webpack|turbopack|sourceMappingURL|<\s*(reference|amd)|\bglobals?\s|@(swc|babel|esbuild|rollup|parcel)", RegexOptions.IgnoreCase)]
    public static partial Regex ToolComment();

    /// <summary>As <see cref="ToolComment"/>; in JavaScript the type checker also reads its types from comments.</summary>
    public static bool IsForATool(string path, string comment) =>
        ToolComment().IsMatch(comment) || (path.EndsWith(".jsx", StringComparison.OrdinalIgnoreCase) && TypeComment().IsMatch(comment));

    [GeneratedRegex(@"@(type|typedef|param|arg|argument|returns?|template|satisfies|callback|prop|property|extends|augments|implements|enum|this|overload|import|class|constructor|readonly|private|protected|public|override)\b")]
    private static partial Regex TypeComment();

    /// <summary>The tokens of one node.</summary>
    public IEnumerable<ScriptToken> TokensOf(int node)
    {
        // A node's first token is its own, and first tokens come in the order of their nodes.
        if (_first is null)
        {
            _first = [];
            for (int i = 0; i < _tokens.Count; i++)
            {
                _first.TryAdd(_tokens[i].Node, i);
            }
        }

        return _first.TryGetValue(node, out int from) ? _tokens.Skip(from).TakeWhile(t => t.Node >= node && t.Node < Tree.Nodes[node].After) : [];
    }

    private Dictionary<int, int>? _first;

    // As deep as a tree may nest, which is bounded.
    private void Read(int i)
    {
        TypeScriptNode node = Tree.Nodes[i];
        switch (node.Kind)
        {
            case "comment" or "html_comment":
                _comments.Add(Spaces().Replace(Tree.TextOf(i).ToString(), " ").Trim());
                return;
            case "string":
                Word(i, "string", Quoted(Tree.TextOf(i)));
                return;
        }

        if (node.After == i + 1)
        {
            if (node.End > node.Start)
            {
                Word(i, node.Kind, Tree.TextOf(i).ToString());
            }

            return;
        }

        _tokens.Add(new ScriptToken(node.Kind + ":" + node.Field, "", i, false, true));
        if (node.Kind is "jsx_element" or "jsx_fragment")
        {
            Element(i);
        }
        else
        {
            Parts(i, node);
        }

        _tokens.Add(new ScriptToken("end", "", i, false, true));
    }

    private void Parts(int i, TypeScriptNode node)
    {
        // Everything in these is the value, spaces too.
        bool isText = node.Kind is "template_string" or "template_literal_type" or "regex";
        int at = node.Start;
        foreach (int child in Tree.Children(i))
        {
            Between(child, at, Tree.Nodes[child].Start);
            at = Tree.Nodes[child].End;
            if (IsOnlyAnEnd(i, node, child))
            {
                _last = Tree.Nodes[child].Kind;
            }
            else
            {
                Read(child);
            }
        }

        Between(i, at, node.End);

        // What no node covers is still in the file.
        void Between(int near, int from, int to)
        {
            if (to > from && (isText || !Tree.Text.AsSpan(from, to - from).IsWhiteSpace()))
            {
                Word(near, "other", Tree.Text[from..to]);
            }
        }
    }

    /// <summary>An element's children. Its text is what JSX makes of it, and <c>{/* a comment */}</c> is no child.</summary>
    private void Element(int element)
    {
        int text = -1;
        foreach (int child in Tree.Children(element))
        {
            TypeScriptNode node = Tree.Nodes[child];
            if (node.Kind is "jsx_text" or "html_character_reference")
            {
                continue;
            }

            if (text >= 0)
            {
                Text(child, Tree.Text[text..node.Start]);
            }

            text = node.End;
            int[] inside = node.Kind == "jsx_expression" ? [.. Tree.Children(child).Where(c => Tree.Nodes[c].IsNamed)] : [];
            if (inside.Length > 0 && inside.All(c => Tree.Nodes[c].Kind == "comment"))
            {
                foreach (int comment in inside)
                {
                    Read(comment);
                }
            }
            else
            {
                Read(child);
            }
        }

        void Text(int before, string raw)
        {
            string shown = Shown(raw);
            if (shown.Length > 0)
            {
                _tokens.Add(new ScriptToken("text", shown, before, false, true));
            }

            _last = "{";
            _end = Tree.Nodes[before].Start;
        }
    }

    /// <summary>JSX trims the lines of a text and joins them with a space; one without line breaks stays as it is.</summary>
    private static string Shown(string raw)
    {
        // Compilers don't agree on whether other spaces, such as a no-break space, are trimmed.
        if (!raw.Contains('\n', StringComparison.Ordinal) || raw.Any(c => char.IsWhiteSpace(c) && c is not (' ' or '\t' or '\r' or '\n')))
        {
            return raw;
        }

        string[] lines = raw.ReplaceLineEndings("\n").Split('\n');
        for (int i = 0; i < lines.Length; i++)
        {
            lines[i] = i == 0 ? lines[i].TrimEnd(' ', '\t') : i == lines.Length - 1 ? lines[i].TrimStart(' ', '\t') : lines[i].Trim(' ', '\t');
        }

        return string.Join(' ', lines.Where(l => l.Length > 0));
    }

    private void Word(int node, string kind, string text)
    {
        int start = Tree.Nodes[node].Start;
        string parent = Tree.Nodes[node].Parent < 0 ? "" : Tree.Nodes[Tree.Nodes[node].Parent].Kind;
        bool hasLine = start > _end && Tree.Text.AsSpan(_end, start - _end).IndexOfAny("\r\n\u2028\u2029") >= 0;
        _tokens.Add(new ScriptToken(kind, text, node, hasLine, IsLineFree(_last, text, parent)));
        _last = text;
        _end = Tree.Nodes[node].End;
    }

    /// <summary>
    /// Whether a line break between two words means nothing, whatever they are part of. The language ends a statement at
    /// some, and the parser is not as strict as the language about others (<c>async</c>, <c>as</c>, <c>x ++</c>), so only
    /// places that are known to be safe count.
    /// </summary>
    private static bool IsLineFree(string before, string after, string parent) =>
        parent is "jsx_opening_element" or "jsx_self_closing_element" or "jsx_closing_element" or "jsx_attribute"
        || (before is not ("yield" or "async" or "return" or "throw" or "break" or "continue") && (before is "{" or "(" or "[" or "," or ";" or ":" or "=" or "?" or "." or "?." or "=>" or "&&" or "||" or "??" or "|" or "&" or "+" or "*" or "%" or "..." or "===" or "!==" or "==" or "!="
        || after is ")" or "]" or "}" or "," or ";" or ":" or "=" or "?" or "." or "?." or "&&" or "||" or "??" or "|" or "&" or "*" or "%" or "===" or "!==" or "==" or "!="
        || (before is ")" or "}" or "]" && after is not ("++" or "--" or "!" or "=>" or "as" or "satisfies" or "is" or "(" or "[" or "<" or "{" or "`"))));

    /// <summary>A semicolon or a comma that only ends something, so is as good as not there. Where it isn't, the tree differs too.</summary>
    private bool IsOnlyAnEnd(int i, TypeScriptNode node, int child)
    {
        string kind = Tree.Nodes[child].Kind;
        if (kind is not (";" or ","))
        {
            return false;
        }

        if (node.Kind is "object_type" or "interface_body")
        {
            return true;
        }

        int next = Tree.Nodes[child].After;
        while (next < node.After && Tree.Nodes[next].Kind == "comment")
        {
            next = Tree.Nodes[next].After;
        }

        bool isLast = next >= node.After;
        if (kind == ";")
        {
            return node.Kind == "class_body" || (isLast && node.Kind is "expression_statement" or "lexical_declaration" or "variable_declaration" or "return_statement" or "throw_statement"
                or "break_statement" or "continue_statement" or "import_statement" or "export_statement" or "type_alias_declaration" or "do_statement" or "debugger_statement");
        }

        // [a,,] has a hole, and nothing may follow ...rest.
        if (isLast || Tree.Nodes[next].Kind is not (")" or "]" or "}" or ">"))
        {
            return false;
        }

        // (...rest: T[]) has its dots inside the parameter.
        if (node.Kind == "formal_parameters" && Tree.Children(i).Any(c => Tree.Child(c, "pattern") is { } pattern && Tree.Nodes[pattern].Kind == "rest_pattern"))
        {
            return false;
        }

        string? before = Tree.Children(i).TakeWhile(c => c < child).Where(c => Tree.Nodes[c].Kind != "comment").Select(c => Tree.Nodes[c].Kind).LastOrDefault();
        return before is not (null or "," or "(" or "[" or "{" or "<" or "rest_pattern")
            && !(node.Kind == "arguments" && Tree.Nodes[node.Parent + 1].Kind == "import") && node.Kind is "arguments" or "formal_parameters" or "object" or "array" or "named_imports" or "export_clause" or "object_pattern" or "array_pattern" or "enum_body" or "type_arguments" or "tuple_type";
    }

    /// <summary>A text in either quotes is the same text, unless something in it is escaped or is a quote.</summary>
    private static string Quoted(ReadOnlySpan<char> raw) => raw.Length >= 2 && raw[1..^1].IndexOfAny("\\'\"\n") < 0 ? $"\"{raw[1..^1]}\"" : raw.ToString();

    [GeneratedRegex(@"\s+")]
    private static partial Regex Spaces();
}
