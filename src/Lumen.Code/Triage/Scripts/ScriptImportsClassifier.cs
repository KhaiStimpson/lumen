using Lumen.Code.TypeScript;
using Lumen.Domain;
using Lumen.Triage;

namespace Lumen.Code.Triage.Scripts;

/// <summary>
/// Proves a hunk only touches import statements. The names in braces and <c>import type</c> have no order, so moving
/// those is mechanical. Any other import runs a module, in the order they are written: a change to those stays open.
/// </summary>
internal sealed class ScriptImportsClassifier : IHunkClassifier
{
    public HunkVerdict? Classify(HunkContext context)
    {
        if (ScriptHunkProof.For(context) is not { SameTokens: false, SameComments: true } proof)
        {
            return null;
        }

        Parts before = Split(proof.Before);
        Parts after = Split(proof.After);
        if (!ScriptToken.AreSame(before.Code, after.Code))
        {
            return null;
        }

        if (before.Run.SequenceEqual(after.Run, StringComparer.Ordinal) && before.Types.Order(StringComparer.Ordinal).SequenceEqual(after.Types.Order(StringComparer.Ordinal), StringComparer.Ordinal))
        {
            return new(ChangeClass.ImportsOnly, FoldKind.Mechanical, ["imported names reordered"]);
        }

        string[] added = [.. after.Names.Except(before.Names, StringComparer.Ordinal)];
        string[] removed = [.. before.Names.Except(after.Names, StringComparer.Ordinal)];
        return (added.Length, removed.Length) switch
        {
            (0, 0) => Open("imports changed", "their order is the order in which modules run"),
            (_, 0) => Open("imports added: " + string.Join(", ", added), "a module may run that did not before"),
            (0, _) => Open("imports removed: " + string.Join(", ", removed), "a module may no longer run"),
            _ => Open($"imports changed: +{string.Join(", ", added)} −{string.Join(", ", removed)}", "names may mean something else"),
        };

        static HunkVerdict Open(string reason, string why) => new(ChangeClass.ImportsOnly, FoldKind.Open, [reason, why]);
    }

    private static Parts Split(ScriptFingerprint file)
    {
        TypeScriptTree tree = file.Tree;
        Parts parts = new([], [], [], []);
        int loads = 0;
        for (int i = 0; i < file.Statements.Count; i++)
        {
            (int statement, int from) = file.Statements[i];
            IEnumerable<ScriptToken> tokens = file.Tokens.Skip(from).Take((i + 1 < file.Statements.Count ? file.Statements[i + 1].From : file.Tokens.Count) - from);

            // import x = require('x') runs where it is written.
            if (tree.Nodes[statement].Kind != "import_statement" || tree.Child(statement, "source") is null)
            {
                loads += tree.Nodes[statement].Kind == "export_statement" && tree.Child(statement, "source") is not null ? 1 : 0;
                parts.Code.AddRange(tokens);
                continue;
            }

            int braces = Descendants(tree, statement).FirstOrDefault(n => tree.Nodes[n].Kind == "named_imports", -1);
            string[] names = braces < 0 ? [] : [.. tree.Children(braces).Where(c => tree.Nodes[c].Kind == "import_specifier").Select(c => string.Join(' ', Descendants(tree, c).Where(n => tree.Nodes[n].After == n + 1 && tree.Nodes[n].Kind != "comment").Select(n => tree.TextOf(n).ToString())))];
            string frame = string.Join(' ', tokens.Where(t => t.Text.Length > 0 && !(braces >= 0 && t.Node > braces && t.Node < tree.Nodes[braces].After)).Select(t => t.Text));
            string import = $"{frame} {{{string.Join(',', names.Order(StringComparer.Ordinal))}}}";
            if (tree.Children(statement).Any(c => tree.Nodes[c].Kind == "type"))
            {
                parts.Types.Add(import);
            }
            else
            {
                // An "export … from" between them runs its module too.
                parts.Run.Add($"{loads} {import}");
            }

            parts.Names.AddRange(names.Length > 0 ? names : [string.Join(' ', tokens.Where(t => t.Kind is "identifier" or "string").Select(t => t.Text))]);
        }

        return parts;
    }

    private static IEnumerable<int> Descendants(TypeScriptTree tree, int node) => Enumerable.Range(node + 1, tree.Nodes[node].After - node - 1);

    /// <param name="Code">Everything that isn't an import.</param>
    /// <param name="Run">The imports that run a module, in order.</param>
    /// <param name="Types">The imports that are gone once compiled.</param>
    private sealed record Parts(List<ScriptToken> Code, List<string> Run, List<string> Types, List<string> Names);
}
