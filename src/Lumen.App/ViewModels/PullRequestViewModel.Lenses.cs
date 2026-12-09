using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Grpc.Core;
using Lumen.App.Diff;
using Lumen.App.Diff.Symbols;
using Lumen.App.Services;
using Lumen.Contracts;

namespace Lumen.App.ViewModels;

/// <summary>
/// A member lens: the quiet line above a changed type or member, "N references, M outside
/// this change". Its row is reserved as soon as the file's outline says the member is changed; the counts fill in
/// when <c>GetMemberLenses</c> answers, without moving the code.
/// </summary>
public sealed partial class MemberLensViewModel(string path, OutlineItem member, bool displaced, int indentColumns, Func<MemberLensViewModel, Task> open) : ObservableObject
{
    public const string CardPrefix = "lens:";

    public string Id { get; } = string.Create(CultureInfo.InvariantCulture, $"{CardPrefix}{path}:{member.Line}:{member.Column}");

    public string Path { get; } = path;

    public OutlineItem Member { get; } = member;

    /// <summary>
    /// The lens stands above the first line of the member the diff shows, not its declaration (only the body changed):
    /// it then names the member.
    /// </summary>
    public bool IsDisplaced { get; } = displaced;

    public string MemberLabel => IsDisplaced ? $"{Member.Name} · " : "";

    /// <summary>The declaration's indentation, in columns, so the lens lines up with the code under it.</summary>
    public int IndentColumns { get; } = indentColumns;

    /// <summary>"3 references, 1 outside this change"; "…" until the counts arrive.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Tip))]
    public partial string Text { get; private set; } = "references…";

    [ObservableProperty]
    public partial bool IsLoaded { get; private set; }

    /// <summary>Some of the references are outside this change (written in words; the weight only repeats it).</summary>
    [ObservableProperty]
    public partial bool HasOutside { get; private set; }

    public string Tip => $"{Member.Detail}: {Text}. Click (or Alt+2 with the caret in it) to list them.";

    public void Apply(MemberLens? lens)
    {
        IsLoaded = true;
        if (lens is null)
        {
            Text = "references unknown";
            return;
        }

        HasOutside = lens.OutsideChange > 0;
        Text = lens.References == 0 && lens.OutsideChange == 0
            ? "0 references"
            : string.Create(CultureInfo.InvariantCulture, $"{lens.References} {(lens.References == 1 ? "reference" : "references")}, {lens.OutsideChange} outside this change");
    }

    public void Fail(string reason)
    {
        IsLoaded = true;
        Text = reason;
    }

    [RelayCommand]
    public Task OpenAsync() => open(this);
}

/// <summary>Member lenses: anchors for the document builder, lazy loading after the file is shown, and the preference.</summary>
public sealed partial class PullRequestViewModel
{
    private readonly Dictionary<string, MemberLensViewModel> _lenses = new(StringComparer.Ordinal);
    private readonly Dictionary<string, MemberLenses> _lensCache = new(StringComparer.Ordinal);
    private string? _lensPath;
    private CancellationTokenSource? _lensLoad;
    private FileSymbols? _lensHead;

    /// <summary>The lens views by card id (the view's card factory asks).</summary>
    public MemberLensViewModel? ResolveLens(string cardId) => _lenses.GetValueOrDefault(cardId);

    /// <summary>The lenses in the shown file, top to bottom.</summary>
    public IReadOnlyList<MemberLensViewModel> Lenses => [.. _lenses.Values.OrderBy(l => l.Member.Line)];

    /// <summary>
    /// The lens preference changed (the view on screen tells its review, so a review no window shows never listens to
    /// the app-wide settings): the rows come or go, keeping the line at the top where it was.
    /// </summary>
    public void OnMemberLensesSettingChanged()
    {
        // A closed review (its window may linger) has nothing to show.
        if (_lifetime.IsCancellationRequested)
        {
            return;
        }

        RebuildCurrentDiff();
        if (CodeAreaSettings.Current.MemberLenses && ShownPath is { } path)
        {
            _ = LoadLensesAsync(path);
        }
    }

    /// <summary>
    /// Lens rows for a changed file's diff: one above each changed type or member the document shows (above its
    /// declaration, or above the first of its lines the diff shows). None in a source view, for a file without an
    /// outline yet, or with lenses turned off.
    /// </summary>
    private List<CardAnchor> LensAnchors(string path, FileDiff diff, string? headText)
    {
        if (!CodeAreaSettings.Current.MemberLenses || IsSourceView || CurrentSymbols.Path != path
            || CurrentSymbols.Head is not { Status: SymbolStatus.Ready } head || ScopeEndsAtHead is false)
        {
            if (_lensPath != path)
            {
                _lenses.Clear();
            }

            return [];
        }

        if (_lensPath != path)
        {
            _lenses.Clear();
            _lensPath = path;
        }

        HashSet<int>? shown = headText is not null
            ? null
            : diff.Hunks.SelectMany(h => h.Lines).Where(l => l.Kind != DiffLineKind.Removed && l.NewNumber > 0).Select(l => l.NewNumber).ToHashSet();
        string[]? lines = headText?.Split('\n');
        List<CardAnchor> anchors = new();
        foreach (OutlineItem member in head.Outline.Where(m => HasLens(path, m)))
        {
            int line = shown is null || shown.Contains(member.Line)
                ? member.Line
                : shown.Where(l => l > member.Line && l <= member.EndLine).DefaultIfEmpty(0).Min();
            if (line <= 0)
            {
                continue;
            }

            string text = lines is not null && member.Line <= lines.Length ? lines[member.Line - 1]
                : diff.Hunks.SelectMany(h => h.Lines).FirstOrDefault(l => l.NewNumber == line && l.Kind != DiffLineKind.Removed)?.Text ?? "";
            MemberLensViewModel lens = new(path, member, displaced: line != member.Line, Indent(text), OpenLensAsync);
            if (_lenses.TryGetValue(lens.Id, out MemberLensViewModel? existing) && existing.IsDisplaced == lens.IsDisplaced)
            {
                lens = existing;
            }
            else
            {
                _lenses[lens.Id] = lens;
                if (_lensCache.TryGetValue(path, out MemberLenses? cached))
                {
                    lens.Apply(Match(cached, member));
                }
            }

            anchors.Add(new CardAnchor(lens.Id, LineSide.Right, line) { Before = true });
        }

        return anchors;
    }

    /// <summary>
    /// A changed C# type or member: what GetMemberLenses counts. A view, script or stylesheet answers with no lenses
    /// (its usages come through Find all references), so none are reserved for it.
    /// </summary>
    internal static bool HasLens(string path, OutlineItem member) =>
        member.Changed && path.EndsWith(".cs", StringComparison.OrdinalIgnoreCase) && member.Kind is not (CodeSymbolKind.Unknown or CodeSymbolKind.Namespace
            or CodeSymbolKind.File or CodeSymbolKind.Element or CodeSymbolKind.StyleRule or CodeSymbolKind.Section or CodeSymbolKind.Local
            or CodeSymbolKind.Parameter or CodeSymbolKind.LocalFunction or CodeSymbolKind.Label);

    private static int Indent(string text)
    {
        int columns = 0;
        foreach (char c in text)
        {
            if (c == '\t')
            {
                columns += CodeAreaSettings.Current.TabSize - (columns % CodeAreaSettings.Current.TabSize);
            }
            else if (c == ' ')
            {
                columns++;
            }
            else
            {
                break;
            }
        }

        return columns;
    }

    private static MemberLens? Match(MemberLenses lenses, OutlineItem member) =>
        lenses.Lenses.FirstOrDefault(l => l.Line == member.Line && l.Column == member.Column)
        ?? lenses.Lenses.FirstOrDefault(l => l.Line == member.Line && l.Name == member.Name);

    /// <summary>The shown file's head outline arrived (or changed): reserve the lens rows, then load the counts.</summary>
    private void OnLensSymbolsChanged(CodeSymbols value)
    {
        if (!CodeAreaSettings.Current.MemberLenses || IsSourceView || value.Path != SelectedFile?.Path || value.Head is not { Status: SymbolStatus.Ready } head
            || ReferenceEquals(head, _lensHead))
        {
            return;
        }

        _lensHead = head;
        if (head.Outline.Any(m => HasLens(value.Path, m)))
        {
            RebuildCurrentDiff();
            _ = LoadLensesAsync(value.Path);
        }
    }

    /// <summary>Asks the engine for the counts once per file (cached), after the file is shown.</summary>
    private async Task LoadLensesAsync(string path)
    {
        if (_lensCache.TryGetValue(path, out MemberLenses? cached))
        {
            ApplyLenses(path, cached);
            return;
        }

#pragma warning disable CA1849 // Cancel (not CancelAsync) on purpose: the cancellation callbacks run now, on this thread, before the next load starts.
        _lensLoad?.Cancel();
#pragma warning restore CA1849
        _lensLoad = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        CancellationToken token = _lensLoad.Token;
        MemberLenses reply;
        try
        {
            reply = await _source.GetMemberLensesAsync(new MemberLensesRequest { PullRequest = Ref, Path = path, Side = CodeSide.Head }, token).ConfigureAwait(true);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            return;
        }
        catch (RpcException ex) when (ex.StatusCode == StatusCode.Cancelled && token.IsCancellationRequested)
        {
            return;
        }
        catch (RpcException ex)
        {
            reply = new MemberLenses { Status = SymbolStatus.NotAvailable, StatusMessage = $"Couldn't ask the engine: {ex.Status.Detail}" };
        }
        catch (EngineUnavailableException ex)
        {
            reply = new MemberLenses { Status = SymbolStatus.NotAvailable, StatusMessage = ex.Message };
        }

        if (reply.Status == SymbolStatus.Ready)
        {
            _lensCache[path] = reply;
        }

        if (!token.IsCancellationRequested)
        {
            ApplyLenses(path, reply);
        }
    }

    private void ApplyLenses(string path, MemberLenses reply)
    {
        foreach (MemberLensViewModel lens in _lenses.Values.Where(l => l.Path == path))
        {
            if (reply.Status == SymbolStatus.Ready)
            {
                lens.Apply(Match(reply, lens.Member));
            }
            else
            {
                lens.Fail(reply.StatusMessage.Length > 0 ? "references unknown: " + reply.StatusMessage : "references unknown");
            }
        }
    }

    /// <summary>A lens's click (or Alt+2): Find all references on its member.</summary>
    private Task OpenLensAsync(MemberLensViewModel lens) =>
        FindUsagesAsync(new SymbolAtRequest { PullRequest = Ref, Path = lens.Path, Side = CodeSide.Head, Line = lens.Member.Line, Column = lens.Member.Column }, UsageSearch.References);

    /// <summary>Alt+2: the references of the changed member the reader is in (its lens), as Visual Studio's CodeLens key.</summary>
    [RelayCommand]
    public Task OpenLensAtCaretAsync()
    {
        MemberLensViewModel? lens = CurrentMember is { } member
            ? _lenses.Values.Where(l => l.Member.Line <= member.Line && l.Member.EndLine >= member.Line).OrderByDescending(l => l.Member.Depth).FirstOrDefault()
            : null;
        if (lens is null)
        {
            Toast = CodeAreaSettings.Current.MemberLenses ? "No lens here: lenses sit above changed types and members." : "Member lenses are off (Settings › Appearance).";
            return Task.CompletedTask;
        }

        return lens.OpenAsync();
    }

    private void ResetLenses()
    {
        _lensLoad?.Cancel();
        _lenses.Clear();
        _lensCache.Clear();
        _lensPath = null;
        _lensHead = null;
    }
}
