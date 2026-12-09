using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Google.Protobuf.Collections;
using Grpc.Core;
using Lumen.App.Diff;
using Lumen.App.Services;
using Lumen.Contracts;

namespace Lumen.App.ViewModels;

/// <summary>The right pane's two tabs.</summary>
public enum PaneTab
{
    /// <summary>What the member at the caret touches, and comments on it.</summary>
    Dossier,

    /// <summary>Every pending comment, what's still open, and Submit.</summary>
    Review,
}

/// <summary>
/// The Dossier: the right pane follows the member the caret is in. It says how its declaration compares with the base,
/// lists its callers and whether this change touched each call, leads with one plain finding when there is one, shows
/// your pending comments on it, and lets you write one next to the evidence. Off a member (between members, a view,
/// a script) it shows the slice. P pins it to the member while you look elsewhere.
/// </summary>
public sealed partial class PullRequestViewModel
{
    private readonly Dictionary<string, IReadOnlyList<SymbolUsage>> _callerCache = new(StringComparer.Ordinal);
    private CancellationTokenSource? _callersLoad;
    private IReadOnlyList<SymbolUsage>? _dossierUsages;

    /// <summary>The tab the right pane shows. Without posting (a local branch) there is only the Dossier.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsDossierTab), nameof(IsReviewTab), nameof(IsTrayOpen))]
    public partial PaneTab PaneTab { get; set; }

    public bool IsDossierTab => PaneTab == PaneTab.Dossier || !CanPost;

    public bool IsReviewTab => PaneTab == PaneTab.Review && CanPost;

    /// <summary>Collapsible; the view starts it closed below about 1400px wide. Flags stay reachable from the slice header.</summary>
    [ObservableProperty]
    public partial bool IsRightPaneOpen { get; set; } = true;

    [RelayCommand]
    public void ToggleRightPane() => IsRightPaneOpen = !IsRightPaneOpen;

    partial void OnIsRightPaneOpenChanged(bool value) => OnPropertyChanged(nameof(IsTrayOpen));

    /// <summary>The Review tab shows fresh quotes and checks each time it opens.</summary>
    partial void OnPaneTabChanged(PaneTab value)
    {
        if (value == PaneTab.Review)
        {
            RefreshReviewPane();
        }
    }

    /// <summary>D: the Dossier tab (opening the pane if it is closed).</summary>
    [RelayCommand]
    public void ShowDossier()
    {
        IsRightPaneOpen = true;
        PaneTab = PaneTab.Dossier;
    }

    /// <summary>The Review tab (opening the pane if it is closed).</summary>
    [RelayCommand]
    public void ShowReview()
    {
        if (CanPost)
        {
            IsTrayOpen = true;
        }
    }

    // The member -------------------------------------------------------------------------------------

    /// <summary>The member the Dossier is on, or null when it shows the slice.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasDossierMember), nameof(IsDossierQuiet), nameof(DossierTitle), nameof(DossierSubtitle), nameof(DossierShowsCallers))]
    public partial OutlineItem? DossierMember { get; private set; }

    /// <summary>The file the Dossier's member is in.</summary>
    public string? DossierPath { get; private set; }

    public bool HasDossierMember => DossierMember is not null;

    public bool IsDossierQuiet => DossierMember is null;

    /// <summary>"OrderService.GetOrderAsync": the member with the type it is in.</summary>
    public string DossierTitle => DossierMember is { } member
        ? _dossierParents.Count > 0 ? $"{_dossierParents[^1]}.{member.Name}" : member.Name
        : "";

    /// <summary>"method · in Shop.Web.Services.OrderService · line 42".</summary>
    public string DossierSubtitle => DossierMember is { } member
        ? string.Create(CultureInfo.InvariantCulture, $"{OutlineKinds.Label(member.Kind)} · {(DossierPath is { } path ? path[(path.LastIndexOf('/') + 1)..] : "")}:{member.Line}{(member.Changed ? " · changed" : "")}")
        : "";

    private IReadOnlyList<string> _dossierParents = [];

    /// <summary>Kept on its member while the caret moves on (P).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PinLabel))]
    public partial bool IsDossierPinned { get; set; }

    public string PinLabel => IsDossierPinned ? "Pinned" : "Pin";

    /// <summary>P: keeps the Dossier on this member, or lets it follow the caret again.</summary>
    [RelayCommand]
    public void ToggleDossierPin()
    {
        if (!IsDossierPinned && DossierMember is null)
        {
            Toast = "Put the caret in a member to pin the Dossier to it.";
            return;
        }

        IsDossierPinned = !IsDossierPinned;
        if (!IsDossierPinned)
        {
            UpdateDossier();
        }
    }

    partial void OnCurrentMemberChanged(OutlineItem? value) => UpdateDossier();

    /// <summary>Follows the caret's member (unless pinned): a new member starts its caller search.</summary>
    private void UpdateDossier()
    {
        // Pinned, or a comment being written here: the Dossier stays on its member while the caret moves on.
        if ((IsDossierPinned || DossierComposer is not null) && DossierMember is not null)
        {
            RefreshDossierDrafts();
            return;
        }

        string? path = ShownPath;
        OutlineItem? member = CurrentMember;
        if (path is null || member is null || OutlineSide == CodeSide.Base || !DossierAnalysis.Follows(path, member.Kind))
        {
            if (DossierMember is not null)
            {
                ClearDossier();
            }

            return;
        }

        if (DossierPath == path && DossierMember is { } shown && shown.Line == member.Line && shown.Column == member.Column && shown.Name == member.Name)
        {
            RefreshDossierSignature();
            return;
        }

        DossierPath = path;
        _dossierParents = OutlineItems() is { } items ? DossierAnalysis.Parents(items, member) : [];
        DossierMember = member;
        _dossierUsages = null;
        DossierCallers.Clear();
        DossierFinding = null;
        RefreshDossierSignature();
        RefreshDossierDrafts();
        _ = LoadDossierCallersAsync(path, member);
    }

    private void ClearDossier()
    {
        _callersLoad?.Cancel();
        DossierPath = null;
        _dossierParents = [];
        DossierMember = null;
        _dossierUsages = null;
        DossierCallers.Clear();
        DossierCallersStatus = "";
        DossierFinding = null;
        DossierSignature = SignatureState.Unknown;
        DossierBaseSignature = "";
        DossierHeadSignature = "";
        IsDossierPinned = false;
        RefreshDossierDrafts();
    }

    // The signature --------------------------------------------------------------------------------------

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DossierSignatureLabel), nameof(DossierSignatureChanged), nameof(DossierShowsBaseSignature))]
    public partial SignatureState DossierSignature { get; private set; }

    [ObservableProperty]
    public partial string DossierBaseSignature { get; private set; } = "";

    [ObservableProperty]
    public partial string DossierHeadSignature { get; private set; } = "";

    public bool DossierSignatureChanged => DossierSignature == SignatureState.Changed;

    public bool DossierShowsBaseSignature => DossierSignature == SignatureState.Changed;

    /// <summary>The signature section's note, in words.</summary>
    public string DossierSignatureLabel => DossierSignature switch
    {
        SignatureState.Changed => "changed · base → head",
        SignatureState.Unchanged => "unchanged",
        SignatureState.New => "new here, or renamed",
        _ => "base not loaded",
    };

    /// <summary>Compares the member with the base once both outlines are here (the base arrives after the head).</summary>
    private void RefreshDossierSignature()
    {
        if (DossierMember is not { } member || DossierPath is not { } path || CurrentSymbols.Path != path
            || CurrentSymbols.Head is not { Status: SymbolStatus.Ready } head)
        {
            return;
        }

        bool isAdded = Files.FirstOrDefault(f => f.Path == path)?.Model.Kind == FileChangeKind.Added;
        RepeatedField<OutlineItem>? baseOutline = isAdded ? [] : CurrentSymbols.Base is { Status: SymbolStatus.Ready } @base ? @base.Outline : null;
        (SignatureState state, string? baseDetail) = DossierAnalysis.CompareSignature(member, head.Outline, baseOutline);
        DossierHeadSignature = member.Detail.Length > 0 ? member.Detail : member.Name;
        DossierBaseSignature = baseDetail ?? "";
        DossierSignature = state;
        ReassessDossier();
    }

    // Callers ------------------------------------------------------------------------------------------------

    public ObservableCollection<DossierCallerViewModel> DossierCallers { get; } = [];

    /// <summary>"Looking for callers…", "Nothing in the code calls it directly.", or why there is no answer. Empty with callers.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasDossierCallersStatus))]
    public partial string DossierCallersStatus { get; private set; } = "";

    public bool HasDossierCallersStatus => DossierCallersStatus.Length > 0;

    public bool DossierShowsCallers => DossierMember is { } member && DossierAnalysis.HasCallers(member.Kind);

    /// <summary>"5 · 3 in this PR".</summary>
    public string DossierCallersHeading => DossierCallers.Count == 0
        ? ""
        : string.Create(CultureInfo.InvariantCulture, $"{DossierCallers.Count} · {DossierCallers.Count(c => c.State != CallerState.Outside)} in this PR");

    /// <summary>The finding the Dossier leads with, or null.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasDossierFinding))]
    public partial DossierFinding? DossierFinding { get; private set; }

    public bool HasDossierFinding => DossierFinding is not null;

    private static string CallerKey(string path, OutlineItem member) =>
        string.Create(CultureInfo.InvariantCulture, $"{path}|{member.Line}|{member.Column}|{member.Detail}");

    /// <summary>
    /// The engine's Callers search on the member's name (Roslyn's, which includes calls made through an interface the
    /// member implements, as with dependency injection). Applied once done; cached per member.
    /// </summary>
    private async Task LoadDossierCallersAsync(string path, OutlineItem member)
    {
#pragma warning disable CA1849 // Cancel (not CancelAsync) on purpose: the cancellation callbacks run now, on this thread, before the next load starts.
        _callersLoad?.Cancel();
#pragma warning restore CA1849
        if (!DossierAnalysis.HasCallers(member.Kind))
        {
            DossierCallersStatus = "";
            ReassessDossier();
            return;
        }

        string key = CallerKey(path, member);
        if (_callerCache.TryGetValue(key, out IReadOnlyList<SymbolUsage>? cached))
        {
            ApplyDossierCallers(cached);
            return;
        }

        CancellationTokenSource load = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        _callersLoad = load;
        CancellationToken token = load.Token;
        DossierCallersStatus = "Looking for callers…";
        List<SymbolUsage> calls = new();
        string? problem;
        try
        {
            // The caret passes through members on its way somewhere: only ask about one it rests in.
            await Task.Delay(150, token).ConfigureAwait(true);
            (List<SymbolUsage> found, problem) = await SearchUsagesAsync(path, member.Line, member.Column, UsageSearch.Callers, token).ConfigureAwait(true);
            calls.AddRange(found);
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
            problem = $"Couldn't ask the engine: {ex.Status.Detail}";
        }
        catch (EngineUnavailableException ex)
        {
            problem = ex.Message;
        }

        if (token.IsCancellationRequested || DossierPath != path || DossierMember != member)
        {
            return;
        }

        if (problem is not null)
        {
            _dossierUsages = null;
            DossierCallers.Clear();
            DossierCallersStatus = $"Callers not known: {problem}";
            OnPropertyChanged(nameof(DossierCallersHeading));
            ReassessDossier();
            return;
        }

        // One row per call site.
        List<SymbolUsage> distinct = calls
            .Where(u => !u.InMetadata && u.Kind != UsageKind.Definition && u.Location is { Path.Length: > 0 })
            .DistinctBy(u => (u.Location.Path, u.Location.Line, u.Location.Column))
            .ToList();
        _callerCache[key] = distinct;
        ApplyDossierCallers(distinct);
    }

    /// <summary>One usage search run to the end: its usages, or why there are none.</summary>
    private async Task<(List<SymbolUsage> Usages, string? Problem)> SearchUsagesAsync(string path, int line, int column, UsageSearch search, CancellationToken token)
    {
        List<SymbolUsage> found = new();
        FindUsagesRequest request = new() { PullRequest = Ref, Path = path, Side = CodeSide.Head, Line = line, Column = column, Search = search };
        await foreach (UsagesUpdate update in _source.FindUsagesAsync(request, token).ConfigureAwait(true))
        {
            if (update.Status != SymbolStatus.Ready)
            {
                return (found, update.StatusMessage.Length > 0 ? update.StatusMessage : "Symbols aren't available for this review.");
            }

            found.AddRange(update.Usages);
            if (update.Done && update.FinalUsages.Count > 0)
            {
                found = [.. update.FinalUsages];
            }
        }

        return (found, null);
    }

    private void ApplyDossierCallers(IReadOnlyList<SymbolUsage> calls)
    {
        _dossierUsages = calls;
        RebuildDossierCallers();
        DossierCallersStatus = calls.Count == 0 ? "Nothing in the code calls it directly." : "";
        ReassessDossier();
    }

    /// <summary>The rows, the ones to look at first: outside the PR, then not changed, then changed; by file and line.</summary>
    private void RebuildDossierCallers()
    {
        DossierCallers.Clear();
        if (_dossierUsages is not { } calls)
        {
            OnPropertyChanged(nameof(DossierCallersHeading));
            return;
        }

        List<SliceViewModel> order = Slices.SliceOrder();
        bool changed = DossierSignature == SignatureState.Changed;
        int number = 0;
        foreach (SymbolUsage usage in calls
                     .OrderBy(u => DossierAnalysis.StateOf(u.Location) switch { CallerState.Outside => 0, CallerState.Unchanged => 1, _ => 2 })
                     .ThenBy(u => u.Location.Path, StringComparer.Ordinal)
                     .ThenBy(u => u.Location.Line))
        {
            int slice = order.FindIndex(s => s.Files.Any(f => f.Path == usage.Location.Path));
            string sliceLabel = slice < 0 ? "" : string.Create(CultureInfo.InvariantCulture, $"slice {slice + 1}");
            DossierCallers.Add(new DossierCallerViewModel(usage, sliceLabel, changed, OpenCallerAsync) { Number = ++number });
        }

        RefreshDossierRead();
        OnPropertyChanged(nameof(DossierCallersHeading));
    }

    public bool HasDossierCallers => DossierCallers.Count > 0;

    /// <summary>"1", "1–4", "1–9": the digit keys that peek at a caller.</summary>
    public string DossierPeekKeysLabel => Math.Min(DossierCallers.Count, 9) switch
    {
        <= 1 => "1",
        var n => string.Create(CultureInfo.InvariantCulture, $"1–{n}"),
    };

    /// <summary>Each caller in the PR is read once its file is marked reviewed in a slice or ticked Viewed.</summary>
    private void RefreshDossierRead()
    {
        if (DossierCallers.Count == 0)
        {
            return;
        }

        HashSet<string> marked = Slices.SliceOrder().SelectMany(s => s.Files).Where(f => f.IsMarked).Select(f => f.Path).ToHashSet(StringComparer.Ordinal);
        HashSet<string> viewed = Files.Where(f => f.IsViewed).Select(f => f.Path).ToHashSet(StringComparer.Ordinal);
        foreach (DossierCallerViewModel caller in DossierCallers)
        {
            caller.IsRead = caller.State == CallerState.Outside ? null : marked.Contains(caller.Location.Path) || viewed.Contains(caller.Location.Path);
        }
    }

    /// <summary>1 to 9: peeks at that caller in a card under the caret's line; Enter goes there, Esc closes it.</summary>
    public async Task<bool> PeekCallerAsync(int number)
    {
        if (!IsDossierTab || !IsRightPaneOpen || number < 1 || number > DossierCallers.Count)
        {
            return false;
        }

        SymbolLocation target = DossierCallers[number - 1].Location;
        if (CodePositionProvider?.Invoke(false) is not { } at)
        {
            return await OpenCallerAsync(target).ConfigureAwait(true);
        }

        return await PeekAtAsync(target, at, 0).ConfigureAwait(true);
    }

    private Task<bool> OpenCallerAsync(SymbolLocation location) =>
        NavigateToAsync(location, DossierMember is { } member ? $"Calls {member.Name}." : null);

    /// <summary>The finding from what is known now; a Check is remembered for the Review tab's open checks.</summary>
    private void ReassessDossier()
    {
        if (DossierMember is not { } member || DossierPath is not { } path)
        {
            DossierFinding = null;
            return;
        }

        // Rows carry the signature's state (their warning colour), which can arrive after the callers.
        if (_dossierUsages is not null && DossierCallers.Any(c => c.NeedsLook != (DossierSignature == SignatureState.Changed && c.State != CallerState.Changed)))
        {
            RebuildDossierCallers();
        }

        List<CallerState>? states = _dossierUsages?.Select(u => DossierAnalysis.StateOf(u.Location)).ToList();
        DossierFinding = DossierAnalysis.HasCallers(member.Kind) ? DossierAnalysis.Assess(DossierSignature, states) : null;
        string key = CallerKey(path, member);
        if (DossierFinding is { IsCheck: true } && states is not null)
        {
            _memberChecks[key] = new MemberCheck(path, member.Line, member.EndLine, member.Column, DossierTitle, states.Count(s => s != CallerState.Changed));
        }
        else
        {
            _memberChecks.Remove(key);
        }

        RefreshReviewPane();
    }

    // Comments on the member ------------------------------------------------------------------------

    /// <summary>Your pending comments inside the member's lines.</summary>
    public ObservableCollection<PendingCommentViewModel> DossierDrafts { get; } = [];

    public bool HasDossierDrafts => DossierDrafts.Count > 0;

    /// <summary>The composer open in the Dossier (from a finding, or "Comment on this member"), or null.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasDossierComposer))]
    public partial CommentDraftViewModel? DossierComposer { get; private set; }

    public bool HasDossierComposer => DossierComposer is not null;

    /// <summary>Asks the view to put the keyboard in the Dossier's composer.</summary>
    public event EventHandler? DossierComposerOpened;

    private void RefreshDossierDrafts()
    {
        List<PendingCommentViewModel> inMember = DossierMember is { } member && DossierPath is { } path
            ? PendingComments.Where(c => c.Path == path && c.Side == LineSide.Right && c.Line >= member.Line && c.Line <= member.EndLine).ToList()
            : [];
        foreach (PendingCommentViewModel comment in PendingComments)
        {
            comment.IsAtCaret = inMember.Contains(comment);
        }

        if (!inMember.SequenceEqual(DossierDrafts))
        {
            DossierDrafts.Clear();
            foreach (PendingCommentViewModel comment in inMember)
            {
                DossierDrafts.Add(comment);
            }

            OnPropertyChanged(nameof(HasDossierDrafts));
        }
    }

    /// <summary>
    /// Opens a composer in the Dossier on the member's declaration (or its first line the diff shows), filled with the
    /// finding's evidence when there is one. It adds to the review like any line comment (Ctrl+Enter).
    /// </summary>
    [RelayCommand]
    public void StartDossierComment()
    {
        if (DossierMember is not { } member || DossierPath is not { } path)
        {
            return;
        }

        if (IsSourceView || SelectedFile?.Path != path || CurrentDiff is not { } diff || !ScopeEndsAtHead)
        {
            Toast = IsSourceView
                ? "This file isn't part of the change, so there's nothing to comment on here."
                : "Comments attach to the latest commit: show all changes or a range ending at the head first.";
            return;
        }

        int line = Enumerable.Range(member.Line, Math.Max(1, member.EndLine - member.Line + 1)).FirstOrDefault(l => diff.Contains(LineSide.Right, l));
        if (line == 0)
        {
            Toast = "None of this member's lines are in the diff, so GitHub can't attach a comment to it.";
            return;
        }

        CommentDraftViewModel? draft = Drafts.FirstOrDefault(d => d.Path == path && d.Side == LineSide.Right && d.Line == line);
        if (draft is null)
        {
            draft = new CommentDraftViewModel(string.Create(CultureInfo.InvariantCulture, $"draft:{++_draftIds}"), path, LineSide.Right, line, null, LinesText(path, line, line))
            {
                IsInPane = true,
            };
            Drafts.Add(draft);
        }

        if (draft.Body.Length == 0 && DossierFinding is { IsCheck: true })
        {
            draft.Body = DossierAnalysis.CommentFor(member.Name, DossierHeadSignature, DossierCallers);
        }

        if (!draft.IsInPane)
        {
            draft.IsInPane = true;
            RebuildCurrentDiff();
        }

        DossierComposer = draft;
        DossierComposerOpened?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Ctrl+Enter in the Dossier's composer.</summary>
    [RelayCommand]
    public Task AddDossierCommentAsync() => AddDraftToReviewAsync(DossierComposer);

    /// <summary>Esc in the Dossier's composer.</summary>
    [RelayCommand]
    public void CancelDossierComment() => CancelDraft(DossierComposer);

    private void OnDraftsChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (DossierComposer is { } composer && !Drafts.Contains(composer))
        {
            // Added or cancelled: the Dossier stays on the member (adding rebuilds the diff, which moves nothing the
            // reader did) and follows the caret again from its next move.
            DossierComposer = null;
            RefreshDossierDrafts();
        }
    }

    private void InitialiseDossier()
    {
        PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(ViewedSummary))
            {
                RefreshDossierRead();
            }
        };
        Drafts.CollectionChanged += OnDraftsChanged;
        DossierCallers.CollectionChanged += (_, _) =>
        {
            OnPropertyChanged(nameof(DossierCallersHeading));
            OnPropertyChanged(nameof(HasDossierCallers));
            OnPropertyChanged(nameof(DossierPeekKeysLabel));
        };
    }

    private void ResetDossier()
    {
        _callerCache.Clear();
        _memberChecks.Clear();
        ClearDossier();
    }
}
