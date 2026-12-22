using Lumen.Code.Symbols.Web;
using Lumen.Code.TypeScript;
using Lumen.Code.TypeScript.Navigation;
using Lumen.Triage;

namespace Lumen.Code.Triage.Scripts;

/// <summary>What of a TypeScript file can move as a whole: declarations at its top, and the members of its classes.</summary>
internal static class ScriptMovables
{
    private const string RunsInPlace = "it runs where it stands, so its place decides what is ready by then";

    /// <summary>Those whose every line is among <paramref name="changedLines"/>.</summary>
    public static IEnumerable<Movable> Wholly(HunkContext context, string path, bool isBase, HashSet<int> changedLines)
    {
        if (ScriptHunkProof.Side(context, path, isBase) is not { } file)
        {
            yield break;
        }

        TypeScriptTree tree = file.Tree;
        TextLines lines = new(tree.Text);
        HashSet<int> textLines = LinesEndingInAText(tree, lines);
        List<Candidate> all = [.. Candidates(tree)];
        Dictionary<(string, string), int> named = all.GroupBy(c => (c.Container, c.Name)).ToDictionary(g => g.Key, g => g.Count());
        int covered = 0;
        foreach (Candidate candidate in all)
        {
            // A class that moved takes its members along.
            if (candidate.Node < covered || LinesOf(tree, lines, textLines, candidate) is not { Count: > 0 } own || !own.All(l => changedLines.Contains(l.Number)))
            {
                continue;
            }

            covered = tree.Nodes[candidate.Node].After;

            // Moving "// @ts-ignore" or "// eslint-disable-next-line" is more than moving code.
            if (own.Any(l => ScriptFingerprint.ToolComment().IsMatch(l.Text)))
            {
                continue;
            }

            yield return new Movable(
                path,
                "script:" + tree.Nodes[candidate.Declaration].Kind,
                candidate.Name,
                "script:" + string.Join('\u0001', file.TokensOf(candidate.Node).Select(t => $"{t.Kind}\u0002{t.Text}\u0002{(t.IsLineFree ? "" : t.HasLineBefore)}")),
                candidate.Container,
                new Lazy<IReadOnlyList<string>>(() => SurroundingsOf(context, path, isBase, file, candidate.Node)),
                named[(candidate.Container, candidate.Name)] > 1 ? "it is declared more than once, and the last one counts" : candidate.RunsInPlace ? RunsInPlace : null,
                own);
        }
    }

    private static IEnumerable<Candidate> Candidates(TypeScriptTree tree)
    {
        List<int> comments = [];
        foreach (int statement in tree.Children(0))
        {
            if (tree.Nodes[statement].Kind == "comment")
            {
                comments.Add(statement);
                continue;
            }

            List<int> above = comments;
            comments = [];
            int declaration = tree.Nodes[statement].Kind == "export_statement" ? tree.Child(statement, "declaration") ?? -1 : statement;
            string kind = declaration < 0 ? "" : tree.Nodes[declaration].Kind;
            int? name = kind is "lexical_declaration" or "variable_declaration" ? tree.Children(declaration).Where(c => tree.Nodes[c].Kind == "variable_declarator").Select(c => tree.Child(c, "name")).FirstOrDefault()
                : kind is "function_declaration" or "generator_function_declaration" or "interface_declaration" or "type_alias_declaration" or "class_declaration" or "abstract_class_declaration" or "enum_declaration" ? tree.Child(declaration, "name")
                : null;
            if (name is not { } named)
            {
                continue;
            }

            // Functions and types are there before anything runs; the rest is made where it is written.
            yield return new Candidate(statement, declaration, tree.TextOf(named).ToString(), "", kind is not ("function_declaration" or "generator_function_declaration" or "interface_declaration" or "type_alias_declaration"), above);
            if (kind is not ("class_declaration" or "abstract_class_declaration") || tree.Child(declaration, "body") is not { } body)
            {
                continue;
            }

            string owner = tree.TextOf(named).ToString();
            int decorator = -1;
            foreach (int member in tree.Children(body))
            {
                if (tree.Nodes[member].Kind == "comment")
                {
                    comments.Add(member);
                    continue;
                }

                above = comments;
                comments = [];
                if (tree.Nodes[member].Kind == "decorator")
                {
                    decorator = member;
                }
                else if (tree.Nodes[member].Kind is "method_definition" or "public_field_definition" or "field_definition" && (tree.Child(member, "name") ?? tree.Child(member, "property")) is { } key)
                {
                    // A decorator and a name in brackets run in order, and so do fields. A decorated member stays as it is.
                    if (decorator < 0)
                    {
                        yield return new Candidate(member, member, tree.TextOf(key).ToString(), owner, tree.Nodes[member].Kind != "method_definition" || tree.Nodes[key].Kind == "computed_property_name"
                            || tree.Children(member).Any(c => tree.Nodes[c].Kind == "decorator"), above);
                    }

                    decorator = -1;
                }
            }

            comments = [];
        }
    }

    /// <summary>Its lines with the comments right above it; null when it shares a line with something else.</summary>
    private static List<MovableLine>? LinesOf(TypeScriptTree tree, TextLines lines, HashSet<int> textLines, Candidate candidate)
    {
        int node = candidate.Node;
        int start = tree.Nodes[node].Start;
        int end = tree.Nodes[node].End;
        int first = lines.Position(start).Line;
        int last = lines.Position(end).Line;

        // A class member's semicolon is not part of it.
        if (!tree.Text.AsSpan(lines.Offset(first, 0), start - lines.Offset(first, 0)).IsWhiteSpace() || lines.LineText(last)[(end - lines.Offset(last, 0))..].Trim() is not ("" or ";"))
        {
            return null;
        }

        for (int i = candidate.Before.Count - 1; i >= 0 && StartOfCommentAbove(candidate.Before[i], first) is { } above; i--)
        {
            first = above;
        }

        List<MovableLine> own = [];
        for (int line = first; line <= last; line++)
        {
            // Inside a text the spaces are part of it.
            string text = lines.LineText(line);
            text = textLines.Contains(line - 1) ? text : text.TrimStart();
            text = textLines.Contains(line) ? text : text.TrimEnd();
            if (text.Length > 0 || textLines.Contains(line - 1))
            {
                own.Add(new MovableLine(line, text));
            }
        }

        return own;

        int? StartOfCommentAbove(int comment, int line)
        {
            (int from, int column) = lines.Position(tree.Nodes[comment].Start);
            return lines.Position(tree.Nodes[comment].End).Line == line - 1 && lines.LineText(from)[..column].AsSpan().IsWhiteSpace() ? from : null;
        }
    }

    private static HashSet<int> LinesEndingInAText(TypeScriptTree tree, TextLines lines)
    {
        HashSet<int> found = [];
        foreach (TypeScriptNode node in tree.Nodes.Where(n => n.Kind is "template_string" or "template_literal_type" or "string"))
        {
            int last = lines.Position(node.End).Line;
            for (int line = lines.Position(node.Start).Line; line < last; line++)
            {
                found.Add(line);
            }
        }

        return found;
    }

    /// <summary>What each name used in a declaration, but not declared there, stands for as seen from its file.</summary>
    private static List<string> SurroundingsOf(HunkContext context, string path, bool isBase, ScriptFingerprint file, int node)
    {
        TypeScriptTree tree = file.Tree;
        TsCodeFile names = context.Workspace.GetOrAdd((isBase ? "script-names:base:" : "script-names:head:") + path, () => TsCodeReader.Read(path, tree));
        (int from, int to) = (tree.Nodes[node].Start, tree.Nodes[node].End);
        SortedSet<string> found = new(StringComparer.Ordinal);
        foreach (TsName name in names.NamesIn(from, to).Where(n => n.Owner is null && n.Module is null))
        {
            string text = tree.Text.Substring(name.Start, name.Length);
            string? meaning = name.Symbol is not { } symbol ? text is "__dirname" or "__filename" or "module" or "exports" ? $"{text} of {path}" : text
                : symbol.Import is { } import ? $"{text} = {import.Name} of {ModuleOf(path, import.Specifier)}"
                : symbol.Places.Exists(p => p.Start >= from && p.Start < to) ? null
                : $"{text} of {path}";
            if (meaning is not null)
            {
                found.Add(meaning);
            }
        }

        foreach ((int start, int length) in names.Specifiers.Where(s => s.Start >= from && s.Start < to))
        {
            found.Add("loads " + ModuleOf(path, tree.Text.Substring(start, length)));
        }

        // 'use client', 'use strict'; and import.meta is the file's own.
        found.UnionWith(tree.Children(0).TakeWhile(s => tree.Nodes[s].Kind is "comment" or "expression_statement").Where(s => tree.Nodes[s].Kind != "comment").Select(s => tree.TextOf(s).Trim(';').Trim("'\"").ToString()).Where(t => t.StartsWith("use ", StringComparison.Ordinal)));
        if (tree.Nodes.Skip(node).Take(tree.Nodes[node].After - node).Any(n => n.Kind == "meta_property"))
        {
            found.Add("import.meta of " + path);
        }

        return [.. found];
    }

    /// <summary>
    /// The module an import names, so that two files' imports can be compared. A package or an alias (<c>@/api</c>) depends
    /// on the project the file is in, which is taken to be what is above its <c>src</c>.
    /// </summary>
    private static string ModuleOf(string path, string specifier)
    {
        if (!specifier.StartsWith('.'))
        {
            int source = ("/" + path).LastIndexOf("/src/", StringComparison.Ordinal);
            return $"{specifier} in {(source < 0 ? Path.GetDirectoryName(path)?.Replace('\\', '/') : path[..source])}";
        }

        List<string> parts = [.. path.Split('/')[..^1]];
        foreach (string part in specifier.Split('/'))
        {
            if (part == ".." && parts.Count > 0 && parts[^1] != "..")
            {
                parts.RemoveAt(parts.Count - 1);
            }
            else if (part is not ("." or ""))
            {
                parts.Add(part);
            }
        }

        return string.Join('/', parts);
    }

    /// <param name="Node">All that moves, with its <c>export</c>.</param>
    /// <param name="Before">The comments between it and what is before it.</param>
    private sealed record Candidate(int Node, int Declaration, string Name, string Container, bool RunsInPlace, IReadOnlyList<int> Before);
}
