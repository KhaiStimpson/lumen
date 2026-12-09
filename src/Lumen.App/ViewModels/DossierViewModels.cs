using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Lumen.Contracts;

namespace Lumen.App.ViewModels;

/// <summary>How a member's declaration compares with the base.</summary>
public enum SignatureState
{
    /// <summary>The base side isn't loaded, or several overloads share the name and none matches.</summary>
    Unknown,

    /// <summary>The base has no member of this name and kind in the same type: new here, or renamed.</summary>
    New,

    Unchanged,

    Changed,
}

/// <summary>Where a call site stands against this change.</summary>
public enum CallerState
{
    /// <summary>The call's line was added or changed by this change.</summary>
    Changed,

    /// <summary>In a file this change touches, on a line it didn't touch.</summary>
    Unchanged,

    /// <summary>In a file this change doesn't touch.</summary>
    Outside,
}

public enum FindingKind
{
    /// <summary>Something to look at before approving.</summary>
    Check,

    /// <summary>The evidence says this is consistent.</summary>
    Ok,

    /// <summary>A fact worth knowing, neither good nor bad.</summary>
    Info,
}

/// <summary>The one line the Dossier leads with: a plain verdict, and the evidence under it.</summary>
public sealed record DossierFinding(FindingKind Kind, string Label, string Text, string Detail)
{
    public bool IsCheck => Kind == FindingKind.Check;

    public bool IsOk => Kind == FindingKind.Ok;

    public bool IsInfo => Kind == FindingKind.Info;
}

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

/// <summary>One call site of the member the Dossier is on.</summary>
public sealed partial class DossierCallerViewModel(SymbolUsage usage, string sliceLabel, bool signatureChanged, Func<SymbolLocation, Task> open) : ObservableObject
{
    public SymbolUsage Usage { get; } = usage;

    /// <summary>1-based place in the list: the digit key that peeks at it (1 to 9).</summary>
    public int Number { get; init; }

    public string NumberLabel => Number is > 0 and < 10 ? Number.ToString(CultureInfo.InvariantCulture) : "";

    public bool HasNumber => NumberLabel.Length > 0;

    /// <summary>Whether you've read the caller's file: marked reviewed in its slice or ticked Viewed. Null outside the PR.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ReadLabel), nameof(HasReadLabel), nameof(IsUnread), nameof(IsReadNow))]
    public partial bool? IsRead { get; set; }

    /// <summary>"Read" or "Unread"; empty outside the PR, where there is nothing to read.</summary>
    public string ReadLabel => IsRead switch { true => "Read", false => "Unread", null => "" };

    public bool HasReadLabel => IsRead is not null;

    public bool IsUnread => IsRead == false;

    public bool IsReadNow => IsRead == true;

    public SymbolLocation Location => Usage.Location;

    public CallerState State { get; } = DossierAnalysis.StateOf(usage.Location);

    /// <summary>The calling member ("OrderService.SaveAsync(Order)"), or the file when the engine didn't say.</summary>
    public string Caller => Usage.Enclosing.Length > 0 ? Usage.Enclosing : FileName;

    public string FileName => Location.Path[(Location.Path.LastIndexOf('/') + 1)..];

    /// <summary>"Pages/Orders/Edit.cshtml.cs:86 · slice 2", "Jobs/NightlyJob.cs:58 · outside this PR".</summary>
    public string WhereLabel => string.Create(CultureInfo.InvariantCulture, $"{Location.Path}:{Location.Line}")
        + (State == CallerState.Outside ? " · outside this PR" : sliceLabel.Length > 0 ? " · " + sliceLabel : "");

    public string StateLabel => State switch
    {
        CallerState.Changed => "Changed",
        CallerState.Unchanged => "Not changed",
        _ => "Outside PR",
    };

    /// <summary>The call line's text, trimmed, for the tooltip.</summary>
    public string LineText => Location.LineText.Trim();

    /// <summary>Not changed by this PR while the signature changed: the state to look at, so it carries the warning colour.</summary>
    public bool NeedsLook => signatureChanged && State != CallerState.Changed;

    public bool IsChanged => State == CallerState.Changed;

    [RelayCommand]
    public Task OpenAsync() => open(Location);
}

/// <summary>One line of "Still open" / "Before it posts": a fact, done or open, and where to go to deal with it.</summary>
public sealed partial class ReviewCheckViewModel(bool done, string text, Func<Task>? go = null) : ObservableObject
{
    public bool IsDone { get; } = done;

    public bool IsOpen => !IsDone;

    public string StateLabel => IsDone ? "Done" : "Open";

    public string Text { get; } = text;

    public bool HasGo => go is not null && !IsDone;

    [RelayCommand]
    public Task GoAsync() => go?.Invoke() ?? Task.CompletedTask;
}

/// <summary>Pending comments under one slice (or "Other files"), in reading order.</summary>
public sealed class ReviewDraftGroupViewModel(string title, IReadOnlyList<PendingCommentViewModel> comments)
{
    public string Title { get; } = title;

    public IReadOnlyList<PendingCommentViewModel> Comments { get; } = comments;

    public string CountLabel => Comments.Count.ToString(CultureInfo.InvariantCulture);
}
