using Lumen.Code.TypeScript;
using Lumen.Domain;
using Lumen.Triage;

namespace Lumen.Code.Triage.Scripts;

/// <summary>
/// The first step of every TypeScript proof, as <see cref="CSharpHunkProof"/> is of C#'s: the base file, and the base
/// file with only this hunk applied.
/// </summary>
internal sealed record ScriptHunkProof(ScriptFingerprint Before, ScriptFingerprint After)
{
    /// <summary>
    /// Characters parsed for one pull request's hunks, each of which needs its whole file. That is 500 hunks in files of
    /// 1,000 lines; the hunks after that are simply not proven.
    /// </summary>
    private const int MaxParsed = 20_000_000;

    /// <summary>Null when the file isn't TypeScript, a side has errors or can't be read in full, or the hunk touches a comment that is for a tool.</summary>
    public static ScriptHunkProof? For(HunkContext context) =>
        context.Workspace.GetOrAdd($"script-proof:{context.File.Path}:{context.Hunk.OldStart}:{context.Hunk.NewStart}", () => Create(context));

    /// <summary>A side of a changed file, read once.</summary>
    public static ScriptFingerprint? Side(HunkContext context, string path, bool isBase) =>
        context.Workspace.GetOrAdd((isBase ? "script:base:" : "script:head:") + path, () => (isBase ? context.Sources.Base(path) : context.Sources.Head(path)) is { } text ? ScriptFingerprint.Of(path, text) : null);

    private static ScriptHunkProof? Create(HunkContext context)
    {
        string path = context.File.Path;

        // A renamed file may be read by another grammar: .ts and .tsx disagree on <T>x.
        if (!TypeScriptSource.IsTypeScript(path) || context.File.Kind == FileChangeKind.Added || (context.File.OldPath is { } old && Path.GetExtension(old) != Path.GetExtension(path))
            || context.Hunk.Lines.Any(l => ScriptFingerprint.IsForATool(path, l.Text))
            || Side(context, path, isBase: true) is not { } before || Side(context, path, isBase: false) is null || HunkApplier.ApplyToBase(context.BaseText!, context.Hunk) is not { } applied)
        {
            return null;
        }

        Budget budget = context.Workspace.GetOrAdd("script-budget", () => new Budget());
        budget.Parsed += applied.Length;
        if (budget.Parsed > MaxParsed || ScriptFingerprint.Of(path, applied) is not { } after)
        {
            return null;
        }

        // A line of a long comment for a tool doesn't say so itself.
        return before.Comments.Except(after.Comments).Concat(after.Comments.Except(before.Comments)).Any(c => ScriptFingerprint.IsForATool(path, c)) ? null : new ScriptHunkProof(before, after);
    }

    public bool SameTokens => _sameTokens ??= ScriptToken.AreSame(Before.Tokens, After.Tokens);

    private bool? _sameTokens;

    public bool SameComments => Before.Comments.SequenceEqual(After.Comments, StringComparer.Ordinal);

    private sealed class Budget
    {
        public long Parsed { get; set; }
    }
}
