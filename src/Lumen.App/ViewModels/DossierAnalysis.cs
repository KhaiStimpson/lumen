using System.Globalization;
using Lumen.Contracts;

namespace Lumen.App.ViewModels;

/// <summary>
/// The Dossier's reasoning, kept apart from the view model so it can be tested on its own: no engine, no UI. Everything
/// here is a fact read from the outlines and the caller search; nothing is guessed.
/// </summary>
public static class DossierAnalysis
{
    /// <summary>Kinds whose callers the engine's Callers search can list.</summary>
    public static bool HasCallers(CodeSymbolKind kind) => kind is CodeSymbolKind.Method or CodeSymbolKind.Constructor or CodeSymbolKind.Property
        or CodeSymbolKind.Indexer or CodeSymbolKind.Event or CodeSymbolKind.Operator;

    /// <summary>Kinds the Dossier follows: members of a type. A type itself, a namespace or markup leaves it on the slice.</summary>
    public static bool Follows(string path, CodeSymbolKind kind) =>
        path.EndsWith(".cs", StringComparison.OrdinalIgnoreCase)
        && kind is CodeSymbolKind.Method or CodeSymbolKind.Constructor or CodeSymbolKind.Destructor or CodeSymbolKind.Property
            or CodeSymbolKind.Indexer or CodeSymbolKind.Event or CodeSymbolKind.Operator or CodeSymbolKind.Field or CodeSymbolKind.Constant
            or CodeSymbolKind.Delegate or CodeSymbolKind.EnumMember;

    /// <summary>The names of the types (and members) around <paramref name="item"/>, outermost first.</summary>
    public static IReadOnlyList<string> Parents(IEnumerable<OutlineItem> outline, OutlineItem item) =>
        [.. outline.Where(i => i.Depth < item.Depth && i.Line <= item.Line && i.EndLine >= item.EndLine).OrderBy(i => i.Depth).Select(i => i.Name)];

    /// <summary>
    /// Finds the member in the base: same name, same kind, inside the same types. A matching detail means unchanged;
    /// one candidate with another detail means changed; several overloads with none matching can't be told apart.
    /// </summary>
    public static (SignatureState State, string? BaseDetail) CompareSignature(OutlineItem head, IReadOnlyList<OutlineItem> headOutline, IReadOnlyList<OutlineItem>? baseOutline)
    {
        if (baseOutline is null)
        {
            return (SignatureState.Unknown, null);
        }

        IReadOnlyList<string> parents = Parents(headOutline, head);
        List<OutlineItem> candidates = baseOutline.Where(b => b.Name == head.Name && b.Kind == head.Kind && Parents(baseOutline, b).SequenceEqual(parents)).ToList();
        if (candidates.Count == 0)
        {
            return (SignatureState.New, null);
        }

        if (candidates.Any(c => c.Detail == head.Detail))
        {
            return (SignatureState.Unchanged, head.Detail);
        }

        return candidates.Count == 1 ? (SignatureState.Changed, candidates[0].Detail) : (SignatureState.Unknown, null);
    }

    public static CallerState StateOf(SymbolLocation location) =>
        location.OnChangedLine ? CallerState.Changed : location.InChange ? CallerState.Unchanged : CallerState.Outside;

    /// <summary>The verdict for a member, or null when there is nothing worth leading with.</summary>
    public static DossierFinding? Assess(SignatureState signature, IReadOnlyList<CallerState>? callers)
    {
        if (callers is null)
        {
            return null;
        }

        int notChanged = callers.Count(c => c != CallerState.Changed);
        int outside = callers.Count(c => c == CallerState.Outside);
        switch (signature)
        {
            case SignatureState.Changed when notChanged > 0:
                return new DossierFinding(
                    FindingKind.Check,
                    "Check",
                    string.Create(CultureInfo.InvariantCulture, $"{Count(notChanged, "caller")} {(notChanged == 1 ? "wasn't" : "weren't")} changed by this PR.")
                        + (outside > 0 ? string.Create(CultureInfo.InvariantCulture, $" {outside} {(outside == 1 ? "is" : "are")} outside it.") : ""),
                    $"The signature changed. Make sure {(notChanged == 1 ? "it still compiles and means" : "they still compile and mean")} the same thing.");
            case SignatureState.Changed when callers.Count > 0:
                return new DossierFinding(
                    FindingKind.Ok,
                    "Updated",
                    callers.Count == 1 ? "Its one caller was changed in this PR too." : string.Create(CultureInfo.InvariantCulture, $"All {callers.Count} callers were changed in this PR too."),
                    "The signature changed, and every call site moved with it.");
            case SignatureState.Changed:
                return new DossierFinding(FindingKind.Info, "No callers", "The signature changed, and nothing in the code calls it directly.", "It may be reached another way: a page handler, dependency injection or reflection.");
            case SignatureState.New when callers.Count == 0:
                return new DossierFinding(FindingKind.Info, "No callers", "New here, and nothing in the code calls it directly.", "It may be reached another way: a page handler, dependency injection or reflection.");
            default:
                return null;
        }
    }

    /// <summary>A comment that quotes the evidence, for the reviewer to edit before adding it.</summary>
    public static string CommentFor(string member, string? headDetail, IEnumerable<DossierCallerViewModel> callers)
    {
        List<string> lines = callers.Where(c => c.State != CallerState.Changed).Select(c => $"- `{c.Location.Path}:{c.Location.Line}`{(c.Caller.Length > 0 ? $" in `{c.Caller}`" : "")}").ToList();
        string subject = headDetail is { Length: > 0 } ? headDetail : member;
        return lines.Count == 0
            ? $"`{subject}`: "
            : $"The signature changed to `{subject}`, but {(lines.Count == 1 ? "this caller wasn't" : "these callers weren't")} changed by this PR:\n{string.Join('\n', lines)}";
    }

    private static string Count(int n, string noun) => string.Create(CultureInfo.InvariantCulture, $"{n} {noun}{(n == 1 ? "" : "s")}");
}
