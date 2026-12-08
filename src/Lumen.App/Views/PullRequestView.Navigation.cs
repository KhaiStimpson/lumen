using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;
using Lumen.App.Diff;
using Lumen.App.ViewModels;

namespace Lumen.App.Views;

/// <summary>
/// The code area's navigation surfaces (docs/code-area.md, part 3): wires the editors' symbol events to the view model,
/// tells it where the caret and the reader are, reveals definitions and puts the hover card, the code menu and the
/// definition picker beside the code they are about.
/// </summary>
public sealed partial class PullRequestView
{
    /// <summary>The editor the last hover, menu or picker was opened from (its anchor is relative to it).</summary>
    private DiffEditor? _anchorEditor;

    private void InitialiseNavigation()
    {
        foreach (var editor in new[] { Editor, SplitEditor.Left, SplitEditor.Right })
        {
            editor.Scrolled += (_, _) => _viewModel?.HideHover();
        }

        Editor.SymbolNavigateRequested += OnSymbolNavigateRequested;
        SplitEditor.SymbolNavigateRequested += OnSymbolNavigateRequested;
        Editor.SymbolHoverRequested += OnSymbolHoverRequested;
        SplitEditor.SymbolHoverRequested += OnSymbolHoverRequested;
        Editor.SymbolHoverEnded += (_, _) => _viewModel?.HideHover();
        SplitEditor.SymbolHoverEnded += (_, _) => _viewModel?.HideHover();
        Editor.CodeMenuRequested += OnCodeMenuRequested;
        SplitEditor.CodeMenuRequested += OnCodeMenuRequested;
        this.FindControl<Canvas>("CodeOverlay")!.SizeChanged += (_, _) => PlaceOverlays();
    }

    private void AttachNavigation(PullRequestViewModel vm)
    {
        vm.SymbolRevealRequested += OnSymbolRevealRequested;
        vm.PlaceRestoreRequested += OnPlaceRestoreRequested;
        vm.CopyRequested += OnCopyRequested;
        vm.PropertyChanged += OnNavigationPropertyChanged;
        vm.CodePositionProvider = CodePosition;
        vm.CurrentPlaceProvider = CurrentPlace;
    }

    private void DetachNavigation(PullRequestViewModel vm)
    {
        vm.SymbolRevealRequested -= OnSymbolRevealRequested;
        vm.PlaceRestoreRequested -= OnPlaceRestoreRequested;
        vm.CopyRequested -= OnCopyRequested;
        vm.PropertyChanged -= OnNavigationPropertyChanged;
        vm.CodePositionProvider = null;
        vm.CurrentPlaceProvider = null;
    }

    /// <summary>The caret's symbol (or, when asked, the pointer's last one) on the editor that has the caret.</summary>
    private SymbolPointer? CodePosition(bool preferPointer)
    {
        var editor = CaretEditor;
        if (preferPointer && editor.LastPointerPosition is { } pointer && editor.SymbolAt(pointer, inclusiveEnd: false) is { } underPointer)
        {
            _anchorEditor = editor;
            return underPointer;
        }

        if (editor.CaretFilePosition is not { } caret)
        {
            return null;
        }

        _anchorEditor = editor;
        return editor.SymbolAt(caret);
    }

    /// <summary>Where the reader is: the caret when it is on screen, else the top line, and the exact scroll offset.</summary>
    private NavigationPlace? CurrentPlace()
    {
        if (_viewModel?.ShownPath is not { } path)
        {
            return null;
        }

        var editor = _viewModel.ShowsSplit ? CaretEditor : Editor;
        var caretShown = editor.IsCaretOnScreen;
        var documentLine = caretShown ? editor.CaretPosition.Line : editor.TopDocumentLine;
        var position = editor.ToFilePosition(new DocumentPosition(documentLine, caretShown ? editor.CaretPosition.Column : 0))
            ?? FirstFilePosition(editor, documentLine);
        return new NavigationPlace(
            path,
            _viewModel.IsSourceView,
            position?.Side ?? LineSide.Right,
            position?.Line ?? 0,
            position?.Column ?? 0,
            editor.VerticalOffset,
            _viewModel.ShowFullFile,
            caretShown ? documentLine : 0);
    }

    private static FilePosition? FirstFilePosition(DiffEditor editor, int fromDocumentLine)
    {
        for (var line = fromDocumentLine; line <= (editor.Diff?.Rows.Count ?? 0); line++)
        {
            if (editor.ToFilePosition(new DocumentPosition(line, 0)) is { } position)
            {
                return position;
            }
        }

        return null;
    }

    private async void OnSymbolNavigateRequested(object? sender, SymbolPointer at)
    {
        _anchorEditor = sender as DiffEditor;
        if (_viewModel is not null)
        {
            await _viewModel.GoToDefinitionAsync(at).ConfigureAwait(true);
        }
    }

    private async void OnSymbolHoverRequested(object? sender, SymbolPointer at)
    {
        _anchorEditor = sender as DiffEditor;
        if (_viewModel is not null && !_viewModel.IsCodeListOpen)
        {
            await _viewModel.ShowHoverAsync(at).ConfigureAwait(true);
        }
    }

    private void OnCodeMenuRequested(object? sender, CodeMenuRequest request)
    {
        if (_viewModel is null || sender is not DiffEditor editor)
        {
            return;
        }

        _anchorEditor = editor;
        var at = request.Position is { } position ? editor.SymbolAt(position, inclusiveEnd: false) : null;
        var anchor = new SymbolPointer(request.Path, request.Position ?? default, null, new Rect(request.At, new Size(1, 1)));
        _viewModel.OpenCodeMenu(at, anchor);
    }

    /// <summary>The Menu key or Shift+F10: the code menu at the caret.</summary>
    public void OpenCodeMenuAtCaret()
    {
        if (_viewModel is null)
        {
            return;
        }

        var at = CodePosition(preferPointer: false);
        var editor = _anchorEditor ?? CaretEditor;
        var anchor = at ?? new SymbolPointer(_viewModel.ShownPath ?? "", default, null, editor.TokenRect(editor.CaretPosition.Line, editor.CaretPosition.Column, 1));
        _anchorEditor = editor;
        _viewModel.OpenCodeMenu(at, anchor);
    }

    private async void OnCopyRequested(object? sender, EventArgs e) => await CaretEditor.CopyAsync().ConfigureAwait(true);

    private async void OnSymbolRevealRequested(object? sender, SymbolReveal reveal)
    {
        // Let a just-opened file (or full file, or source view) lay out first.
        await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
        if (_viewModel is null)
        {
            return;
        }

        if (_viewModel.ShowsSplit)
        {
            await SplitEditor.RevealSymbolAsync(reveal.Side, reveal.Line, reveal.Column, reveal.Length, App.Motion).ConfigureAwait(true);
            return;
        }

        if (Editor.Diff?.DocumentLineFor(reveal.Side, reveal.Line) is { } documentLine)
        {
            Editor.TextEditor.TextArea.Focus();
            await Editor.RevealSymbolAsync(documentLine, reveal.Column, reveal.Length, App.Motion).ConfigureAwait(true);
        }
    }

    private async void OnPlaceRestoreRequested(object? sender, NavigationPlace place)
    {
        await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
        if (_viewModel is null)
        {
            return;
        }

        var editor = _viewModel.ShowsSplit ? SplitEditor.Right : Editor;
        if (!_viewModel.ShowsSplit)
        {
            Editor.TextEditor.TextArea.Focus();
        }

        editor.RestoreScroll(place.ScrollOffset, place.DocumentLine > 0 ? new DocumentPosition(place.DocumentLine, place.Column) : null);
    }

    private void OnNavigationPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(PullRequestViewModel.Hover) or nameof(PullRequestViewModel.CodeMenu) or nameof(PullRequestViewModel.DefinitionPicker))
        {
            Dispatcher.UIThread.Post(PlaceOverlays, DispatcherPriority.Render);
            PlaceOverlays();
        }
    }

    /// <summary>
    /// Puts each open surface beside its anchor: under the name, or above it when there is no room below, kept inside
    /// the code area.
    /// </summary>
    private void PlaceOverlays()
    {
        if (_viewModel is null || this.FindControl<Canvas>("CodeOverlay") is not { } overlay)
        {
            return;
        }

        Place(this.FindControl<Control>("HoverHost")!, _viewModel.Hover?.At);
        Place(this.FindControl<Control>("CodeMenuHost")!, _viewModel.CodeMenu is null ? null : _viewModel.CodeListAnchor);
        Place(this.FindControl<Control>("DefinitionPickerHost")!, _viewModel.DefinitionPicker is null ? null : _viewModel.CodeListAnchor);

        void Place(Control host, SymbolPointer? at)
        {
            if (at is null || _anchorEditor is not { } editor || editor.TranslatePoint(at.Anchor.TopLeft, overlay) is not { } topLeft)
            {
                return;
            }

            host.Measure(new Size(Math.Max(0, overlay.Bounds.Width - 16), double.PositiveInfinity));
            var size = host.DesiredSize;
            var below = topLeft.Y + at.Anchor.Height + 4;
            var y = below + size.Height <= overlay.Bounds.Height || topLeft.Y - size.Height - 4 < 0 ? below : topLeft.Y - size.Height - 4;
            var x = Math.Clamp(topLeft.X - 8, 8, Math.Max(8, overlay.Bounds.Width - size.Width - 8));
            Canvas.SetLeft(host, x);
            Canvas.SetTop(host, Math.Max(0, y));
        }
    }
}
