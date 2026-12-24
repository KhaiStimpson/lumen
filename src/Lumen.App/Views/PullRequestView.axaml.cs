using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Lumen.App.Diff;
using Lumen.App.Motion;
using Lumen.App.ViewModels;

namespace Lumen.App.Views;

public sealed partial class PullRequestView : UserControl, IDisposable
{
    private PullRequestViewModel? _viewModel;
    private CancellationTokenSource? _navigation;
    private CancellationTokenSource? _toast;

    public PullRequestView()
    {
        InitializeComponent();
        Editor.CardFactory = CreateCard;
        SplitEditor.CardFactory = CreateCard;
        Editor.MarkerClicked += async (_, id) => await OnMarkerClickedAsync(id).ConfigureAwait(true);
        SplitEditor.MarkerClicked += async (_, id) => await OnMarkerClickedAsync(id).ConfigureAwait(true);
        Editor.LineCommentRequested += (_, request) => _viewModel?.StartLineComment(request.Side, request.Line, request.StartLine);
        SplitEditor.LineCommentRequested += (_, request) => _viewModel?.StartLineComment(request.Side, request.Line, request.StartLine);
        Editor.CurrentChangeChanged += (_, index) => _viewModel?.SetCurrentChange(index);
        SplitEditor.Right.CurrentChangeChanged += (_, index) => _viewModel?.SetCurrentChange(index);
        InitialiseNavigation();
        InitialiseReferences();
    }

    /// <summary>Shows the zoom level for a moment whenever it changes.</summary>
    private async void OnCodeAreaSettingsChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(CodeAreaSettings.Zoom) || this.FindControl<Border>("ZoomBadge") is not { } badge)
        {
            return;
        }

        this.FindControl<TextBlock>("ZoomBadgeText")!.Text = $"Zoom {CodeAreaSettings.Current.ZoomLabel}";
        _zoomBadge?.Cancel();
        _zoomBadge = new CancellationTokenSource();
        CancellationToken token = _zoomBadge.Token;
        badge.IsVisible = true;
        try
        {
            await App.Motion.RevealAsync(badge, Motion.MotionPreset.Reveal, token).ConfigureAwait(true);
            await Task.Delay(Services.Timings.ZoomBadgeHold, token).ConfigureAwait(true);
            badge.IsVisible = false;
        }
        catch (OperationCanceledException)
        {
        }
    }

    private CancellationTokenSource? _zoomBadge;

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        CodeAreaSettings.Current.PropertyChanged -= OnCodeAreaSettingsChanged;
    }

    /// <summary>Text selected in the code on screen (one line), for find's pre-fill.</summary>
    public string? CodeSelection => _viewModel?.ShowsSplit == true
        ? SplitEditor.Right.SelectedText ?? SplitEditor.Left.SelectedText
        : Editor.SelectedText;

    /// <summary>The editor on screen that has (or last had) the caret: the base side when it has a selection or focus.</summary>
    public DiffEditor CaretEditor => _viewModel?.ShowsSplit == true && (SplitEditor.Left.IsKeyboardFocusWithin || SplitEditor.Left.SelectedText is not null)
        ? SplitEditor.Left
        : ActiveEditor;

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        CodeAreaSettings.Current.PropertyChanged -= OnCodeAreaSettingsChanged;
        CodeAreaSettings.Current.PropertyChanged += OnCodeAreaSettingsChanged;
        if (this.FindAncestorOfType<Window>()?.DataContext is not MainWindowViewModel shell)
        {
            return;
        }

        if (shell.LeftPaneWidth is { } left)
        {
            Layout.ColumnDefinitions[0].Width = new GridLength(Math.Max(0, left));
        }

        LeftSplitter.DragCompleted -= OnLeftSplitterDragged;
        LeftSplitter.DragCompleted += OnLeftSplitterDragged;
        Dock.Apply();
    }

    private void OnLeftSplitterDragged(object? sender, VectorEventArgs e) =>
        (this.FindAncestorOfType<Window>()?.DataContext as MainWindowViewModel)?.SaveLeftPaneWidth(Layout.ColumnDefinitions[0].ActualWidth);

    /// <summary>The Dossier / Review inspector: docked, or a sheet below 1200px.</summary>
    private InspectorDock? _inspectorDock;

    private InspectorDock Dock => _inspectorDock ??= new InspectorDock(Layout, 4, RightSplitter, RightPane,
        () => _viewModel?.IsRightPaneOpen ?? true, open =>
        {
            if (_viewModel is { } vm)
            {
                vm.IsRightPaneOpen = open;
            }
        });

    private void OnCloseInspector(object? sender, RoutedEventArgs e) => Dock.CloseSheet();

    /// <summary>The inspector follows the view model's open state; in a narrow window it opens as a sheet.</summary>
    private void ApplyRightPane(bool open)
    {
        if (open)
        {
            Dock.NoteOpened();
        }

        Dock.Apply();
    }

    private async Task OnMarkerClickedAsync(string id)
    {
        if (_viewModel is not null)
        {
            await _viewModel.Slices.GoToFlagAsync(id).ConfigureAwait(true);
        }
    }

    /// <summary>The editor on screen: unified, or the head side of the split view.</summary>
    private DiffEditor ActiveEditor => _viewModel?.ShowsSplit == true ? SplitEditor.Right : Editor;

    private Control? ExistingCard(string id) => _viewModel?.ShowsSplit == true ? SplitEditor.CardFor(id) : Editor.CardFor(id);

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (_viewModel is not null)
        {
            _viewModel.LineFocusRequested -= OnLineFocusRequested;
            _viewModel.PropertyChanged -= OnViewModelPropertyChanged;
            _viewModel.DraftOpened -= OnDraftOpened;
            _viewModel.Dossier.DossierComposerOpened -= OnDossierComposerOpened;
            _viewModel.SubmitOpened -= OnSubmitOpened;
            _viewModel.LineRevealRequested -= OnLineRevealRequested;
            _viewModel.Find.FindMatchRequested -= OnFindMatchRequested;
            _viewModel.ChangeStepRequested -= OnChangeStepRequested;
            _viewModel.GoToLineRequested -= OnGoToLineRequested;
            _viewModel.GoToLineFocusRequested -= OnGoToLineFocusRequested;
            _viewModel.Find.FindFocusRequested -= OnFindFocusRequested;
            _viewModel.Find.PropertyChanged -= OnFindPropertyChanged;
            DetachNavigation(_viewModel);
            DetachReferences(_viewModel);

            // The timer that takes a toast down belongs to this view, so a toast doesn't outlive the pull request shown in it.
            _toast?.Cancel();
            _viewModel.Toast = null;
        }

        _viewModel = DataContext as PullRequestViewModel;
        if (_viewModel is not null)
        {
            _viewModel.LineFocusRequested += OnLineFocusRequested;
            _viewModel.PropertyChanged += OnViewModelPropertyChanged;
            _viewModel.DraftOpened += OnDraftOpened;
            _viewModel.Dossier.DossierComposerOpened += OnDossierComposerOpened;
            _viewModel.SubmitOpened += OnSubmitOpened;
            _viewModel.LineRevealRequested += OnLineRevealRequested;
            _viewModel.Find.FindMatchRequested += OnFindMatchRequested;
            _viewModel.ChangeStepRequested += OnChangeStepRequested;
            _viewModel.GoToLineRequested += OnGoToLineRequested;
            _viewModel.GoToLineFocusRequested += OnGoToLineFocusRequested;
            _viewModel.Find.FindFocusRequested += OnFindFocusRequested;
            _viewModel.Find.PropertyChanged += OnFindPropertyChanged;
            AttachNavigation(_viewModel);
            AttachReferences(_viewModel);
            ApplyRightPane(_viewModel.IsRightPaneOpen);
        }

        ShowDiff();
    }

    /// <summary>
    /// Only the editor on screen gets the diff: laying out, colouring and pairing a big file a second time for a hidden
    /// one costs as much as showing it. The hidden one keeps the file it last showed while that is still the file being
    /// read, so toggling the split view goes back to the same place in it.
    /// </summary>
    private void ShowDiff()
    {
        DiffDocument? diff = _viewModel?.CurrentDiff;
        if (_viewModel?.ShowsSplit == true)
        {
            SplitEditor.Diff = diff;
            Editor.Diff = Editor.Diff?.Path == diff?.Path ? Editor.Diff : null;
        }
        else
        {
            Editor.Diff = diff;
            SplitEditor.Diff = SplitEditor.Diff?.Path == diff?.Path ? SplitEditor.Diff : null;
        }
    }

    /// <summary>Folds, red flags, threads and comment drafts each have their own card.</summary>
    private Control? CreateCard(string cardId)
    {
        if (cardId == PeekViewModel.CardId)
        {
            return _viewModel?.Peek is { } peek ? new PeekCardView { DataContext = peek } : null;
        }

        if (cardId.StartsWith(MemberLensViewModel.CardPrefix, StringComparison.Ordinal))
        {
            return _viewModel?.ResolveLens(cardId) is { } lens ? new LensView { DataContext = lens } : null;
        }

        if (cardId.StartsWith(Diff.DiffFold.CardPrefix, StringComparison.Ordinal))
        {
            return _viewModel?.ResolveFold(cardId) is { } fold ? new FoldBadgeView { DataContext = fold } : null;
        }

        if (_viewModel is null)
        {
            return null;
        }

        if (_viewModel.FindDraft(cardId) is { } draft)
        {
            return new DraftCardView { DataContext = new DraftCardContext(_viewModel, draft) };
        }

        if (_viewModel.FindThread(cardId) is { } thread)
        {
            return new ThreadCardView { DataContext = new ThreadCardContext(_viewModel, thread) };
        }

        return _viewModel.Slices.ResolveFlagCard(cardId) is { } flag ? new FlagCardView { DataContext = flag } : null;
    }

    /// <summary>Focuses a new comment draft's composer once its card is on screen.</summary>
    /// <summary>The Dossier's composer opened: the keyboard goes to it, after the card has laid out.</summary>
    private void OnDossierComposerOpened(object? sender, EventArgs e) => FocusWhenShown("DossierComposer", caretToEnd: true);

    /// <summary>The submit dialog opened: the keyboard goes to the summary, so Enter types and Ctrl+Enter submits.</summary>
    private void OnSubmitOpened(object? sender, EventArgs e) => FocusWhenShown("SubmitSummary", caretToEnd: true);

    /// <summary>Focuses a text box once it is laid out and visible (it may only just have been shown), with the caret at the end.</summary>
    private async void FocusWhenShown(string name, bool caretToEnd)
    {
        await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Render);
        for (int attempt = 0; attempt < 10; attempt++)
        {
            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
            if (this.GetVisualDescendants().OfType<TextBox>().FirstOrDefault(t => t.Name == name && t.IsEffectivelyVisible) is { } box && box.Focus())
            {
                if (caretToEnd)
                {
                    box.CaretIndex = box.Text?.Length ?? 0;
                }

                return;
            }
        }
    }

    private async void OnDraftOpened(object? sender, CommentDraftViewModel draft)
    {
        await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Render);
        if (_viewModel?.ShowsSplit == true)
        {
            await SplitEditor.RevealCardAsync(draft.Id, null).ConfigureAwait(true);
        }
        else
        {
            await Editor.RevealCardAsync(draft.Id, null).ConfigureAwait(true);
        }

        for (int attempt = 0; attempt < 10; attempt++)
        {
            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
            if (ExistingCard(draft.Id) is DraftCardView card && card.IsEffectivelyVisible)
            {
                card.ComposerBox.Focus();
                return;
            }
        }
    }

    private async void OnLineRevealRequested(object? sender, LineRevealRequest request)
    {
        await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Render);
        IMotionService motion = App.Motion;
        if (request.CardId is { } card)
        {
            bool found = _viewModel?.ShowsSplit == true
                ? await SplitEditor.RevealCardAsync(card, motion).ConfigureAwait(true)
                : await Editor.RevealCardAsync(card, motion).ConfigureAwait(true);
            if (found)
            {
                return;
            }
        }

        if (_viewModel?.ShowsSplit == true)
        {
            await SplitEditor.RevealLineAsync(request.Side, request.Line, motion).ConfigureAwait(true);
        }
        else
        {
            await Editor.RevealLineAsync(request.Side, request.Line, motion).ConfigureAwait(true);
        }
    }

    /// <summary>[ and ]: the next or previous change in this file, then on into the next or previous file.</summary>
    private async void OnChangeStepRequested(object? sender, int direction)
    {
        if (_viewModel is null || ActiveEditor.StepChange(direction, App.Motion))
        {
            return;
        }

        if (!await _viewModel.StepFileAsync(direction).ConfigureAwait(true))
        {
            return;
        }

        // Let the new file lay out, then land on its first change (or its last, going backwards).
        await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
        if (ActiveEditor.Diff is { Changes.Count: > 0 } diff)
        {
            int index = direction > 0 ? 0 : diff.Changes.Count - 1;
            ActiveEditor.JumpTo(diff.Changes[index].StartLine, index);
        }
    }

    /// <summary>Go to line: the editor on screen puts the caret on it, lights it and springs it into view.</summary>
    private async void OnGoToLineRequested(object? sender, GoToLineRequest request)
    {
        // Let a just-opened full file lay out first.
        await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
        if (_viewModel?.ShowsSplit == true)
        {
            await SplitEditor.GoToUnifiedLineAsync(request.DocumentLine, request.Side, App.Motion).ConfigureAwait(true);
        }
        else
        {
            Editor.TextEditor.TextArea.Focus();
            await Editor.GoToDocumentLineAsync(request.DocumentLine, App.Motion).ConfigureAwait(true);
        }
    }

    private async void OnGoToLineFocusRequested(object? sender, EventArgs e) => await FocusBoxAsync("GoToLineBox").ConfigureAwait(true);

    private async void OnFindFocusRequested(object? sender, EventArgs e) => await FocusBoxAsync("FindBox").ConfigureAwait(true);

    /// <summary>Focuses a bar's box once it is visible, with its text selected so typing replaces it.</summary>
    private async Task FocusBoxAsync(string name)
    {
        await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Render);
        if (this.FindControl<TextBox>(name) is { } box)
        {
            box.Focus();
            box.SelectAll();
        }
    }

    private async void OnFindMatchRequested(object? sender, Diff.FindMatch match)
    {
        if (_viewModel?.ShowsSplit == true)
        {
            await SplitEditor.RevealUnifiedLineAsync(match.DocumentLine, null).ConfigureAwait(true);
        }
        else
        {
            await Editor.RevealDocumentLineAsync(match.DocumentLine, null).ConfigureAwait(true);
        }
    }

    /// <summary>Scrolls the diff to a line (a fold's group member, a flag), once the file has laid out.</summary>
    private async void OnLineFocusRequested(object? sender, (int Line, bool OldSide) target)
    {
        _navigation?.Cancel();
        _navigation?.Dispose();
        _navigation = new CancellationTokenSource();
        CancellationToken token = _navigation.Token;
        try
        {
            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Render, token);
            if (_viewModel?.CurrentDiff is not { } diff)
            {
                return;
            }

            int? documentLine = target.OldSide
                ? diff.Rows.Select((row, index) => (row, index)).Where(x => x.row.OldNumber >= target.Line).Select(x => (int?)(x.index + 1)).FirstOrDefault()
                : diff.DocumentLineForNewLine(target.Line);
            if (documentLine is { } line)
            {
                if (_viewModel.ShowsSplit)
                {
                    await SplitEditor.RevealUnifiedLineAsync(line, App.Motion).ConfigureAwait(true);
                }
                else
                {
                    await Editor.RevealDocumentLineAsync(line, App.Motion, token).ConfigureAwait(true);
                }
            }
        }
        catch (OperationCanceledException)
        {
        }
    }

    private async void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (_viewModel is null)
        {
            return;
        }

        switch (e.PropertyName)
        {
            case nameof(PullRequestViewModel.CurrentDiff) or nameof(PullRequestViewModel.ShowsSplit):
                ShowDiff();
                break;
            case nameof(PullRequestViewModel.ShowsFileTree) when _viewModel.ShowsFileTree:
                Dispatcher.UIThread.Post(FileTree.ComeBack, DispatcherPriority.Loaded);
                break;
            case nameof(PullRequestViewModel.IsRightPaneOpen):
                ApplyRightPane(_viewModel.IsRightPaneOpen);
                break;

            // Navigate between peers (the rail's sections): a fast crossfade of what replaces what.
            case nameof(PullRequestViewModel.Tab):
                await App.Motion.CrossfadeAsync(_viewModel.Tab switch
                {
                    PullRequestTab.Conversation => ConversationTab,
                    PullRequestTab.Commits => CommitsTab,
                    PullRequestTab.Checks => ChecksTab,
                    _ => FilesTab,
                }, CancellationToken.None).ConfigureAwait(true);
                break;

            // Dialogs arrive with the panel role.
            case nameof(PullRequestViewModel.IsKeysOpen) when _viewModel.IsKeysOpen:
                await App.Motion.DialogInAsync(KeysOverlay.FindControl<Border>("KeysCard")!, CancellationToken.None).ConfigureAwait(true);
                break;
            case nameof(PullRequestViewModel.IsSubmitOpen) when _viewModel.IsSubmitOpen:
                await App.Motion.DialogInAsync(SubmitOverlay.FindControl<Border>("SubmitDialog")!, CancellationToken.None).ConfigureAwait(true);
                break;

            case nameof(PullRequestViewModel.Toast) when _viewModel is { Toast: not null } shown:
                _toast?.Cancel();
                _toast = new CancellationTokenSource();
                CancellationToken token = _toast.Token;
                await App.Motion.RevealAsync(this.FindControl<Border>("ToastHost")!, Motion.MotionPreset.Reveal, token).ConfigureAwait(true);
                try
                {
                    await Task.Delay(Services.Timings.ToastHold, token).ConfigureAwait(true);
                    shown.Toast = null;
                }
                catch (OperationCanceledException)
                {
                }

                break;
        }
    }

    private async void OnFindPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(FindInFileViewModel.IsFindOpen) && _viewModel?.Find.IsFindOpen == true)
        {
            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Render);
            this.FindControl<TextBox>("FindBox")?.Focus();
        }
    }

    public void Dispose()
    {
        _navigation?.Dispose();
        _toast?.Dispose();
        _zoomBadge?.Dispose();
    }
}
