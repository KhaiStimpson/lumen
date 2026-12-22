using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using Lumen.App.Diff;
using Lumen.App.ViewModels;

namespace Lumen.App.Views;

public sealed partial class MainWindow : Window
{
    public MainWindow()
    {
        InitializeComponent();

        // Escape hands focus back to the window so review shortcuts work again (windows aren't focusable by default).
        Focusable = true;

        // Tunnel so review shortcuts win over the read-only editor, but never over text input.
        AddHandler(KeyDownEvent, OnPreviewKeyDown, RoutingStrategies.Tunnel);

        // The mouse's back and forward buttons walk the navigation history, as in Visual Studio and browsers.
        AddHandler(PointerPressedEvent, OnPreviewPointerPressed, RoutingStrategies.Tunnel);

        // Dragging, double-click to maximise and snapping come from the system: the title bar has the TitleBar role.

        // The palette's list is at most half the window's height (Gauge g-palette).
        SizeChanged += (_, e) => PaletteScroll.MaxHeight = e.NewSize.Height * 0.5;

        // Caption glyphs drop to fg-3 while another window is active.
        Deactivated += (_, _) => SetCaptionButtonsInactive(true);

        // Back in the foreground: the inbox refreshes (polled, and on focus).
        Activated += async (_, _) =>
        {
            SetCaptionButtonsInactive(false);
            if (ViewModel is { } vm)
            {
                await vm.OnActivatedAsync().ConfigureAwait(true);
            }
        };

        // "Open on GitHub" from the palette.
        DataContextChanged += (_, _) =>
        {
            if (ViewModel is { } vm)
            {
                vm.ReportSaver = new WindowReportSaver(this);
                vm.OpenUrlRequested += async (_, url) =>
                {
                    if (Services.WebLink.TryParse(url, out Uri? uri))
                    {
                        await Launcher.LaunchUriAsync(uri).ConfigureAwait(true);
                    }
                };
            }
        };

        // The palette closes when its box loses focus (after a click on an item has run).
        AddHandler(LostFocusEvent, (_, e) =>
        {
            if (e.Source is TextBox { Name: "GoToFile" } && ViewModel is { } vm)
            {
                Avalonia.Threading.Dispatcher.UIThread.Post(
                    () =>
                    {
                        if (FocusManager?.GetFocusedElement() is not TextBox { Name: "GoToFile" } && !IsWithinPalette())
                        {
                            vm.Palette.IsOpen = false;
                        }
                    },
                    Avalonia.Threading.DispatcherPriority.Background);
            }
        }, RoutingStrategies.Bubble);

        // The palette is modal: when anything closes it (Escape, the scrim, a command), focus goes back where it was.
        DataContextChanged += (_, _) =>
        {
            if (ViewModel is { } vm)
            {
                vm.PropertyChanged += (_, e) =>
                {
                    if (e.PropertyName == nameof(MainWindowViewModel.IsSlicingReportOpen) && vm.IsSlicingReportOpen)
                    {
                        _ = App.Motion.DialogInAsync(SlicingReportCard, CancellationToken.None);
                    }
                };
                vm.Palette.PropertyChanged += (_, e) =>
                {
                    if (e.PropertyName == nameof(CommandPaletteViewModel.IsOpen) && !vm.Palette.IsOpen)
                    {
                        RestoreFocusAfterPalette();
                    }
                    else if (e.PropertyName == nameof(CommandPaletteViewModel.IsOpen))
                    {
                        _ = App.Motion.DialogInAsync(PaletteCard, CancellationToken.None);
                    }
                };
            }
        };

    }

    private MainWindowViewModel? ViewModel => DataContext as MainWindowViewModel;

    private bool IsWithinPalette() =>
        FocusManager?.GetFocusedElement() is Visual focused && (focused == PaletteCard || PaletteCard.IsVisualAncestorOf(focused));

    /// <summary>The control that had focus when the palette opened; it gets it back when the palette closes.</summary>
    private IInputElement? _paletteReturnFocus;

    /// <summary>Marks the caption buttons, which the window decorations draw, so their glyphs go quiet when inactive.</summary>
    internal void SetCaptionButtonsInactive(bool inactive)
    {
        foreach (Button button in this.GetVisualDescendants().OfType<Button>()
                     .Where(b => b.Name is "PART_MinimizeButton" or "PART_MaximizeButton" or "PART_CloseButton"))
        {
            button.Classes.Set("inactive", inactive);
        }
    }

    private void OnPaletteButtonClick(object? sender, RoutedEventArgs e) => OpenPalette();

    private void OnPaletteScrimPressed(object? sender, PointerPressedEventArgs e)
    {
        ViewModel?.Palette.Close();
        e.Handled = true;
    }

    private void RestoreFocusAfterPalette()
    {
        IInputElement? target = _paletteReturnFocus;
        _paletteReturnFocus = null;
        Avalonia.Threading.Dispatcher.UIThread.Post(
            () =>
            {
                IInputElement? now = FocusManager?.GetFocusedElement();
                bool movedOnPurpose = now is not null && now != this && !IsWithinPalette();
                if (ViewModel?.Palette.IsOpen == true || movedOnPurpose)
                {
                    // Reopened, or the command already moved focus somewhere on purpose.
                    return;
                }

                if (target is Visual { IsEffectivelyVisible: true } visual && visual.IsAttachedToVisualTree() && target.Focusable)
                {
                    target.Focus();
                }
                else
                {
                    Focus();
                }
            },
            Avalonia.Threading.DispatcherPriority.Background);
    }

    /// <summary>Keyboard-first review (every new action has a key).</summary>
    private async void OnPreviewKeyDown(object? sender, KeyEventArgs e)
    {
        // The slicing report card is modal too: Escape closes it.
        if (ViewModel is { IsSlicingReportOpen: true } reporting)
        {
            if (e.Key == Key.Escape)
            {
                reporting.CloseSlicingReport();
                Focus();
                e.Handled = true;
            }

            return;
        }

        // Ctrl+, opens Settings from anywhere, a text field included.
        if (e.Key == Key.OemComma && e.KeyModifiers == KeyModifiers.Control && ViewModel is { } settingsVm)
        {
            settingsVm.Palette.Close();
            await settingsVm.OpenAppSettingsCommand.ExecuteAsync(null).ConfigureAwait(true);
            e.Handled = true;
            return;
        }

        // Settings is a full view: Escape or Alt+Left goes back, and review shortcuts stay with the view underneath.
        if (ViewModel is { IsSettingsOpen: true } main)
        {
            if (e.Key == Key.Escape || (e.Key == Key.Left && e.KeyModifiers == KeyModifiers.Alt))
            {
                main.CloseSettingsCommand.Execute(null);
                Focus();
                e.Handled = true;
            }

            return;
        }

        if (ViewModel is not { } vm)
        {
            return;
        }

        TextBox? focused = FocusManager?.GetFocusedElement() as TextBox;
        if (e.Key == Key.K && e.KeyModifiers == KeyModifiers.Control)
        {
            // Ctrl+K toggles. The chords that start with it (Ctrl+K, Ctrl+I and Ctrl+K, Ctrl+T) are read below.
            if (vm.Palette.IsOpen)
            {
                _paletteChord = null;
                vm.Palette.Close();
            }
            else
            {
                _paletteChord = App.Time.GetUtcNow().UtcDateTime;
                OpenPalette();
            }

            e.Handled = true;
            return;
        }

        // The references keys (MainWindow.References.cs): Ctrl+T, Ctrl+K Ctrl+T, the outline box, Shift+F12, Ctrl+F12, F8…
        if (await OnStructureKeyAsync(vm, focused, e).ConfigureAwait(true))
        {
            e.Handled = true;
            return;
        }

        // The palette's box: arrows pick, Enter runs, Escape leaves.
        // Ctrl+K, Ctrl+I (Visual Studio's quick info): the palette opened by Ctrl+K gives way to the hover card at the caret.
        if (focused?.Name == "GoToFile" && e.Key == Key.I && e.KeyModifiers.HasFlag(KeyModifiers.Control) && _paletteChord is { } opened
            && App.Time.GetUtcNow().UtcDateTime - opened <= ChordTimeout && vm.Palette.Query.Length == 0 && vm.PullRequest is { } chordPr)
        {
            _paletteChord = null;
            vm.Palette.Close();
            Focus();
            e.Handled = true;
            await chordPr.ShowHoverAtCaretAsync().ConfigureAwait(true);
            return;
        }

        if (focused?.Name == "GoToFile")
        {
            e.Handled = true;
            switch (e.Key)
            {
                case Key.Down:
                    vm.Palette.Move(+1);
                    break;
                case Key.Up:
                    vm.Palette.Move(-1);
                    break;
                case Key.Enter:
                    Focus();
                    await vm.Palette.RunCommand.ExecuteAsync(null).ConfigureAwait(true);
                    break;
                case Key.Escape:
                    vm.Palette.Close();
                    focused.Text = "";
                    break;
                case Key.Tab:
                    // The palette is modal: Tab stays in its box.
                    break;
                default:
                    e.Handled = false;
                    break;
            }

            return;
        }

        // Escape closes an inspector sheet (narrow windows) first, and focus goes back to the row that opened it. The
        // submit dialog and the key list lie over the sheet, so they close before it.
        bool dialogOpen = vm.PullRequest is { IsSubmitOpen: true } or { IsKeysOpen: true };
        if (e.Key == Key.Escape && e.KeyModifiers == KeyModifiers.None && !dialogOpen && InspectorDock.CloseOpenSheet())
        {
            e.Handled = true;
            return;
        }

        // F6 / Shift+F6: the next or previous pane (rail, list, code, inspector), each back where it was left.
        if (e.Key == Key.F6 && e.KeyModifiers is KeyModifiers.None or KeyModifiers.Shift)
        {
            MovePane(forward: e.KeyModifiers == KeyModifiers.None);
            e.Handled = true;
            return;
        }

        // G, then a view's letter within 1200ms (Sagaro standard section 10); never while typing in a text field.
        if (focused is null && e.KeyModifiers == KeyModifiers.None && await OnGoChordAsync(vm, e.Key).ConfigureAwait(true))
        {
            e.Handled = true;
            return;
        }

        if (vm.PullRequest is not { } pr)
        {
            // The inbox workbench's keys: /, J/K, Enter, 1–9, Ctrl+S, Esc and the filter field's own.
            if (vm.IsHome && this.GetVisualDescendants().OfType<InboxView>().FirstOrDefault() is { } inbox)
            {
                e.Handled = await inbox.HandleKeyAsync(e, focused).ConfigureAwait(true);
            }

            return;
        }

        // Feedback has its own keys (J / K, R, E, Enter, Esc, Shift+F); Review's never act under it.
        if (pr.Feedback.IsFeedbackMode)
        {
            e.Handled = await OnFeedbackKeyAsync(pr, focused, e).ConfigureAwait(true);
            return;
        }

        if (e.Key == Key.F && e.KeyModifiers == KeyModifiers.Control)
        {
            // Visual Studio pre-fills find with the selected text.
            string? selection = focused is null ? CodeView?.CodeSelection : null;
            pr.ShowTab(ViewModels.PullRequestTab.Files);
            pr.Find.OpenFindWith(selection);
            e.Handled = true;
            return;
        }

        if (OnCodeAreaKey(pr, e))
        {
            e.Handled = true;
            return;
        }

        if (focused is not null)
        {
            e.Handled = await OnTypingKeyAsync(pr, focused, e).ConfigureAwait(true);
            return;
        }

        if (await OnNavigationKeyAsync(pr, e).ConfigureAwait(true))
        {
            e.Handled = true;
            return;
        }

        if (OnChordKey(pr, e))
        {
            e.Handled = true;
            return;
        }

        if (e.KeyModifiers == KeyModifiers.Shift)
        {
            e.Handled = true;
            switch (e.Key)
            {
                case Key.N:
                    await pr.PreviousThreadAsync().ConfigureAwait(true);
                    break;
                case Key.A:
                    await pr.Slices.PreviousFlagAsync().ConfigureAwait(true);
                    break;
                case Key.O:
                    pr.OpenSliceFolds();
                    break;
                case Key.OemQuestion:
                    pr.ToggleKeys();
                    break;
                case Key.F when pr.Feedback.HasFeedbackMode:
                    // Shift+F: Feedback, on the thread at the caret if there is one (Ctrl+Shift+F stays Visual Studio's find in files).
                    await pr.Feedback.ToggleFeedbackAsync().ConfigureAwait(true);
                    break;
                default:
                    e.Handled = false;
                    break;
            }

            return;
        }

        // Ctrl+Enter outside a text box: Submit… (the dialog), or in the dialog, submit.
        if (e.Key == Key.Enter && e.KeyModifiers == KeyModifiers.Control && pr.CanPost)
        {
            e.Handled = true;
            if (pr.IsSubmitOpen)
            {
                await pr.ConfirmSubmitCommand.ExecuteAsync(null).ConfigureAwait(true);
            }
            else
            {
                pr.OpenSubmit();
            }

            return;
        }

        if (e.KeyModifiers != KeyModifiers.None)
        {
            return;
        }

        // Over the review, the dialog and the key list take Esc first and keep the review's own keys from acting under them.
        if (pr.IsSubmitOpen)
        {
            if (e.Key == Key.Escape)
            {
                pr.CloseSubmit();
                e.Handled = true;
            }

            return;
        }

        if (pr.IsKeysOpen && e.Key is Key.Escape or Key.F1)
        {
            pr.IsKeysOpen = false;
            e.Handled = true;
            return;
        }

        // J/K walk slices; . and , walk files in reading order; A flags, O folds, M marks reviewed, U since my last look,
        // T switches slices or files, I the right pane, C comments.
        e.Handled = true;
        switch (e.Key)
        {
            case Key.J:
                await pr.Slices.NextSliceAsync().ConfigureAwait(true);
                break;
            case Key.K:
                await pr.Slices.PreviousSliceAsync().ConfigureAwait(true);
                break;
            case Key.OemPeriod:
                await pr.NextFileAsync().ConfigureAwait(true);
                break;
            case Key.OemComma:
                await pr.PreviousFileAsync().ConfigureAwait(true);
                break;
            case Key.A:
                await pr.Slices.NextFlagAsync().ConfigureAwait(true);
                break;
            case Key.O:
                pr.ToggleFileFolds();
                break;
            case Key.M:
                await pr.Slices.MarkSliceReviewedAsync().ConfigureAwait(true);
                break;
            case Key.U:
                pr.Slices.ToggleSinceLastLook();
                break;
            case Key.T:
                pr.ToggleFileList();
                break;
            case Key.I:
                pr.ToggleRightPane();
                break;
            case Key.Escape when pr.IsGoToLineOpen:
                pr.CloseGoToLine();
                break;
            case Key.Escape when pr.Find.IsFindOpen:
                pr.Find.CloseFind();
                break;
            case Key.Escape when pr.IsTrayOpen:
                pr.ShowDossier();
                break;
            case Key.F1:
                pr.ToggleKeys();
                break;
            case Key.D:
                pr.ShowDossier();
                break;
            case Key.P:
                pr.Dossier.ToggleDossierPin();
                break;
            case Key.C:
                pr.CommentOnCurrentChange();
                FocusComposer();
                break;
            case Key.F:
                OpenPalette();
                break;
            case Key.X:
                pr.ShowFullFile = !pr.ShowFullFile;
                break;
            case Key.N:
                await pr.NextThreadAsync().ConfigureAwait(true);
                break;
            case Key.OemCloseBrackets:
                pr.NextChange();
                break;
            case Key.OemOpenBrackets:
                pr.PreviousChange();
                break;
            case Key.R when pr.CanPost:
                pr.ToggleTray();
                break;
            case Key.S:
                pr.ToggleSplitView();
                break;
            case Key.W:
                pr.ToggleIgnoreWhitespace();
                break;
            case >= Key.D1 and <= Key.D9 when e.Key - Key.D0 <= pr.Dossier.DossierCallers.Count && pr.IsDossierTab && pr.IsRightPaneOpen:
                await pr.Dossier.PeekCallerAsync(e.Key - Key.D0).ConfigureAwait(true);
                break;
            case >= Key.NumPad1 and <= Key.NumPad9 when e.Key - Key.NumPad0 <= pr.Dossier.DossierCallers.Count && pr.IsDossierTab && pr.IsRightPaneOpen:
                await pr.Dossier.PeekCallerAsync(e.Key - Key.NumPad0).ConfigureAwait(true);
                break;
            default:
                e.Handled = false;
                break;
        }
    }

    /// <summary>
    /// Feedback's keys: J / K move through the comments, R replies, E resolves, Enter opens the comment's line in
    /// Review, Esc clears the filter, Ctrl+F filters, F the palette, Shift+F back to Review where the reader left it.
    /// In the reply box Ctrl+Enter sends (queues and resolves on your own pull request); Esc leaves the box.
    /// </summary>
    private async Task<bool> OnFeedbackKeyAsync(ViewModels.PullRequestViewModel pr, TextBox? focused, KeyEventArgs e)
    {
        bool plain = e.KeyModifiers == KeyModifiers.None;
        if (focused is not null)
        {
            switch (focused.Name)
            {
                case "FeedbackReply" when e.Key == Key.Enter && e.KeyModifiers == KeyModifiers.Control:
                    await pr.Feedback.SendFeedbackReplyAsync().ConfigureAwait(true);
                    Focus();
                    return true;
                case "FeedbackFilter" when e.Key == Key.Escape:
                    pr.Feedback.ClearFeedbackFilter();
                    Focus();
                    return true;
                case "FeedbackFilter" when plain && e.Key is Key.Enter or Key.Down:
                    Focus();
                    return true;
                case "IssueComment":
                    return await OnTypingKeyAsync(pr, focused, e).ConfigureAwait(true);
            }

            if (e.Key == Key.Escape)
            {
                Focus();
                return true;
            }

            return false;
        }

        if (pr.IsKeysOpen && plain && e.Key is Key.Escape or Key.F1)
        {
            pr.IsKeysOpen = false;
            return true;
        }

        switch (e.Key)
        {
            case Key.F when e.KeyModifiers == KeyModifiers.Shift:
                await pr.Feedback.ToggleFeedbackAsync().ConfigureAwait(true);
                return true;
            case Key.F when e.KeyModifiers == KeyModifiers.Control:
                pr.Feedback.FeedbackPage = ViewModels.FeedbackPage.Comments;
                pr.Feedback.FocusFeedbackFilter();
                return true;
            case Key.OemQuestion when e.KeyModifiers == KeyModifiers.Shift:
                pr.ToggleKeys();
                return true;
        }

        if (!plain)
        {
            return false;
        }

        switch (e.Key)
        {
            case Key.F:
                OpenPalette();
                return true;
            case Key.F1:
                pr.ToggleKeys();
                return true;
            case Key.J when pr.Feedback.IsFeedbackComments:
                pr.Feedback.MoveFeedback(+1);
                return true;
            case Key.K when pr.Feedback.IsFeedbackComments:
                pr.Feedback.MoveFeedback(-1);
                return true;
            case Key.R when pr.Feedback.IsFeedbackComments:
                pr.Feedback.FocusFeedbackReply();
                return true;
            case Key.E when pr.Feedback.IsFeedbackComments:
                await pr.Feedback.ResolveFeedbackAsync().ConfigureAwait(true);
                return true;
            case Key.Enter when pr.Feedback.IsFeedbackComments && pr.Feedback.HasSelectedFeedback:
                await pr.Feedback.OpenFeedbackInReviewAsync(null).ConfigureAwait(true);
                return true;
            case Key.Escape when pr.Feedback.HasFeedbackFilter:
                pr.Feedback.ClearFeedbackFilter();
                return true;
            default:
                return false;
        }
    }

    /// <summary>
    /// In a text box only Ctrl+Enter, Ctrl+Shift+Enter and Escape mean anything, and what they mean depends on the box:
    /// a line's comment adds to the review (Ctrl+Enter) or posts at once (Ctrl+Shift+Enter); a reply or a
    /// conversation comment posts; Escape cancels and hands the keyboard back.
    /// </summary>
    private async Task<bool> OnTypingKeyAsync(ViewModels.PullRequestViewModel pr, TextBox box, KeyEventArgs e)
    {
        object? context = box.FindAncestorOfType<UserControl>()?.DataContext;
        bool ctrlEnter = e.Key == Key.Enter && e.KeyModifiers == KeyModifiers.Control;
        bool ctrlShiftEnter = e.Key == Key.Enter && e.KeyModifiers == (KeyModifiers.Control | KeyModifiers.Shift);

        if (box.Name == "GoToLineBox")
        {
            switch (e.Key)
            {
                case Key.Enter:
                    if (await pr.GoToLineAsync().ConfigureAwait(true))
                    {
                        Focus();
                    }

                    return true;
                case Key.Escape:
                    pr.CloseGoToLine();
                    Focus();
                    return true;
                case Key.B when e.KeyModifiers == KeyModifiers.Alt:
                    pr.ToggleGoToLineSide();
                    return true;
                default:
                    return false;
            }
        }

        if (box.Name == "FindBox")
        {
            // Visual Studio's find options: Alt+C match case, Alt+W whole word, Alt+E regular expressions.
            if (e.KeyModifiers == KeyModifiers.Alt)
            {
                switch (e.Key)
                {
                    case Key.C:
                        pr.Find.ToggleFindMatchCase();
                        return true;
                    case Key.W:
                        pr.Find.ToggleFindWholeWord();
                        return true;
                    case Key.E:
                        pr.Find.ToggleFindUseRegex();
                        return true;
                }
            }

            switch (e.Key)
            {
                case Key.Enter when e.KeyModifiers == KeyModifiers.Shift:
                    pr.Find.FindPrevious();
                    return true;
                case Key.Enter:
                    pr.Find.FindNext();
                    return true;
                case Key.Escape:
                    pr.Find.CloseFind();
                    Focus();
                    return true;
                default:
                    return false;
            }
        }

        // The submit dialog's summary: Ctrl+Enter submits, Esc goes back to the code.
        if (box.Name == "SubmitSummary" && (ctrlEnter || e.Key == Key.Escape))
        {
            if (ctrlEnter)
            {
                await pr.ConfirmSubmitCommand.ExecuteAsync(null).ConfigureAwait(true);
            }
            else
            {
                pr.CloseSubmit();
                Focus();
            }

            return true;
        }

        // The Dossier's composer: Ctrl+Enter adds to the review, Esc discards.
        if (box.Name == "DossierComposer" && (ctrlEnter || e.Key == Key.Escape))
        {
            if (ctrlEnter)
            {
                await pr.Dossier.AddDossierCommentAsync().ConfigureAwait(true);
            }
            else
            {
                pr.Dossier.CancelDossierComment();
            }

            Focus();
            return true;
        }

        if (e.Key == Key.Escape)
        {
            switch (context)
            {
                case DraftCardContext draft:
                    pr.CancelDraft(draft.Draft);
                    break;
                case ThreadCardContext thread:
                    ViewModels.PullRequestViewModel.CancelReply(thread.Thread);
                    break;
            }

            Focus();
            return true;
        }

        if (!ctrlEnter && !ctrlShiftEnter)
        {
            return false;
        }

        switch (context)
        {
            case DraftCardContext draft:
                await (ctrlShiftEnter ? pr.PostDraftNowAsync(draft.Draft) : pr.AddDraftToReviewAsync(draft.Draft)).ConfigureAwait(true);
                return true;
            case ThreadCardContext thread:
                await pr.ReplyAsync(thread.Thread).ConfigureAwait(true);
                return true;
        }

        if (box.Name == "IssueComment")
        {
            await pr.PostIssueCommentAsync().ConfigureAwait(true);
            return true;
        }

        if (box.Name == "ReviewSummary")
        {
            pr.OpenSubmit();
            return true;
        }

        return false;
    }

    /// <summary>The review view on screen, for the code area's editors.</summary>
    private PullRequestView? CodeView => this.GetVisualDescendants().OfType<PullRequestView>().FirstOrDefault();

    /// <summary>The first key of a two-key chord (Ctrl+M, … and Ctrl+E, …), while it waits for the second.</summary>
    private (Key First, DateTime At)? _chord;

    private static readonly TimeSpan ChordTimeout = TimeSpan.FromSeconds(2);

    /// <summary>
    /// Code area keys that work even from a text box (Visual Studio's): zoom with Ctrl+plus / minus / 0, go to line
    /// with Ctrl+G, find next / previous with F3 / Shift+F3.
    /// </summary>
    private static bool OnCodeAreaKey(ViewModels.PullRequestViewModel pr, KeyEventArgs e)
    {
        bool ctrl = e.KeyModifiers.HasFlag(KeyModifiers.Control) && !e.KeyModifiers.HasFlag(KeyModifiers.Alt);
        if (ctrl && e.Key is Key.OemPlus or Key.Add)
        {
            Diff.CodeAreaSettings.Current.ZoomIn();
            return true;
        }

        if (ctrl && e.Key is Key.OemMinus or Key.Subtract)
        {
            Diff.CodeAreaSettings.Current.ZoomOut();
            return true;
        }

        if (e.KeyModifiers == KeyModifiers.Control && e.Key is Key.D0 or Key.NumPad0)
        {
            Diff.CodeAreaSettings.Current.ResetZoom();
            return true;
        }

        if (e.KeyModifiers == KeyModifiers.Control && e.Key == Key.G)
        {
            pr.ShowTab(ViewModels.PullRequestTab.Files);
            pr.OpenGoToLine();
            return true;
        }

        if (e.Key == Key.F3 && e.KeyModifiers is KeyModifiers.None or KeyModifiers.Shift)
        {
            pr.ShowTab(ViewModels.PullRequestTab.Files);
            pr.Find.FindAgain(e.KeyModifiers == KeyModifiers.Shift ? -1 : +1);
            return true;
        }

        return false;
    }

    /// <summary>
    /// Keys with the code focused or nothing focused: Ctrl+Shift+Down / Up walk the highlighted word's occurrences, and
    /// the chords Ctrl+M, M (collapse or expand here), Ctrl+M, L (all), Ctrl+M, O (to definitions) and Ctrl+E, W (word
    /// wrap). The second key of a chord may be pressed with or without Ctrl.
    /// </summary>
    private bool OnChordKey(ViewModels.PullRequestViewModel pr, KeyEventArgs e)
    {
        if (e.Key is Key.LeftCtrl or Key.RightCtrl or Key.LeftShift or Key.RightShift or Key.LeftAlt or Key.RightAlt)
        {
            return false;
        }

        if (_chord is { } chord)
        {
            _chord = null;
            if (App.Time.GetUtcNow().UtcDateTime - chord.At <= ChordTimeout && e.KeyModifiers is KeyModifiers.None or KeyModifiers.Control)
            {
                DiffEditor? editor = CodeView?.CaretEditor;
                switch (chord.First, e.Key)
                {
                    case (Key.M, Key.M):
                        Outline(editor?.ToggleOutliningAtCaret());
                        return true;
                    case (Key.M, Key.L):
                        Outline(editor?.ToggleAllOutlining());
                        return true;
                    case (Key.M, Key.O):
                        Outline(editor?.CollapseToDefinitions());
                        return true;
                    case (Key.E, Key.W):
                        pr.ToggleWordWrap();
                        return true;
                }
            }

            // Any other second key ends the chord and is swallowed, as in Visual Studio.
            return true;
        }

        if (e.KeyModifiers == KeyModifiers.Control && e.Key is Key.M or Key.E)
        {
            _chord = (e.Key, App.Time.GetUtcNow().UtcDateTime);
            return true;
        }

        if (e.KeyModifiers == (KeyModifiers.Control | KeyModifiers.Shift) && e.Key is Key.Down or Key.Up)
        {
            CodeView?.CaretEditor.StepOccurrence(e.Key == Key.Down ? +1 : -1);
            return true;
        }

        return false;

        void Outline(bool? done)
        {
            if (done != true)
            {
                pr.Toast = pr.ShowFullFile ? "Nothing to collapse in this file." : "Collapsing works in the full-file view (X).";
            }
        }
    }

    /// <summary>When Ctrl+K last opened the palette, so a following Ctrl+I can mean quick info instead.</summary>
    private DateTime? _paletteChord;

    /// <summary>
    /// Navigation keys, Visual Studio's: F12 go to definition, Alt+F12 peek, Alt+Left /
    /// Alt+Right back and forward, Shift+F10 or the Menu key for the code menu; with the menu or the definition picker
    /// open, arrows move and Enter runs; with peek open, Enter opens it; Esc closes the topmost of them.
    /// </summary>
    private async Task<bool> OnNavigationKeyAsync(ViewModels.PullRequestViewModel pr, KeyEventArgs e)
    {
        if (pr.OpenCodeList is { } list)
        {
            switch (e.Key)
            {
                case Key.Down:
                    list.Move(+1);
                    return true;
                case Key.Up:
                    list.Move(-1);
                    return true;
                case Key.Enter:
                    await list.RunAsync(null).ConfigureAwait(true);
                    return true;
                case Key.Escape:
                    list.Close();
                    return true;
            }
        }

        switch (e.Key, e.KeyModifiers)
        {
            case (Key.F12, KeyModifiers.None):
                pr.ShowTab(ViewModels.PullRequestTab.Files);
                await pr.GoToDefinitionAtCaretAsync().ConfigureAwait(true);
                return true;
            case (Key.F12, KeyModifiers.Alt):
                pr.ShowTab(ViewModels.PullRequestTab.Files);
                await pr.PeekDefinitionAtCaretAsync().ConfigureAwait(true);
                return true;
            case (Key.Left, KeyModifiers.Alt):
                await pr.GoBackAsync().ConfigureAwait(true);
                return true;
            case (Key.Right, KeyModifiers.Alt):
                await pr.GoForwardAsync().ConfigureAwait(true);
                return true;
            case (Key.Apps, KeyModifiers.None) or (Key.F10, KeyModifiers.Shift):
                CodeView?.OpenCodeMenuAtCaret();
                return true;
            case (Key.Enter, KeyModifiers.None) when pr.IsPeekOpen:
                await pr.OpenPeekedDefinitionAsync().ConfigureAwait(true);
                return true;
            case (Key.Escape, KeyModifiers.None) when pr.CloseNavigationSurface():
                return true;
        }

        return false;
    }

    private async void OnPreviewPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (ViewModel?.PullRequest is not { } pr)
        {
            return;
        }

        PointerPointProperties properties = e.GetCurrentPoint(this).Properties;
        if (properties.IsXButton1Pressed)
        {
            e.Handled = true;
            await pr.GoBackAsync().ConfigureAwait(true);
        }
        else if (properties.IsXButton2Pressed)
        {
            e.Handled = true;
            await pr.GoForwardAsync().ConfigureAwait(true);
        }
        else if (pr.IsCodeListOpen && e.Source is Visual source && !IsWithinCodeList(source))
        {
            // A click elsewhere closes the menu or picker (and still does what it was for).
            pr.CloseCodeLists();
        }
    }

    private static bool IsWithinCodeList(Visual source) =>
        source.FindAncestorOfType<CodeListView>(includeSelf: true) is not null;

    /// <summary>When G was pressed, while its chord is waiting for the view's letter.</summary>
    private DateTime? _goChord;

    /// <summary>G I Inbox, G S Slices, G F Files, G C Commits, G K Checks, G B Feedback. True when it took the key.</summary>
    private async Task<bool> OnGoChordAsync(MainWindowViewModel vm, Key key)
    {
        DateTime now = App.Time.GetUtcNow().UtcDateTime;
        if (_goChord is { } at)
        {
            _goChord = null;
            char? letter = key switch
            {
                Key.I => 'I',
                Key.S => 'S',
                Key.F => 'F',
                Key.C => 'C',
                Key.K => 'K',
                Key.B => 'B',
                _ => null,
            };
            return now - at <= Services.Timings.ChordWindow && letter is { } view && await vm.GoToViewAsync(view).ConfigureAwait(true);
        }

        if (key == Key.G && !vm.IsSettingsOpen)
        {
            _goChord = now;
            return true;
        }

        return false;
    }

    /// <summary>The panes F6 moves between on the current screen, in order.</summary>
    private List<Control> Panes()
    {
        if (ViewModel?.IsHome == true && this.GetVisualDescendants().OfType<InboxView>().FirstOrDefault() is { } inbox)
        {
            return [.. new Control?[] { inbox.FindControl<Border>("InboxRail"), inbox.FindControl<ItemsControl>("Entries"), inbox.FindControl<Border>("InboxInspectorPane") }
                .OfType<Control>()];
        }

        if (CodeView is not { } view)
        {
            return [];
        }

        if (ViewModel?.PullRequest?.Feedback.IsFeedbackMode == true && view.FindControl<FeedbackView>("Feedback") is { } feedback)
        {
            return [.. new Control?[] { view.FindControl<Border>("NavRail"), feedback.FindControl<Grid>("CommentsPage")?.Children.OfType<DockPanel>().FirstOrDefault(), feedback.FindControl<Border>("FeedbackInspector") }
                .OfType<Control>()];
        }

        return [.. new Control?[] { view.FindControl<Border>("NavRail"), view.FindControl<Grid>("Layout")?.Children.OfType<Border>().FirstOrDefault(), view.FindControl<Border>("CodeSurface"), view.FindControl<Border>("RightPane") }
            .OfType<Control>()];
    }

    /// <summary>The element each pane last had focus on, so F6 goes back there.</summary>
    private readonly Dictionary<Control, IInputElement> _paneFocus = [];

    private void MovePane(bool forward)
    {
        List<Control> panes = [.. Panes().Where(p => p.IsEffectivelyVisible)];
        if (panes.Count == 0)
        {
            return;
        }

        Visual? focused = FocusManager?.GetFocusedElement() as Visual;
        int current = panes.FindIndex(p => focused is not null && (p == focused || p.IsVisualAncestorOf(focused)));
        if (current >= 0 && focused is IInputElement element)
        {
            _paneFocus[panes[current]] = element;
        }

        int next = current < 0 ? (forward ? 1 % panes.Count : panes.Count - 1) : (current + (forward ? 1 : panes.Count - 1)) % panes.Count;
        Control pane = panes[next];
        if (_paneFocus.TryGetValue(pane, out IInputElement? last) && last is Visual { IsEffectivelyVisible: true } lastVisual && pane.IsVisualAncestorOf(lastVisual) && last.Focus())
        {
            return;
        }

        InputElement? first = pane.GetVisualDescendants().OfType<InputElement>()
            .FirstOrDefault(c => c.Focusable && c.IsEffectivelyVisible && c.IsEffectivelyEnabled && c is not ScrollViewer);
        first?.Focus(NavigationMethod.Tab);
    }

    private void OpenPalette()
    {
        RememberFocusForPalette();
        ViewModel?.Palette.Open();
        this.FindControl<TextBox>("GoToFile")?.Focus();
    }

    private void RememberFocusForPalette()
    {
        if (!IsWithinPalette() && FocusManager?.GetFocusedElement() is { } focused && focused is not TextBox { Name: "GoToFile" })
        {
            _paletteReturnFocus = focused;
        }
    }

    private void FocusComposer() =>
        Avalonia.Threading.Dispatcher.UIThread.Post(
            () => this.GetVisualDescendants().OfType<TextBox>().FirstOrDefault(t => t.Classes.Contains("composer") && t.IsEffectivelyVisible)?.Focus(),
            Avalonia.Threading.DispatcherPriority.Background);
}
