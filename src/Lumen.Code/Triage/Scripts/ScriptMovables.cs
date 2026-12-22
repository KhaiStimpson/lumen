using Lumen.Code.Symbols.Web;
using Lumen.Code.TypeScript;
using Lumen.Code.TypeScript.Modules;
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
                named.GetValueOrDefault((candidate.Container, candidate.Name)) > 1 ? "it is declared in more than one place, and their order counts" : candidate.RunsInPlace ? RunsInPlace : null,
                own);
        }
    }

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

    /// <summary>
    /// Why a declaration that moved to another file may leave something behind that means it, or be found by something
    /// there that meant another; null when neither can be. Files that don't change aren't looked at, so an exported one
    /// must still be exported from where it was.
    /// </summary>
    public static string? LeftBehind(HunkContext context, Movable from, Movable to)
    {
        if (from.Container.Length > 0)
        {
            return "it is now a member of another class";
        }

        if (ScriptHunkProof.Side(context, from.Path, isBase: true) is not { } fromBase || ScriptHunkProof.Side(context, to.Path, isBase: false) is not { } toHead)
        {
            return "a file it moved between can't be read";
        }

        string name = from.Name;
        FileNames was = NamesByText(context, from.Path, true, fromBase);
        FileNames now = NamesByText(context, to.Path, false, toHead);
        if (!was.IsModule || !now.IsModule)
        {
            return "a file without imports or exports shares its names with others";
        }

        HashSet<string> given = [.. now.Exported[name]];
        string[] exported = [.. was.Exported[name]];
        FileNames? left = ScriptHunkProof.Side(context, from.Path, isBase: false) is { } fromHead ? NamesByText(context, from.Path, false, fromHead) : null;
        if (!exported.All(e => left?.PassedOn[e].Any(x => x.Source is { } source && given.Contains(source) && IsFile(from.Path, x.Specifier!, to.Path)) == true))
        {
            return $"other files may still import it from {from.Path}";
        }

        if (left is null ? context.Sources.Head(from.Path) is not null : !left.Uses[name].All(n => IsOther(n) || IsImported(n, from.Path, to.Path, given)))
        {
            return $"{from.Path} still uses the name";
        }

        FileNames? there = ScriptHunkProof.Side(context, to.Path, isBase: true) is { } toBase ? NamesByText(context, to.Path, true, toBase) : null;
        if (there is null ? context.Sources.Base(to.Path) is not null : !there.Uses[name].All(n => IsOther(n) || IsImported(n, to.Path, from.Path, exported)))
        {
            return $"{to.Path} already used the name";
        }

        return null;

        // A parameter or a variable inside a function that happens to have the same name.
        static bool IsOther(TsName use) => use.Symbol is { IsTopLevel: false, Import: null };

        static bool IsImported(TsName use, string path, string target, IReadOnlyCollection<string> names) =>
            use.Symbol?.Import is { } import && names.Contains(import.Name) && IsFile(path, import.Specifier, target);
    }

    /// <summary>A file's names to look up: a file that is split asks once for every declaration that moved.</summary>
    private static FileNames NamesByText(HunkContext context, string path, bool isBase, ScriptFingerprint file) =>
        context.Workspace.GetOrAdd((isBase ? "script-uses:base:" : "script-uses:head:") + path, () =>
        {
            TsCodeFile names = NamesOf(context, path, isBase, file);
            return new FileNames(
                names.Module.Imports.Any(i => i.Names.Count > 0) || names.Module.Exports.Count > 0,
                names.Names.Where(n => n.Owner is null && n.Module is null).ToLookup(n => names.Text.Substring(n.Start, n.Length)),
                names.Module.Exports.Where(e => e.Specifier is null && e.Source is not null).ToLookup(e => e.Source!, e => e.Name),
                names.Module.Exports.Where(e => e.Specifier is not null).ToLookup(e => e.Name));
        });

    /// <summary>Whether a relative import names the file; an alias or a package may or may not.</summary>
    private static bool IsFile(string path, string specifier, string target)
    {
        string module = ModuleOf(path, specifier);
        string bare = target[..^Path.GetExtension(target).Length];
        return specifier.StartsWith('.') && (module == bare || module == target || module == bare + ".js" || module == bare + ".jsx" || module + "/index" == bare);
    }

    private static TsCodeFile NamesOf(HunkContext context, string path, bool isBase, ScriptFingerprint file) =>
        context.Workspace.GetOrAdd((isBase ? "script-names:base:" : "script-names:head:") + path, () => TsCodeReader.Read(path, file.Tree));

    /// <summary>What each name used in a declaration, but not declared there, stands for as seen from its file.</summary>
    private static List<string> SurroundingsOf(HunkContext context, string path, bool isBase, ScriptFingerprint file, int node)
    {
        TypeScriptTree tree = file.Tree;
        TsCodeFile names = NamesOf(context, path, isBase, file);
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

    /// <param name="Uses">Every use of a name that isn't a member's.</param>
    /// <param name="Exported">The names a declaration is exported under.</param>
    /// <param name="PassedOn">What is exported from another module, by the name it gets.</param>
    private sealed record FileNames(bool IsModule, ILookup<string, TsName> Uses, ILookup<string, string> Exported, ILookup<string, ModuleExport> PassedOn);

    /// <param name="Node">All that moves, with its <c>export</c>.</param>
    /// <param name="Before">The comments between it and what is before it.</param>
    private sealed record Candidate(int Node, int Declaration, string Name, string Container, bool RunsInPlace, IReadOnlyList<int> Before);
}
