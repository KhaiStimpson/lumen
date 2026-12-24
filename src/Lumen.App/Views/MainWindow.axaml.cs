using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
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
                vm.OpenUrlRequested += async (_, url) => await Services.WebLink.OpenAsync(this, url).ConfigureAwait(true);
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
                    else if (e.PropertyName == nameof(MainWindowViewModel.Current))
                    {
                        Avalonia.Threading.Dispatcher.UIThread.Post(ForgetClosedView, Avalonia.Threading.DispatcherPriority.Background);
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

    /// <summary>A view that left the window takes its panes with it: remembered, they would keep it and its review.</summary>
    private void ForgetClosedView()
    {
        // AvaloniaEdit remembers whatever had the focus last, in the editor of a closed review or not, until something else has it.
        if (FocusManager?.GetFocusedElement() is null)
        {
            Focus();
        }

        foreach (Control pane in _paneFocus.Where(p => !p.Key.IsAttachedToVisualTree() || p.Value is Visual last && !last.IsAttachedToVisualTree()).Select(p => p.Key).ToList())
        {
            _paneFocus.Remove(pane);
        }

        if (ViewModel?.IsHome == true)
        {
            // The inbox allocates next to nothing, so a big review's memory would sit unused for as long as it is up. Once it
            // has drawn, one collection (about 50 ms) gives it back to the system.
            Avalonia.Threading.Dispatcher.UIThread.Post(
                () => GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, blocking: true, compacting: true),
                Avalonia.Threading.DispatcherPriority.ApplicationIdle);
        }
    }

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
