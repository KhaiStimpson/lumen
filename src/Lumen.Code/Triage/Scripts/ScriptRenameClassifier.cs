using System.Text.RegularExpressions;
using Lumen.Code.TypeScript;
using Lumen.Code.TypeScript.Navigation;
using Lumen.Domain;
using Lumen.Triage;

namespace Lumen.Code.Triage.Scripts;

/// <summary>
/// Proves a hunk of TypeScript is part of a pure rename of names that no other file can see: variables, parameters,
/// functions and types that aren't exported. A property, a prop or an import's own name is somebody else's too, and a
/// class has its name when the program runs, so those stay open.
/// </summary>
internal sealed class ScriptRenameClassifier : IHunkClassifier
{
    /// <summary>Names that mean something to the language, the module system or JSX, whoever declares them.</summary>
    private static readonly HashSet<string> Special = new(StringComparer.Ordinal) { "arguments", "eval", "undefined", "async", "await", "yield", "let", "static", "require", "module", "exports", "React", "h", "NaN", "Infinity", "globalThis" };

    public HunkVerdict? Classify(HunkContext context)
    {
        if (ScriptHunkProof.For(context) is not { SameTokens: false } proof || Between(proof.Before.Tokens, proof.After.Tokens) is not { Count: > 0 } map || !CommentsFollow(proof, map)
            || !map.All(m => context.Workspace.GetOrAdd($"script-rename:{context.File.Path}:{m.Key}>{m.Value}", () => IsPrivateRename(context, m.Key, m.Value))))
        {
            return null;
        }

        string title = string.Join(", ", map.OrderBy(p => p.Key, StringComparer.Ordinal).Select(p => $"`{p.Key}`→`{p.Value}`"));

        // Nobody else can see the name, so the same rename in another file is another one.
        return new(ChangeClass.Rename, FoldKind.Mechanical, ["pure rename " + title], new GroupClaim($"rename:{context.File.Path}:{title}", $"Renamed {title} in {Path.GetFileName(context.File.Path)}"));
    }

    /// <summary>The one-to-one map of names that makes one side the other; null when there is none.</summary>
    private static Dictionary<string, string>? Between(IReadOnlyList<ScriptToken> before, IReadOnlyList<ScriptToken> after)
    {
        if (before.Count != after.Count)
        {
            return null;
        }

        Dictionary<string, string> map = new(StringComparer.Ordinal);
        Dictionary<string, string> back = new(StringComparer.Ordinal);
        for (int i = 0; i < before.Count; i++)
        {
            (ScriptToken a, ScriptToken b) = (before[i], after[i]);
            if (ScriptToken.AreSame(a, b))
            {
                continue;
            }

            if (a.Kind != b.Kind || !a.IsName || !b.IsName || !a.HasSameLines(b) || !Bind(map, a.Text, b.Text) || !Bind(back, b.Text, a.Text))
            {
                return null;
            }
        }

        return map;

        static bool Bind(Dictionary<string, string> names, string from, string to) => names.TryGetValue(from, out string? known) ? known == to : names.TryAdd(from, to);
    }

    private static bool CommentsFollow(ScriptHunkProof proof, Dictionary<string, string> map)
    {
        if (proof.SameComments)
        {
            return true;
        }

        IEnumerable<string> renamed = proof.Before.Comments.Select(c => map.Aggregate(c, (text, p) => Regex.Replace(text, $@"(?<![\w$]){Regex.Escape(p.Key)}(?![\w$])", p.Value.Replace("$", "$$", StringComparison.Ordinal))));
        return renamed.SequenceEqual(proof.After.Comments, StringComparer.Ordinal);
    }

    /// <summary>
    /// Judged on the whole file before and after, not on one hunk: the old name is gone, the new one is new, and every use
    /// belongs to the declaration that it belonged to.
    /// </summary>
    private static bool IsPrivateRename(HunkContext context, string from, string to)
    {
        if (Special.Contains(from) || Special.Contains(to)
            || ScriptHunkProof.Side(context, context.File.Path, isBase: true)?.Tree is not { } before || ScriptHunkProof.Side(context, context.File.Path, isBase: false)?.Tree is not { } after
            || Mentions(before, to) || Mentions(after, from) || Mentions(before, "eval") || MayHideAUse(context.File.Path, before, from))
        {
            return false;
        }

        TsCodeFile old = context.Workspace.GetOrAdd("script-names:base:" + context.File.Path, () => TsCodeReader.Read(context.File.Path, before));
        TsCodeFile now = context.Workspace.GetOrAdd("script-names:head:" + context.File.Path, () => TsCodeReader.Read(context.File.Path, after));
        return UsesOf(old, before, from, to) is { } was && UsesOf(now, after, to, from) is { } @is && was.SequenceEqual(@is);
    }

    /// <summary>Whether a tree has the word as a name of a value or a type.</summary>
    private static bool Mentions(TypeScriptTree tree, string name) => tree.Nodes.Any(n => IsName(n.Kind) && n.End - n.Start == name.Length && tree.Text.AsSpan(n.Start, name.Length).SequenceEqual(name));

    /// <summary>A comment for a tool that says the name (<c>@jsx h</c>), or a name spelled with an escape.</summary>
    private static bool MayHideAUse(string path, TypeScriptTree tree, string name) => Enumerable.Range(0, tree.Nodes.Count).Any(i =>
        (tree.Nodes[i].Kind == "comment" && tree.TextOf(i).Contains(name, StringComparison.Ordinal) && ScriptFingerprint.IsForATool(path, tree.TextOf(i).ToString()))
        || (IsName(tree.Nodes[i].Kind) && tree.TextOf(i).Contains('\\')));

    private static bool IsName(string kind) => kind is "identifier" or "type_identifier" or "shorthand_property_identifier" or "shorthand_property_identifier_pattern";

    /// <summary>Which of its declarations each use of a name means, in reading order; null when the name can be seen from outside, or a use isn't understood.</summary>
    private static List<int>? UsesOf(TsCodeFile file, TypeScriptTree tree, string name, string other)
    {
        // { order } and { order } = props are a property's name too, and so is a name between an import's braces.
        for (int i = 0; i < tree.Nodes.Count; i++)
        {
            TypeScriptNode node = tree.Nodes[i];
            if (IsName(node.Kind) && tree.TextOf(i).SequenceEqual(name) && (node.Kind.StartsWith("shorthand", StringComparison.Ordinal)
                || tree.Nodes[node.Parent].Kind is "export_specifier" || (tree.Nodes[node.Parent].Kind == "import_specifier" && node.Field == "name")))
            {
                return null;
            }
        }

        List<TsSymbol> declared = [.. file.Symbols.Where(s => s.Name == name && !(s.Container >= 0 && s.Word is "property" or "method"))];
        bool isModule = file.Module.Imports.Any(i => i.Names.Count > 0) || file.Module.Exports.Count > 0;
        if (declared.Count == 0 || !declared.TrueForAll(IsPrivate))
        {
            return null;
        }

        // A function's name is also a value while the program runs.
        if (declared.Exists(s => s.Word == "function") && tree.Nodes.Any(n => n.Kind == "property_identifier" && n.Field == "property" && tree.Text.AsSpan(n.Start, n.End - n.Start).SequenceEqual("name")
            && tree.Child(n.Parent, "object") is { } owner && tree.TextOf(owner).SequenceEqual(name)))
        {
            return null;
        }

        List<int> uses = [.. declared.SelectMany(s => s.Places.Select(_ => s.Id)).Select(Rank)];
        foreach (TsName use in file.Names.Where(n => n.Owner is null && n.Module is null && file.Text.AsSpan(n.Start, n.Length).SequenceEqual(name)))
        {
            // <row /> is the browser's, <Row /> is the code's.
            if (use.Symbol is not { } meant || !declared.Contains(meant) || (use.Use is TsNameUse.Render or TsNameUse.Closing && !(char.IsAsciiLetterUpper(name[0]) && char.IsAsciiLetterUpper(other[0]))))
            {
                return null;
            }

            uses.Add(Rank(meant.Id));
        }

        return uses;

        int Rank(int id) => declared.FindIndex(s => s.Id == id);

        // A file without imports or exports shares its top with every other such file.
        bool IsPrivate(TsSymbol symbol) => symbol.Container < 0 && symbol.Word is "const" or "let" or "var" or "parameter" or "function" or "type parameter" or "interface" or "type" or "import"
            && !(symbol.IsTopLevel && (!isModule || file.Module.Exports.Any(e => e.Specifier is null && e.Name == name)));
    }
}
