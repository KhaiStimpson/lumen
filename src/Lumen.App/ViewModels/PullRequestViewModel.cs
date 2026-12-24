using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Grpc.Core;
using Lumen.App.Diff;
using Lumen.App.Services;
using Lumen.Contracts;

namespace Lumen.App.ViewModels;

/// <summary>
/// One open review: a GitHub pull request or a local branch. Its files and diff, folds, threads and the pending review;
/// slices, flags and marks are <see cref="Slices"/>, Feedback is <see cref="Feedback"/>, the Dossier is <see cref="Dossier"/>, find in file is <see cref="Find"/>.
/// </summary>
public sealed partial class PullRequestViewModel : ObservableObject, IAsyncDisposable
{
    private readonly TimeProvider _time;
    private readonly IReviewSource _source;
    private readonly CancellationTokenSource _lifetime = new();

    // Keyed by scope, whitespace mode and path (see DiffKey).
    private readonly Dictionary<string, FileDiff> _diffCache = new(StringComparer.Ordinal);

    // Head-side file text for the full-file view; null when the file has none (deleted) or couldn't be loaded.
    private readonly Dictionary<string, string?> _headCache = new(StringComparer.Ordinal);
    private readonly Dictionary<string, FileTreeNode> _nodes = new(StringComparer.Ordinal);
    private readonly WatchPullRequestRequest _watchRequest;
    private Task? _watch;
    private int _diffVersion;

    public PullRequestViewModel(IReviewSource source, PullRequestRef pullRequest, TimeProvider? time = null)
        : this(source, new WatchPullRequestRequest { PullRequest = pullRequest }, time)
    {
    }

    /// <summary>Opens what <paramref name="request"/> names: a pull request, or a local branch (<c>request.Local</c>).</summary>
    public PullRequestViewModel(IReviewSource source, WatchPullRequestRequest request, TimeProvider? time = null)
    {
        _time = time ?? TimeProvider.System;
        _source = source;
        Feedback = new FeedbackViewModel(this, source, _lifetime.Token);
        _watchRequest = request.Clone();
        _watchRequest.Refresh = false;
        Ref = request.PullRequest ?? new PullRequestRef { Owner = "local", Name = LocalName(request.Local) };
        Local = request.Local;
        Title = Local is null ? $"{Ref.Owner}/{Ref.Name} #{Ref.Number}" : LocalName(Local);
        Status = "Connecting…";
        History.Changed += OnHistoryChanged;
        Slices = new SlicesViewModel(this, source, _lifetime.Token);
        Slices.PropertyChanged += OnSlicesPropertyChanged;
        InitialiseReferences();
        TreeRows.RowsShown += (_, _) =>
        {
            // A folder closed over the file being read took the selection with it: its row is selected again.
            if (SelectedNode is null)
            {
                SelectShownNode();
            }
        };
        Dossier = new DossierViewModel(this, source, _lifetime.Token);
    }

    /// <summary>The right pane's Dossier: the member at the caret, its callers and comments on it.</summary>
    public DossierViewModel Dossier { get; }

    /// <summary>The pull request's second mode: its review comments as a queue, and Since review.</summary>
    public FeedbackViewModel Feedback { get; }

    /// <summary>Feature slices, red flags, reviewed marks and since-my-last-look.</summary>
    public SlicesViewModel Slices { get; }

    private void OnSlicesPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(SlicesViewModel.HasSlices))
        {
            OnPropertyChanged(nameof(ShowsFileTree));
        }
    }

    private static string LocalName(LocalBranchRef? local) =>
        local is null ? "" : $"{(local.WorkingTree ? "working tree" : local.HeadRef)} vs {local.BaseRef}";

    /// <summary>The pull request, or for a local branch the synthetic ref the engine gives the session (owner "local").</summary>
    public PullRequestRef Ref { get; private set; }

    /// <summary>Set when reviewing a local branch: posting controls are hidden and nothing goes to GitHub.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsLocal), nameof(CanPost), nameof(NumberLabel), nameof(RepositoryLabel), nameof(IsDossierTab), nameof(IsReviewTab))]
    public partial LocalBranchRef? Local { get; private set; }

    partial void OnLocalChanged(LocalBranchRef? value) => Feedback.Raise(nameof(FeedbackViewModel.HasFeedbackMode));

    public bool IsLocal => Local is not null;

    /// <summary>Comments, reviews and Viewed ticks only exist for pull requests.</summary>
    public bool CanPost => !IsLocal;

    public string NumberLabel => IsLocal ? "Local" : $"#{Ref.Number}";

    public string RepositoryLabel => IsLocal ? Local!.ClonePath : $"{Ref.Owner} / {Ref.Name}";

    /// <summary>"Pull request" or "Local branch", over the details in the file list.</summary>
    public string ReviewKindLabel => IsLocal ? "Local branch" : "Pull request";

    [ObservableProperty]
    public partial string Title { get; set; }

    [ObservableProperty]
    public partial string Author { get; set; } = "";

    [ObservableProperty]
    public partial string StateLabel { get; set; } = "";

    [ObservableProperty]
    public partial string Url { get; set; } = "";

    [ObservableProperty]
    public partial string BranchLabel { get; set; } = "";

    [ObservableProperty]
    public partial int Additions { get; set; }

    [ObservableProperty]
    public partial int Deletions { get; set; }

    [ObservableProperty]
    public partial string Status { get; set; }

    private string _completeStatus = "";

    [ObservableProperty]
    public partial bool IsLoading { get; set; } = true;

    [ObservableProperty]
    public partial bool IsAnalysing { get; set; } = true;

    [ObservableProperty]
    public partial string? Error { get; set; }

    [ObservableProperty]
    public partial bool IsAuthenticationError { get; set; }

    [ObservableProperty]
    public partial string ViewerLogin { get; set; } = "";

    public bool ViewerIsAuthor => ViewerLogin.Length > 0 && string.Equals(ViewerLogin, Author, StringComparison.OrdinalIgnoreCase);

    /// <summary>The head commit (or, for a working tree, the snapshot tree) the review shows.</summary>
    public string HeadSha => _headSha;

    /// <summary>What folds, per hunk; null until the engine sends it (or when it could not compute it).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasTriage), nameof(ChangedLines), nameof(OpenLines), nameof(BoilerplateLines), nameof(MechanicalLines),
        nameof(ShrinkLabel))]
    public partial TriageReady? Triage { get; set; }

    public bool HasTriage => Triage is not null;

    public int ChangedLines => Triage?.Summary?.TotalLines ?? Additions + Deletions;

    /// <summary>Lines left open by default: what there is to read.</summary>
    public int OpenLines => Triage?.Summary?.OpenLines ?? 0;

    public int BoilerplateLines => Triage?.Summary?.BoilerplateLines ?? 0;

    public int MechanicalLines => Triage?.Summary?.MechanicalLines ?? 0;

    /// <summary>"1,180 lines to read of 4,212 changed".</summary>
    public string ShrinkLabel => Triage is null
        ? string.Create(CultureInfo.InvariantCulture, $"{ChangedLines:N0} changed")
        : string.Create(CultureInfo.InvariantCulture, $"{OpenLines:N0} lines to read of {ChangedLines:N0} changed");

    /// <summary>Folds the reviewer opened; everything else proven or summarised stays behind its one-line reason.</summary>
    private readonly HashSet<string> _expandedFolds = new(StringComparer.Ordinal);

    /// <summary>Folds opened at least once this session, for "Mark reviewed" ("2 folds not opened").</summary>
    private readonly HashSet<string> _openedFolds = new(StringComparer.Ordinal);

    public bool IsFoldOpened(string foldId) => _openedFolds.Contains(foldId);

    public void ToggleFold(string foldId)
    {
        if (!_expandedFolds.Remove(foldId))
        {
            _expandedFolds.Add(foldId);
            _openedFolds.Add(foldId);
        }

        RebuildCurrentDiff();
        Slices.UpdateMarkReviewed();
    }

    /// <summary>Opens every fold in the files given (the "open all folds in slice" key).</summary>
    public void OpenFolds(IEnumerable<string> paths)
    {
        HashSet<string> set = paths.ToHashSet(StringComparer.Ordinal);
        foreach (HunkTriage hunk in Triage?.Hunks.Where(h => set.Contains(h.Path) && DiffFolds.Folds(h)) ?? [])
        {
            string id = DiffFolds.IdFor(hunk);
            _expandedFolds.Add(id);
            _openedFolds.Add(id);
        }

        RebuildCurrentDiff();
        Slices.UpdateMarkReviewed();
    }

    /// <summary>Open every fold in the current slice's files (Shift+O).</summary>
    [RelayCommand]
    public void OpenSliceFolds()
    {
        IEnumerable<string> paths = Slices.CurrentSlice is { } slice ? slice.Files.Select(f => f.Path) : SelectedFile is { } file ? [file.Path] : [];
        OpenFolds(paths);
    }

    /// <summary>Open the current file's folds, or close them if all are open (O).</summary>
    [RelayCommand]
    public void ToggleFileFolds()
    {
        if (SelectedFile is not { } file || Triage is null)
        {
            return;
        }

        List<string> ids = Triage.Hunks.Where(h => h.Path == file.Path && DiffFolds.Folds(h)).Select(DiffFolds.IdFor).ToList();
        if (ids.Count == 0)
        {
            return;
        }

        if (ids.All(_expandedFolds.Contains))
        {
            ids.ForEach(id => _expandedFolds.Remove(id));
        }
        else
        {
            foreach (string id in ids)
            {
                _expandedFolds.Add(id);
                _openedFolds.Add(id);
            }
        }

        RebuildCurrentDiff();
        Slices.UpdateMarkReviewed();
    }


    public FoldBadgeViewModel? ResolveFold(string cardId)
    {
        string id = cardId.StartsWith(Diff.DiffFold.CardPrefix, StringComparison.Ordinal) ? cardId[Diff.DiffFold.CardPrefix.Length..] : cardId;
        if (Triage?.Hunks.FirstOrDefault(h => DiffFolds.IdFor(h) == id) is not { } hunk)
        {
            return null;
        }

        TriageGroup? group = hunk.GroupId.Length == 0 ? null : Triage.Groups.FirstOrDefault(g => g.Id == hunk.GroupId);
        List<HunkTriage> members = group is null ? [] : Triage.Hunks.Where(h => h.GroupId == group.Id).ToList();
        int index = members.FindIndex(m => DiffFolds.IdFor(m) == id);
        return new FoldBadgeViewModel(this, id, hunk, _expandedFolds.Contains(id), group, members, Math.Max(0, index));
    }

    /// <summary>Opens another hunk of the same group, so a rename or move can be followed across files.</summary>
    public async Task GoToGroupMemberAsync(IReadOnlyList<HunkTriage> members, int index)
    {
        if (index < 0 || index >= members.Count)
        {
            return;
        }

        HunkTriage hunk = members[index];
        if (Files.FirstOrDefault(f => f.Path == hunk.Path) is { } file && SelectedFile?.Path != hunk.Path)
        {
            await SelectFileAsync(file).ConfigureAwait(true);
        }

        int start = hunk.NewStart > 0 ? hunk.NewStart : hunk.OldStart;
        int end = hunk.NewEnd > 0 ? hunk.NewEnd : hunk.OldEnd;
        FocusLines(start, end, hunk.NewStart == 0);
    }

    /// <summary>Asks the view to scroll to a line (head side unless the flag says old).</summary>
    public event EventHandler<(int Line, bool OldSide)>? LineFocusRequested;

    /// <summary>Highlights lines <paramref name="start"/> to <paramref name="end"/> and scrolls to the first.</summary>
    internal void FocusLines(int start, int end, bool oldSide)
    {
        FocusRange = (start, end);
        LineFocusRequested?.Invoke(this, (start, oldSide));
    }

    partial void OnTriageChanged(TriageReady? value)
    {
        RebuildCurrentDiff();
        foreach (FileEntryViewModel file in Files)
        {
            file.FoldLines = value?.Files.FirstOrDefault(f => f.Path == file.Path)?.FoldLines;
        }

        OnPropertyChanged(nameof(GeneratedSummary));
        Slices.RecountSlices();
    }

    public ObservableCollection<FileEntryViewModel> Files { get; } = [];

    /// <summary>The changed files under their folders; the view shows <see cref="TreeRows"/>.</summary>
    public IReadOnlyList<FileTreeNode> Tree { get; private set; } = [];

    /// <summary>The tree's rows: what is in an open folder.</summary>
    public FileTreeRows TreeRows { get; } = [];

    public ObservableCollection<FileEntryViewModel> GeneratedFiles { get; } = [];

    [ObservableProperty]
    public partial bool ShowGenerated { get; set; }

    [ObservableProperty]
    public partial string FileFilter { get; set; } = "";

    [ObservableProperty]
    public partial FileEntryViewModel? SelectedFile { get; set; }

    [ObservableProperty]
    public partial FileTreeNode? SelectedNode { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsNewFileDiff), nameof(NewFileLabel))]
    public partial DiffDocument? CurrentDiff { get; set; }

    /// <summary>The diff is a new file, every line added: the code shows untinted under a "New file" note.</summary>
    public bool IsNewFileDiff => CurrentDiff?.IsAllAdded == true;

    /// <summary>"New file · 84 lines, all added, so they are not tinted".</summary>
    public string NewFileLabel => CurrentDiff is { } diff
        ? string.Create(CultureInfo.InvariantCulture, $"{diff.Additions:N0} lines, all added, so they are not tinted")
        : "";

    [ObservableProperty]
    public partial bool IsDiffLoading { get; set; }

    /// <summary>Show the whole file with the changes in place, instead of only the hunks.</summary>
    [ObservableProperty]
    public partial bool ShowFullFile { get; set; }

    [ObservableProperty]
    public partial IReadOnlyList<GutterMarker> Markers { get; set; } = [];

    [ObservableProperty]
    public partial (int Start, int End)? FocusRange { get; set; }

    /// <summary>Nav rail count: viewed / total files.</summary>
    public string ViewedCount => string.Create(CultureInfo.InvariantCulture, $"{Files.Count(f => f.IsViewed)} / {Files.Count}");

    public string ViewedSummary => string.Create(CultureInfo.InvariantCulture, $"{Files.Count(f => f.IsViewed)} / {Files.Count} viewed");

    public string GeneratedSummary => GeneratedFiles.Count == 0
        ? ""
        : GeneratedFiles.All(f => f.FoldLines is not null)
            ? string.Create(CultureInfo.InvariantCulture, $"{GeneratedFiles.Count} generated files · {GeneratedFiles.Sum(f => f.FoldLines!.Mechanical):N0} lines")
            : string.Create(CultureInfo.InvariantCulture, $"{GeneratedFiles.Count} generated files · +{GeneratedFiles.Sum(f => f.Model.Additions)}");

    [ObservableProperty]
    public partial string? Toast { get; set; }

    public void Start() => _watch ??= WatchAsync(refresh: false);

    /// <summary>A review setting changed since this pull request was analysed; offer Re-analyse, never run it unasked.</summary>
    [ObservableProperty]
    public partial bool NeedsReanalysis { get; set; }

    public string ReanalyseLabel => IsLocal ? "Re-analyse" : $"Re-analyse {NumberLabel}";

    [RelayCommand]
    private Task ReanalyseAsync()
    {
        NeedsReanalysis = false;
        return RefreshAsync();
    }

    [RelayCommand]
    private async Task RefreshAsync()
    {
        await _watchCts.CancelAsync().ConfigureAwait(true);
        if (_watch is not null)
        {
            try
            {
                await _watch.ConfigureAwait(true);
            }
            catch (OperationCanceledException)
            {
                // The old watch was cancelled on purpose.
            }
        }

        _watch = null;
        ResetForReload();
        _watch = WatchAsync(refresh: true);
    }

    private CancellationTokenSource _watchCts = new();

    private void ResetForReload()
    {
        _watchCts.Dispose();
        _watchCts = new CancellationTokenSource();
        ++_diffVersion;
        _diffCache.Clear();
        _headCache.Clear();
        _expandedFolds.Clear();
        Triage = null;
        Files.Clear();
        GeneratedFiles.Clear();
        SetTree([]);
        SelectedFile = null;
        SelectedNode = null;
        CurrentDiff = null;
        Markers = [];
        FocusRange = null;
        IsDiffLoading = false;
        IsAnalysing = true;
        IsLoading = true;
        IsAuthenticationError = false;
        _completeStatus = "";
        OnPropertyChanged(nameof(ViewedSummary));
        OnPropertyChanged(nameof(ViewedCount));
        OnPropertyChanged(nameof(GeneratedSummary));
        Error = null;
        NewHeadLabel = null;
        ++_scopeVersion;
        Scope = null;
        ScopeFiles.Clear();
        Timeline.Clear();
        Checks.Clear();
        ResetReviewClientState();
        Slices.Reset();
        _openedFolds.Clear();
        Feedback.Reset();
        ResetNavigation();
        ResetSymbols();
    }

    private async Task WatchAsync(bool refresh)
    {
        using CancellationTokenSource linked = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token, _watchCts.Token);
        CancellationToken token = linked.Token;
        WatchPullRequestRequest request = _watchRequest.Clone();
        request.Refresh = refresh;
        try
        {
            await foreach (PullRequestEvent evt in _source.WatchAsync(request, token).ConfigureAwait(true))
            {
                await ApplyAsync(evt).ConfigureAwait(true);
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (RpcException ex) when (ex.StatusCode == StatusCode.Cancelled && token.IsCancellationRequested)
        {
            // gRPC reports our own cancellation (Re-analyse, Retry, closing the PR) this way, not as OperationCanceledException.
        }
        catch (RpcException ex)
        {
            Fail(ex.Status.Detail, isAuthentication: false);
        }
        catch (EngineUnavailableException ex)
        {
            Fail(ex.Message, isAuthentication: false);
        }
    }

    private void Fail(string message, bool isAuthentication)
    {
        Slices.StopSlicing();
        Error = message;
        IsAuthenticationError = isAuthentication;
        IsAnalysing = false;
        IsLoading = false;
        Status = "Stopped";
    }

    internal async Task ApplyAsync(PullRequestEvent evt)
    {
        switch (evt.EventCase)
        {
            case PullRequestEvent.EventOneofCase.Progress when evt.Progress.Stage == SymbolsStage:
                // Symbols load beside the review; their progress has its own place in the status line.
                OnSymbolsProgress(evt.Progress.Message);
                break;

            case PullRequestEvent.EventOneofCase.SymbolsReady:
                ApplySymbolsReady(evt.SymbolsReady);
                break;

            case PullRequestEvent.EventOneofCase.Progress:
                Status = evt.Progress.Message;
                if (evt.Progress.Stage == SlicesViewModel.SlicesStage)
                {
                    Slices.OnSlicingProgress(evt.Progress.Message);
                }

                break;

            case PullRequestEvent.EventOneofCase.Snapshot:
                await ApplySnapshotAsync(evt.Snapshot).ConfigureAwait(true);
                break;

            case PullRequestEvent.EventOneofCase.TriageReady:
                Triage = evt.TriageReady;
                break;

            case PullRequestEvent.EventOneofCase.SlicesReady:
                Slices.ApplySlices(evt.SlicesReady);
                break;

            case PullRequestEvent.EventOneofCase.FlagsReady:
                Slices.ApplyFlags(evt.FlagsReady);
                break;

            case PullRequestEvent.EventOneofCase.MarksUpdated:
                Slices.ApplyMarks(evt.MarksUpdated);
                break;

            case PullRequestEvent.EventOneofCase.FileViewed:
                if (Files.FirstOrDefault(f => f.Path == evt.FileViewed.Path) is { } viewedFile)
                {
                    viewedFile.IsViewed = evt.FileViewed.Viewed;
                    OnPropertyChanged(nameof(ViewedSummary));
                    OnPropertyChanged(nameof(ViewedCount));
                }

                break;

            case PullRequestEvent.EventOneofCase.Complete:
                IsAnalysing = false;
                Slices.StopSlicing();
                _completeStatus = string.Create(CultureInfo.InvariantCulture, $"Analysed in {evt.Complete.DurationMs / 1000.0:0.0}s");
                Status = _completeStatus;
                break;

            case PullRequestEvent.EventOneofCase.Failed:
                Fail(evt.Failed.Message, evt.Failed.IsAuthentication);
                break;

            case PullRequestEvent.EventOneofCase.TimelineUpdated:
                ApplyTimeline(evt.TimelineUpdated.Timeline);
                break;

            case PullRequestEvent.EventOneofCase.ChecksUpdated:
                ApplyChecks(evt.ChecksUpdated.Checks);
                break;

            case PullRequestEvent.EventOneofCase.HeadChanged:
                ApplyHeadChanged(evt.HeadChanged);
                break;

            case PullRequestEvent.EventOneofCase.ThreadsUpdated:
                ApplyThreads(evt.ThreadsUpdated.Threads);
                break;

            case PullRequestEvent.EventOneofCase.PendingReviewUpdated:
                ApplyPendingReview(evt.PendingReviewUpdated);
                break;
        }
    }

    private async Task ApplySnapshotAsync(Contracts.PullRequestSnapshot snapshot)
    {
        if (snapshot.PullRequest is { } actual)
        {
            // A local session's synthetic ref comes from the engine; every later request uses it.
            Ref = actual;
        }

        if (snapshot.Local is { } local)
        {
            Local = local;
        }

        Title = snapshot.Title;
        Author = snapshot.Author;
        ViewerLogin = snapshot.ViewerLogin;
        StateLabel = IsLocal ? "Read-only" : snapshot.IsDraft ? "Draft" : CultureInfo.InvariantCulture.TextInfo.ToTitleCase(snapshot.State);
        Url = snapshot.Url;
        BranchLabel = $"{snapshot.HeadRef} → {snapshot.BaseRef}";
        Additions = snapshot.Files.Sum(f => f.Additions);
        Deletions = snapshot.Files.Sum(f => f.Deletions);
        _headSha = snapshot.HeadSha;
        OnPropertyChanged(nameof(HeadSha));
        OnPropertyChanged(nameof(ChangedLines));
        OnPropertyChanged(nameof(ShrinkLabel));
        _snapshotBody = snapshot.Body;
        OnPropertyChanged(nameof(Description));
        OnPropertyChanged(nameof(HasDescription));
        _mergeBaseSha = snapshot.MergeBaseSha.Length > 0 ? snapshot.MergeBaseSha : snapshot.BaseSha;
        OnPropertyChanged(nameof(ViewerIsAuthor));
        OnPropertyChanged(nameof(CanApprove));
        OnPropertyChanged(nameof(ApproveHint));
        Feedback.Raise(nameof(FeedbackViewModel.FeedbackPrimaryLabel));
        Feedback.RefreshFeedback();
        if (!IsLocal)
        {
            _ = LoadDetailsAsync();
        }

        Files.Clear();
        GeneratedFiles.Clear();
        SetTree([]);
        foreach (ChangedFileSummary file in snapshot.Files)
        {
            FileEntryViewModel entry = new(file);
            Files.Add(entry);
            if (entry.IsMechanical)
            {
                GeneratedFiles.Add(entry);
            }
        }

        RebuildTree();
        OnPropertyChanged(nameof(GeneratedSummary));
        OnPropertyChanged(nameof(ViewedSummary));
        OnPropertyChanged(nameof(ViewedCount));
        IsLoading = false;

        FileEntryViewModel? firstReviewable = Tree.SelectMany(n => n.Descendants().Prepend(n)).FirstOrDefault(n => n.File is not null)?.File ?? Files.FirstOrDefault();
        if (SelectedFile is null && firstReviewable is not null)
        {
            await SelectFileAsync(firstReviewable).ConfigureAwait(true);
        }

        await RestoreDraftsAsync().ConfigureAwait(true);
    }

    internal void RebuildTree()
    {
        string filter = FileFilter.Trim();
        IEnumerable<FileEntryViewModel> source = Scope is null ? (IEnumerable<FileEntryViewModel>)Files : ScopeFiles;
        IEnumerable<FileEntryViewModel> visible = source.Where(f => !f.IsMechanical && (filter.Length == 0 || f.Path.Contains(filter, StringComparison.OrdinalIgnoreCase)));
        SetTree(FileTreeNode.Build(visible));
        SelectShownNode();
    }

    private void SetTree(IReadOnlyList<FileTreeNode> tree)
    {
        Tree = tree;
        _nodes.Clear();
        foreach (FileTreeNode node in tree.SelectMany(n => n.Descendants().Prepend(n)).Where(n => n.File is not null))
        {
            _nodes[node.Path] = node;
        }

        TreeRows.Show(tree);
    }

    private void SelectShownNode()
    {
        if (SelectedFile is not null)
        {
            SelectedNode = _nodes.GetValueOrDefault(SelectedFile.Path);
        }
    }

    partial void OnFileFilterChanged(string value) => RebuildTree();

    partial void OnSelectedNodeChanged(FileTreeNode? value)
    {
        if (value?.File is { } file && file != SelectedFile)
        {
            _ = SelectFileAsync(file);
        }
    }

    [RelayCommand]
    public async Task SelectFileAsync(FileEntryViewModel? file)
    {
        if (file is null)
        {
            return;
        }

        // Another file (or leaving a source view) is a jump: Alt+Left comes back to where the reader was.
        bool leaving = SelectedFile?.Path != file.Path || IsSourceView;
        if (leaving)
        {
            RecordJump();
            Peek = null;
            HideHover();
            DefinitionNote = null;
        }

        bool fromSource = IsSourceView;
        Source = null;
        SelectedFile = file;
        SelectedNode = _nodes.GetValueOrDefault(file.Path);
        int version = ++_diffVersion;
        _ = LoadSymbolsAsync(file.Path);
        IsDiffLoading = false;
        if (CurrentDiff?.Path != file.Path || fromSource)
        {
            CurrentDiff = null;
            Markers = [];
            FocusRange = null;
        }

        CancellationTokenSource reload = _watchCts;
        using CancellationTokenSource linked = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token, reload.Token);

        if (!_diffCache.TryGetValue(DiffKey(file.Path), out FileDiff? diff))
        {
            IsDiffLoading = true;
            try
            {
                string key = DiffKey(file.Path);
                diff = await _source.GetFileDiffAsync(DiffRequest(file.Path), linked.Token).ConfigureAwait(true);
                if (linked.IsCancellationRequested)
                {
                    return;
                }

                _diffCache[key] = diff;
            }
            catch (OperationCanceledException) when (linked.IsCancellationRequested)
            {
                return;
            }
            catch (RpcException ex)
            {
                if (!linked.IsCancellationRequested && version == _diffVersion)
                {
                    Toast = $"Couldn't load {file.Name}: {ex.Status.Detail}";
                }

                return;
            }
            finally
            {
                if (version == _diffVersion)
                {
                    IsDiffLoading = false;
                }
            }
        }

        if (ShowFullFile)
        {
            await LoadHeadAsync(file, version).ConfigureAwait(true);
        }

        if (version != _diffVersion)
        {
            return;
        }

        RebuildCurrentDiff();
        Slices.OnFileSelected(file);
    }

    /// <summary>What <see cref="DiffKey"/> stands for: the file's diff in the scope on screen.</summary>
    private GetFileDiffRequest DiffRequest(string path)
    {
        GetFileDiffRequest request = new() { PullRequest = Ref, Path = path, IgnoreWhitespace = IgnoreWhitespace };
        if (Scope is { } scope)
        {
            request.Range = new CommitRange { FromSha = scope.FromSha, ToSha = scope.ToSha };
        }

        return request;
    }

    partial void OnShowFullFileChanged(bool value) => FullFileLoad = ApplyShowFullFileAsync();

    /// <summary>The last full-file toggle's load, so go to line can wait for the full file before revealing.</summary>
    private Task FullFileLoad { get; set; } = Task.CompletedTask;

    private async Task ApplyShowFullFileAsync()
    {
        if (SelectedFile is not { } file)
        {
            return;
        }

        int version = _diffVersion;
        if (ShowFullFile)
        {
            await LoadHeadAsync(file, version).ConfigureAwait(true);
        }

        if (version == _diffVersion)
        {
            RebuildCurrentDiff();
        }
    }

    private async Task LoadHeadAsync(FileEntryViewModel file, int version)
    {
        if (_headCache.ContainsKey(file.Path))
        {
            return;
        }

        IsDiffLoading = true;
        using CancellationTokenSource linked = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token, _watchCts.Token);
        try
        {
            SourceFile source = await _source.GetSourceFileAsync(Ref, file.Path, linked.Token).ConfigureAwait(true);
            if (linked.IsCancellationRequested)
            {
                return;
            }

            _headCache[file.Path] = source.Exists ? source.Text : null;
        }
        catch (OperationCanceledException) when (linked.IsCancellationRequested)
        {
        }
        catch (RpcException ex)
        {
            // Not cached, so the next toggle or visit retries; meanwhile the plain diff stays up.
            if (!linked.IsCancellationRequested && version == _diffVersion)
            {
                Toast = $"Couldn't load the full {file.Name}: {ex.Status.Detail}";
            }
        }
        finally
        {
            if (version == _diffVersion)
            {
                IsDiffLoading = false;
            }
        }
    }

    /// <summary>Flips the file's "Viewed" tick at once and saves it to GitHub; puts it back if GitHub refuses.</summary>
    [RelayCommand]
    public async Task ToggleViewedAsync(FileEntryViewModel? file)
    {
        if (file is null || !CanPost)
        {
            return;
        }

        bool viewed = !file.IsViewed;
        List<FileEntryViewModel> twins = Files.Concat(ScopeFiles).Where(f => f.Path == file.Path).Append(file).Distinct().ToList();
        twins.ForEach(f => f.IsViewed = viewed);
        OnPropertyChanged(nameof(ViewedSummary));
        OnPropertyChanged(nameof(ViewedCount));
        try
        {
            await _source.SetFileViewedAsync(Ref, file.Path, viewed, _lifetime.Token).ConfigureAwait(true);
        }
        catch (RpcException ex) when (!(ex.StatusCode == StatusCode.Cancelled && _lifetime.IsCancellationRequested))
        {
            twins.ForEach(f => f.IsViewed = !viewed);
            OnPropertyChanged(nameof(ViewedSummary));
            OnPropertyChanged(nameof(ViewedCount));
            Toast = $"Couldn't mark {file.Name} as {(viewed ? "viewed" : "not viewed")}: {ex.Status.Detail}";
        }
    }

    private string DiffKey(string path) => $"{Scope?.Key ?? "pr"}|{(IgnoreWhitespace ? "w" : "")}|{path}";

    internal void RebuildCurrentDiff()
    {
        if (SourceDocument() is { } source)
        {
            CurrentDiff = source;
            Markers = [];
            return;
        }

        if (SelectedFile is null || !_diffCache.TryGetValue(DiffKey(SelectedFile.Path), out FileDiff? diff))
        {
            return;
        }

        string path = SelectedFile.Path;
        // The full file is the head's; a range that ends earlier shows its hunks only.
        string? head = ShowFullFile && ScopeEndsAtHead ? _headCache.GetValueOrDefault(path) : null;
        IEnumerable<CardAnchor> anchors = (ScopeEndsAtHead ? CardAnchors(path) : CommitCardAnchors(path)).Concat(PeekAnchors(path)).Concat(LensAnchors(path, diff, head));

        // Triage spans are lines of the whole pull request's diff, so folds apply only when no range is chosen.
        IReadOnlyList<DiffFold>? folds = Scope is null ? DiffFolds.For(Triage, path, _expandedFolds) : null;
        CurrentDiff = DiffDocument.Build(diff, anchors, head, folds);
        UpdateMarkers();
    }

    /// <summary>Everything that sits under a line of this file: red flags, threads and drafts.</summary>
    private IEnumerable<CardAnchor> CardAnchors(string path) =>
        Slices.FlagAnchors(path)
            .Concat(ThreadAnchors(path))
            .Concat(DraftAnchors(path))
            .Concat(OutdatedAnchors(path));

    internal void UpdateMarkers()
    {
        if (SelectedFile is null)
        {
            Markers = [];
            return;
        }

        Markers = !ScopeEndsAtHead ? [] : [.. Slices.FlagMarkers(SelectedFile.Path)];
    }

    /// <summary>The files J/K and N/P step through: the current slice's in reading order, else the tree's order.</summary>
    private List<FileEntryViewModel> NavigableFiles()
    {
        List<FileEntryViewModel> ordered = Slices.SliceFileOrder();
        if (ordered.Count > 0)
        {
            return ordered;
        }

        return [.. Tree.SelectMany(n => n.Descendants().Prepend(n)).Where(n => n.File is not null).Select(n => n.File!)];
    }

    /// <summary>Next file in reading order; on to the next slice after its last file.</summary>
    [RelayCommand]
    public Task NextFileAsync() => StepFileOrSliceAsync(+1);

    [RelayCommand]
    public Task PreviousFileAsync() => StepFileOrSliceAsync(-1);

    private async Task StepFileOrSliceAsync(int direction)
    {
        if (!await StepFileAsync(direction).ConfigureAwait(true))
        {
            await Slices.StepPastSliceAsync(direction).ConfigureAwait(true);
        }
    }

    public string FilePositionLabel
    {
        get
        {
            List<FileEntryViewModel> files = NavigableFiles();
            int index = SelectedFile is null ? -1 : files.FindIndex(f => f.Path == SelectedFile.Path);
            return files.Count == 0 ? "" : string.Create(CultureInfo.InvariantCulture, $"{(index < 0 ? 0 : index + 1)} of {files.Count}");
        }
    }

    partial void OnSelectedFileChanged(FileEntryViewModel? value) => NotifyFilePositionChanged();

    internal void NotifyFilePositionChanged() => OnPropertyChanged(nameof(FilePositionLabel));

    internal void NotifyViewedChanged()
    {
        OnPropertyChanged(nameof(ViewedSummary));
        OnPropertyChanged(nameof(ViewedCount));
    }

    [RelayCommand]
    public void ToggleGenerated() => ShowGenerated = !ShowGenerated;

    private bool _disposed;

    /// <summary>Safe to call twice: leaving for the inbox disposes the review, and so may its owner afterwards.</summary>
    public async ValueTask DisposeAsync()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        Slices.StopClock();
        await _lifetime.CancelAsync().ConfigureAwait(false);
        _lifetime.Dispose();
        _watchCts.Dispose();
        Dossier.Dispose();
        _lensLoad?.Dispose();
        _hoverLoad?.Dispose();
        _symbolsLoad?.Dispose();
    }
}
