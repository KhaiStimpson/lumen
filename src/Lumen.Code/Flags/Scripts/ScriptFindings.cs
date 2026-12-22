using System.Security.Cryptography;
using System.Text.RegularExpressions;
using Lumen.Code.TypeScript;
using Lumen.Domain;
using static Lumen.Code.Flags.RedFlags;

namespace Lumen.Code.Flags.Scripts;

/// <summary>
/// Reads one side of a TypeScript or JSX file for what a reviewer should see: markup written as it is, type checking or
/// lint rules turned off, errors dropped, tests skipped or singled out, and secrets in <c>VITE_</c> variables.
/// </summary>
internal sealed partial class ScriptFindings
{
    /// <summary>Long enough for any real name; a file can nest functions hundreds deep.</summary>
    private const int MaxMemberChars = 200;
    private const int MaxShownChars = 120;

    private readonly TypeScriptTree _tree;
    private readonly bool _isTest;
    private readonly List<ScriptFinding> _found = [];
    private readonly List<int> _lineStarts = [0];
    private readonly List<int> _comments;
    private readonly Stack<(int After, string Name)> _members = new();

    /// <summary>How many <c>any</c>s a line has for each name they are the type of.</summary>
    private readonly Dictionary<(int Line, string Member, string Name), int> _anys = [];

    private ScriptFindings(TypeScriptTree tree, string path)
    {
        _tree = tree;
        _isTest = IsTestFile(path);
        _comments = [.. Enumerable.Range(0, tree.Nodes.Count).Where(i => tree.Nodes[i].Kind == "comment")];
        for (int i = tree.Text.IndexOf('\n', StringComparison.Ordinal); i >= 0; i = tree.Text.IndexOf('\n', i + 1))
        {
            _lineStarts.Add(i + 1);
        }
    }

    private string Member => _members.TryPeek(out (int After, string Name) member) ? member.Name : "";

    public static List<ScriptFinding> In(TypeScriptTree tree, string path)
    {
        ScriptFindings findings = new(tree, path);
        findings.Read();
        return findings._found;
    }

    /// <summary>Cypress has a name of its own for them.</summary>
    public static bool IsTestFile(string path) =>
        TestPaths.IsTest(path) || Path.GetFileNameWithoutExtension(path).EndsWith(".cy", StringComparison.OrdinalIgnoreCase);

    private void Read()
    {
        for (int i = 0; i < _tree.Nodes.Count; i++)
        {
            while (_members.TryPeek(out (int After, string Name) member) && member.After <= i)
            {
                _members.Pop();
            }

            TypeScriptNode node = _tree.Nodes[i];
            if (MemberName(i, node) is { } name)
            {
                string full = Member.Length == 0 ? name : Member.Length > MaxMemberChars ? Member : $"{Member}.{name}";
                _members.Push((node.After, full));
            }

            switch (node.Kind)
            {
                case "comment":
                    ReadComment(node);
                    break;
                // The word is a type here; a variable of that name is an identifier. Tests hand in stand-ins with it.
                case "predefined_type" when !_isTest && _tree.TextOf(i) is "any":
                    (int, string, string) any = (LineOf(node.Start), Member, TypedName(node.Parent));
                    _anys[any] = _anys.GetValueOrDefault(any) + 1;
                    break;
                case "catch_clause":
                    ReadCatch(i, node);
                    break;
                case "call_expression":
                    ReadCall(i, node);
                    break;
                case "property_identifier" or "shorthand_property_identifier" or "string" when IsRawMarkup(i, node):
                    ReadRawMarkup(i, node);
                    break;
                case "property_identifier" or "shorthand_property_identifier_pattern" or "string_fragment" when _tree.TextOf(i).StartsWith("VITE_", StringComparison.Ordinal) && (node.Kind != "string_fragment" || IsIndex(node.Parent)):
                    ReadVariable(_tree.TextOf(i).ToString(), node);
                    break;
            }
        }

        foreach (((int line, string member, string name), int count) in _anys)
        {
            string text = LineText(line);
            _found.Add(new ScriptFinding(FlagKind.WarningsSilenced, member, $"any:{count}:{name}:{text}", "any:" + name, line, line, $"`any` turns type checking off: {Shown(text)}.", count));
        }
    }

    /// <summary>What a function, method or class is called, also when it is a variable's value.</summary>
    private string? MemberName(int i, TypeScriptNode node)
    {
        bool isMember = node.Kind switch
        {
            "function_declaration" or "generator_function_declaration" or "method_definition" or "class_declaration" or "abstract_class_declaration" => true,
            "variable_declarator" or "public_field_definition" or "field_definition" or "pair" =>
                _tree.Child(i, "value") is { } value && _tree.Nodes[value].Kind is "arrow_function" or "function_expression" or "generator_function" or "class" or "call_expression",
            _ => false,
        };
        // A computed name is code, with whatever values it has.
        return isMember && (_tree.Child(i, "name") ?? _tree.Child(i, "key") ?? _tree.Child(i, "property")) is { } name
            && _tree.Nodes[name].Kind is "identifier" or "type_identifier" or "property_identifier" or "private_property_identifier"
            && _tree.Nodes[name].End - _tree.Nodes[name].Start <= MaxMemberChars
            ? _tree.TextOf(name).ToString()
            : null;
    }

    /// <summary>What a type is given to: a parameter, variable, property, function or type. Empty for a cast in a statement.</summary>
    private string TypedName(int node)
    {
        for (int at = node; at > 0; at = _tree.Nodes[at].Parent)
        {
            switch (_tree.Nodes[at].Kind)
            {
                case "required_parameter" or "optional_parameter" or "variable_declarator" or "property_signature" or "public_field_definition" or "type_alias_declaration"
                    or "function_declaration" or "method_definition" or "method_signature" or "pair":
                    return (_tree.Child(at, "name") ?? _tree.Child(at, "pattern") ?? _tree.Child(at, "key")) is { } name ? Short(_tree.TextOf(name)) : "";
                case "statement_block" or "arguments" or "expression_statement" or "return_statement":
                    return "";
            }
        }

        return "";
    }

    private void ReadComment(TypeScriptNode node)
    {
        int first = LineOf(node.Start);
        string[] lines = _tree.Text[node.Start..node.End].Split('\n');
        for (int n = 0; n < lines.Length; n++)
        {
            string line = Short(lines[n]);
            Match typeCheck = TypeCheckOff().Match(line);
            if (typeCheck.Success || LintOff().IsMatch(line))
            {
                string message = typeCheck.Success ? "Type checking turned off" : "Lint rule turned off";
                // With the line it is for: the same words above another line silence something else.
                string text = RedFlag.Normalise(line);
                Add(FlagKind.WarningsSilenced, text + "|" + LineText(first + lines.Length), typeCheck.Success ? typeCheck.Groups[1].Value : text, first + n, first + n, $"{message}: {Shown(text)}.");
            }
        }
    }

    private void ReadCatch(int i, TypeScriptNode node)
    {
        if (_tree.Child(i, "body") is { } body && DropsAll(body))
        {
            int? tried = _tree.Child(node.Parent, "body");
            Add(FlagKind.SwallowedErrors, "catch:" + (tried is { } hashed ? Hash(hashed) : ""), "catch:" + (tried is { } block ? FirstWords(Parts(block).FirstOrDefault(block)) : ""), LineOf(node.Start), LineOf(node.End), "`catch` drops the error: nothing reports it, throws it or acts on it.");
        }
    }

    private void ReadCall(int i, TypeScriptNode node)
    {
        if (_tree.Child(i, "function") is not { } function || _tree.Child(i, "arguments") is not { } arguments)
        {
            return;
        }

        int[] given = [.. Parts(arguments)];
        if (_tree.Nodes[function].Kind == "member_expression" && _tree.Child(function, "property") is { } property && _tree.Child(function, "object") is { } on)
        {
            int? handler = _tree.TextOf(property) switch
            {
                "catch" or "fail" when given.Length > 0 => given[0],
                "then" when given.Length > 1 => given[1],
                _ => null,
            };
            if (handler is { } drops && DropsError(drops))
            {
                Add(FlagKind.SwallowedErrors, "handler:" + Hash(on), "handler:" + FirstWords(on), LineOf(_tree.Nodes[property].Start), LineOf(node.End),
                    $"The error handler does nothing: {Shown("." + _tree.Text[_tree.Nodes[property].Start..node.End])}.");
            }
        }

        if (_isTest && Marked(function, given) is { } marked)
        {
            string title = given.Length > 0 && _tree.Nodes[given[0]].Kind is "string" or "template_string" ? _tree.TextOf(given[0]).ToString() : "";
            Add(FlagKind.WeakenedTests, $"{marked.Text}:{marked.Condition}:{title}", $"{marked.Text}:{marked.Condition}", LineOf(marked.Start), LineOf(marked.End), $"{(marked.IsOnly ? "Only this runs" : "Test skipped")}: {Shown(marked.Text)}.");
        }
    }

    /// <summary>
    /// <c>it.only(…)</c>, <c>test.describe.skip(…)</c>, <c>it.skip.each([…])(…)</c>, <c>xit(…)</c> or
    /// <c>it('…', { skip: true }, …)</c>.
    /// </summary>
    private (bool IsOnly, string Text, string Condition, int Start, int End)? Marked(int function, int[] given)
    {
        int at = function;
        int? mark = null;
        int? named = null;
        while (_tree.Nodes[at].Kind is "member_expression" or "call_expression")
        {
            if (_tree.Nodes[at].Kind == "member_expression" && _tree.Child(at, "property") is { } property)
            {
                if (_tree.TextOf(property) is "only" or "skip" or "skipIf" or "runIf" or "fixme")
                {
                    mark = property;
                }
                else if (named is null && _tree.TextOf(property) is "it" or "test" or "describe" or "xit" or "xtest" or "xdescribe")
                {
                    named = property;
                }
            }

            if ((_tree.Child(at, "object") ?? _tree.Child(at, "function")) is not { } inner)
            {
                return null;
            }

            at = inner;
        }

        // "runner.it.only" and "test.describe.only" are named after the part that says what runs.
        at = named ?? at;
        if (_tree.Nodes[at].Kind is not ("identifier" or "property_identifier"))
        {
            return null;
        }

        ReadOnlySpan<char> name = _tree.TextOf(at);
        if (name is "xit" or "xdescribe" or "xtest" or "xcontext" or "xspecify" or "fit" or "fdescribe")
        {
            return at == function || _tree.Child(function, "property") == at || _tree.Nodes[function].Kind == "call_expression"
                ? (name[0] == 'f', name.ToString(), "", _tree.Nodes[at].Start, _tree.Nodes[at].End)
                : null;
        }

        if (name is not ("it" or "test" or "describe" or "suite" or "context" or "specify"))
        {
            return null;
        }

        if (mark is { } marked)
        {
            // it.only.each([…]) is what makes the function that it.only.each([…])('…', …) calls: one test, one finding.
            bool isMaker = _tree.Nodes[_tree.Nodes[function].Parent].Field == "function";
            bool isNever = given.Length > 0 && _tree.Nodes[given[0]].Kind == "false";
            if (isMaker || isNever)
            {
                return null;
            }

            bool hasCondition = _tree.TextOf(marked) is "skipIf" or "runIf";
            return (_tree.TextOf(marked) is "only", name.ToString() + "." + _tree.TextOf(marked).ToString(), hasCondition ? Hash(function) : "", _tree.Nodes[marked].Start,
                hasCondition ? _tree.Nodes[function].End : _tree.Nodes[marked].End);
        }

        foreach (int pair in given.Skip(1).Where(a => _tree.Nodes[a].Kind == "object").SelectMany(Parts).Where(p => _tree.Nodes[p].Kind == "pair"))
        {
            if (_tree.Child(pair, "key") is { } key && _tree.Child(pair, "value") is { } value && _tree.TextOf(key).Trim("'\"") is "only" or "skip" && _tree.Nodes[value].Kind != "false")
            {
                return (_tree.TextOf(key).Trim("'\"") is "only", $"{name} {{ {_tree.TextOf(key)}: {Short(_tree.TextOf(value))} }}", "", _tree.Nodes[pair].Start, _tree.Nodes[pair].End);
            }
        }

        return null;
    }

    private bool IsRawMarkup(int i, TypeScriptNode node) =>
        node.Parent >= 0 && _tree.TextOf(i).Trim("'\"") is "dangerouslySetInnerHTML"
        && (node.Kind == "shorthand_property_identifier" || _tree.Nodes[node.Parent].Kind == "jsx_attribute" || (_tree.Nodes[node.Parent].Kind == "pair" && node.Field == "key"))
        && !IsFixedMarkup(node.Parent);

    /// <summary>A text in the code itself: nothing from outside can be in it.</summary>
    private bool IsFixedMarkup(int attribute)
    {
        int value = Parts(attribute).LastOrDefault(-1);
        if (value >= 0 && _tree.Nodes[value].Kind == "jsx_expression")
        {
            value = Parts(value).LastOrDefault(-1);
        }

        return value >= 0 && _tree.Nodes[value].Kind == "object" && Parts(value).All(p =>
            _tree.Nodes[p].Kind == "pair" && _tree.Child(p, "value") is { } html
            && (_tree.Nodes[html].Kind == "string" || (_tree.Nodes[html].Kind == "template_string" && _tree.Children(html).All(c => _tree.Nodes[c].Kind != "template_substitution"))));
    }

    private void ReadRawMarkup(int i, TypeScriptNode node)
    {
        int at = node.Kind == "shorthand_property_identifier" ? i : node.Parent;
        TypeScriptNode whole = _tree.Nodes[at];
        Add(FlagKind.RawOutput, "html:" + Hash(at), null, LineOf(whole.Start), LineOf(whole.End), $"React writes this to the page without encoding: {Shown(_tree.Text[whole.Start..whole.End])}.");
    }

    /// <summary><c>env['VITE_…']</c>: elsewhere the name is only a text.</summary>
    private bool IsIndex(int text) => _tree.Nodes[text].Parent is >= 0 and int parent && _tree.Nodes[parent].Kind == "subscript_expression";

    private void ReadVariable(string name, TypeScriptNode node)
    {
        if (SecretNames.IsExposed(name))
        {
            // The rest of the line may hold the value to use without one.
            _found.Add(new ScriptFinding(FlagKind.SecretExposed, Member, name, null, LineOf(node.Start), LineOf(node.Start), SecretNames.Message(name)) { Identity = name });
        }
    }

    /// <summary><c>() =&gt; {}</c>, <c>() =&gt; null</c>, <c>function () {}</c> or a <c>noop</c>.</summary>
    private bool DropsError(int handler) => _tree.Nodes[handler].Kind switch
    {
        "parenthesized_expression" => Parts(handler).All(DropsError),
        "arrow_function" or "function_expression" => _tree.Child(handler, "body") is { } body && (_tree.Nodes[body].Kind == "statement_block" ? DropsAll(body) : IsBlank(body)),
        "identifier" => _tree.TextOf(handler) is "noop",
        "member_expression" => _tree.Child(handler, "property") is { } property && _tree.TextOf(property) is "noop",
        _ => false,
    };

    /// <summary>
    /// The block does nothing, or only leaves with a value that says nothing. Setting a state, calling something or
    /// returning a message is doing something with the error.
    /// </summary>
    private bool DropsAll(int block) => Parts(block).All(s => _tree.Nodes[s].Kind switch
    {
        "empty_statement" or "continue_statement" or "break_statement" => true,
        "statement_block" => DropsAll(s),
        "return_statement" => Parts(s).All(IsBlank),
        _ => false,
    });

    private bool IsBlank(int value) => _tree.Nodes[value].Kind switch
    {
        "undefined" or "null" or "true" or "false" => true,
        // Any other number may well be an error's code.
        "number" => _tree.TextOf(value) is "0" or "1",
        "object" or "array" => !Parts(value).Any(),
        "string" or "template_string" => _tree.Nodes[value].End - _tree.Nodes[value].Start <= 2,
        "parenthesized_expression" or "as_expression" or "satisfies_expression" => Parts(value).Take(1).All(IsBlank),
        "unary_expression" => _tree.Child(value, "argument") is { } argument && IsBlank(argument),
        "identifier" => _tree.TextOf(value) is "undefined",
        _ => false,
    };

    /// <summary>A node's named children without the comments.</summary>
    private IEnumerable<int> Parts(int node) => _tree.Children(node).Where(c => _tree.Nodes[c].IsNamed && _tree.Nodes[c].Kind != "comment");

    private void Add(FlagKind kind, string key, string? alike, int from, int to, string message) => _found.Add(new ScriptFinding(kind, Member, key, alike, from, to, message));

    private int LineOf(int offset)
    {
        int at = _lineStarts.BinarySearch(offset);
        return at < 0 ? ~at : at + 1;
    }

    private string LineText(int line)
    {
        if (line > _lineStarts.Count)
        {
            return "";
        }

        int start = _lineStarts[line - 1];
        int end = line < _lineStarts.Count ? _lineStarts[line] : _tree.Text.Length;
        return RedFlag.Normalise(Short(_tree.Text.AsSpan(start, end - start)));
    }

    /// <summary>What code starts with, "api.orders.save" of a call: the same when only what it is given was edited.</summary>
    private string FirstWords(int node) => Words().Match(Short(_tree.TextOf(node))).Value;

    /// <summary>
    /// The code without its spaces and comments, so neither a formatter nor a note changes it. Hashed, because a value can hold values
    /// that hold values.
    /// </summary>
    private string Hash(int at)
    {
        TypeScriptNode node = _tree.Nodes[at];
        ReadOnlySpan<char> text = _tree.Text;
        int next = _comments.BinarySearch(at);
        next = next < 0 ? ~next : next;
        using IncrementalHash hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        Span<byte> bytes = stackalloc byte[1024];
        int used = 0;
        for (int i = node.Start; i < node.End; i++)
        {
            if (next < _comments.Count && i == _tree.Nodes[_comments[next]].Start)
            {
                i = _tree.Nodes[_comments[next++]].End - 1;
                continue;
            }

            char c = text[i];
            if (char.IsWhiteSpace(c))
            {
                continue;
            }

            bytes[used++] = (byte)c;
            bytes[used++] = (byte)(c >> 8);
            if (used == bytes.Length)
            {
                hash.AppendData(bytes);
                used = 0;
            }
        }

        hash.AppendData(bytes[..used]);
        return Convert.ToHexString(hash.GetHashAndReset());
    }

    private static string Shown(string code)
    {
        string text = RedFlag.Normalise(Short(code));
        return InlineCode(text.Length > MaxShownChars ? text[..MaxShownChars] + "…" : text);
    }

    // The start says what it is, and no pattern may be given a line of a whole file's length.
    private static string Short(ReadOnlySpan<char> text) => text.Length > 1000 ? text[..1000].ToString() : text.ToString();

    [GeneratedRegex(@"^(await\s+|return\s+|void\s+)?[\w$.?]*")]
    private static partial Regex Words();

    /// <summary>Only where the compiler looks for them: at the start of a comment's line.</summary>
    [GeneratedRegex(@"^[\s/*]*@ts-(ignore|expect-error|nocheck)\b")]
    private static partial Regex TypeCheckOff();

    [GeneratedRegex(@"^[\s/*]*((eslint|oxlint)-disable|tslint:disable|biome-ignore(-all|-start)?\s+(lint|suppressions)|eslint\s.*:\s*\[?\s*[""']?(off\b|0\b))", RegexOptions.IgnoreCase)]
    private static partial Regex LintOff();
}
