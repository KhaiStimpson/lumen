using Lumen.Code.Symbols.Web;
using Lumen.Code.TypeScript;
using Lumen.Triage;

namespace Lumen.Code.Triage.Scripts;

/// <summary>What of a TypeScript file can move as a whole: declarations at its top, and the members of its classes.</summary>
internal static class ScriptMovables
{
    private const string RunsInPlace = "it runs where it stands, so its place decides what is ready by then";

    /// <summary>Not asked for: a move to another file stays open whatever is there.</summary>
    private static readonly Lazy<IReadOnlyList<string>> NoSurroundings = new([]);

    /// <summary>Those whose every line is among <paramref name="changedLines"/>.</summary>
    public static IEnumerable<Movable> Wholly(HunkContext context, string path, bool isBase, HashSet<int> changedLines)
    {
        if (ScriptHunkProof.Side(context, path, isBase) is not { } file)
        {
            yield break;
        }

        // What moves past a 'use strict' that has code above it may make it count, or stop it from counting.
        TypeScriptTree tree = file.Tree;
        if (tree.Children(0).Where(s => tree.Nodes[s].Kind != "comment").SkipWhile(s => IsText(tree, s)).Any(s => IsText(tree, s)))
        {
            yield break;
        }

        TextLines lines = new(tree.Text);
        HashSet<int> textLines = LinesEndingInAText(tree, lines);
        List<Candidate> all = [.. Candidates(tree)];
        Dictionary<(string, string), int> named = Declared(tree).GroupBy(n => n).ToDictionary(g => g.Key, g => g.Count());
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
            if (own.Any(l => ScriptFingerprint.IsForATool(path, l.Text)))
            {
                continue;
            }

            yield return new Movable(
                path,
                "script:" + tree.Nodes[candidate.Declaration].Kind,
                candidate.Name,
                "script:" + string.Join('\u0001', file.TokensOf(candidate.Node).Select(t => $"{t.Kind}\u0002{t.Text}\u0002{(t.IsLineFree ? "" : t.HasLineBefore)}")),
                candidate.Container,
                NoSurroundings,
                named.GetValueOrDefault((candidate.Container, candidate.Name)) > 1 ? "it is declared in more than one place, and their order counts" : candidate.RunsInPlace ? RunsInPlace : null,
                own);
        }
    }

    private static bool IsText(TypeScriptTree tree, int statement) => tree.Nodes[statement].Kind == "expression_statement" && tree.Children(statement).Any(c => tree.Nodes[c].Kind == "string");

    /// <summary>
    /// Every name declared at the top or in a class there, as often as it is: overloads, a namespace that adds to a
    /// function and a getter with its setter don't move by themselves.
    /// </summary>
    private static IEnumerable<(string Container, string Name)> Declared(TypeScriptTree tree)
    {
        foreach (int statement in tree.Children(0))
        {
            int declaration = statement;
            while (tree.Nodes[declaration].Kind is "export_statement" or "ambient_declaration" or "expression_statement"
                && tree.Children(declaration).FirstOrDefault(c => tree.Nodes[c].IsNamed && tree.Nodes[c].Kind is not ("comment" or "decorator"), -1) is >= 0 and int inner)
            {
                declaration = inner;
            }

            IEnumerable<int> declarations = tree.Nodes[declaration].Kind is "lexical_declaration" or "variable_declaration" ? tree.Children(declaration) : [declaration];
            foreach (int name in declarations.Select(c => tree.Child(c, "name")).OfType<int>())
            {
                yield return ("", tree.TextOf(name).ToString());
            }

            if (tree.Nodes[declaration].Kind is "class_declaration" or "abstract_class_declaration" && tree.Child(declaration, "name") is { } owner && tree.Child(declaration, "body") is { } body)
            {
                foreach (int key in tree.Children(body).Select(m => tree.Child(m, "name") ?? tree.Child(m, "property")).OfType<int>())
                {
                    yield return (tree.TextOf(owner).ToString(), tree.TextOf(key).ToString());
                }
            }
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

            // ['total']() and 'total'() may be another total().
            string owner = tree.TextOf(named).ToString();
            bool isPlain = tree.Children(body).Select(m => tree.Child(m, "name") ?? tree.Child(m, "property")).OfType<int>().All(k => tree.Nodes[k].Kind is "property_identifier" or "private_property_identifier");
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
                        yield return new Candidate(member, member, tree.TextOf(key).ToString(), owner, tree.Nodes[member].Kind != "method_definition" || !isPlain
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

    /// <param name="Node">All that moves, with its <c>export</c>.</param>
    /// <param name="Before">The comments between it and what is before it.</param>
    private sealed record Candidate(int Node, int Declaration, string Name, string Container, bool RunsInPlace, IReadOnlyList<int> Before);
}
