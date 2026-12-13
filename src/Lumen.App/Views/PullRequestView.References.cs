using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;
using Lumen.App.Diff;
using Lumen.App.ViewModels;

namespace Lumen.App.Views;

/// <summary>
/// References and structure in the view: the results panel docked under the code (its
/// height kept while it is closed), the outline drop-down under the header's outline button, and the reading line the
/// outline's "you are here" follows (the caret when it is on screen, else the top line).
/// </summary>
public sealed partial class PullRequestView
{
    /// <summary>The results panel's height, kept for when it opens again.</summary>
    private double _referencesHeight = 260;

    private DispatcherTimer? _readingTimer;

    private void InitialiseReferences()
    {
        foreach (DiffEditor editor in new[] { Editor, SplitEditor.Left, SplitEditor.Right })
        {
            editor.Scrolled += (_, _) => QueueReadingLine();
            editor.TextEditor.TextArea.Caret.PositionChanged += (_, _) => QueueReadingLine();
        }

        this.FindControl<GridSplitter>("ReferencesSplitter")!.DragCompleted += (_, _) =>
        {
            if (this.FindControl<Grid>("CodeAndResults") is { } grid && grid.RowDefinitions[2].ActualHeight > 40)
            {
                _referencesHeight = grid.RowDefinitions[2].ActualHeight;
            }
        };
        ApplyReferencesPanel(false);
        AttachedToVisualTree += (_, _) => CodeAreaSettings.Current.PropertyChanged += OnLensSettingChanged;
        DetachedFromVisualTree += (_, _) => CodeAreaSettings.Current.PropertyChanged -= OnLensSettingChanged;
    }

    private void OnLensSettingChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(CodeAreaSettings.MemberLenses))
        {
            _viewModel?.OnMemberLensesSettingChanged();
        }
    }

    private void AttachReferences(PullRequestViewModel vm)
    {
        vm.PropertyChanged += OnReferencesPropertyChanged;
        vm.ReferencesFocusRequested += OnReferencesFocusRequested;
        ApplyReferencesPanel(vm.IsReferencesOpen);
    }

    private void DetachReferences(PullRequestViewModel vm)
    {
        vm.PropertyChanged -= OnReferencesPropertyChanged;
        vm.ReferencesFocusRequested -= OnReferencesFocusRequested;
    }

    private void OnReferencesPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(PullRequestViewModel.IsReferencesOpen):
                ApplyReferencesPanel(_viewModel?.IsReferencesOpen == true);
                if (_viewModel?.IsReferencesOpen == false && this.FindControl<ReferencesView>("ReferencesHost")?.IsKeyboardFocusWithin == true)
                {
                    // Closing the panel hands the keyboard back to the code.
                    CaretEditor.TextEditor.TextArea.Focus();
                }

                break;
            case nameof(PullRequestViewModel.Outline):
                _ = PlaceOutlineAsync();
                break;
            case nameof(PullRequestViewModel.CurrentDiff):
                QueueReadingLine();
                break;
        }
    }

    /// <summary>The panel takes a row under the code when open and gives it back when closed.</summary>
    private void ApplyReferencesPanel(bool open)
    {
        if (this.FindControl<Grid>("CodeAndResults") is not { } grid)
        {
            return;
        }

        RowDefinition row = grid.RowDefinitions[2];
        if (!open && row.ActualHeight > 40)
        {
            _referencesHeight = row.ActualHeight;
        }

        // Never more than two thirds of the code area, so the code stays readable at 1280 x 800.
        double limit = grid.Bounds.Height > 0 ? grid.Bounds.Height * 2 / 3 : _referencesHeight;
        row.Height = open ? new GridLength(Math.Min(_referencesHeight, limit)) : new GridLength(0);
        row.MinHeight = open ? 96 : 0;
    }

    private async void OnReferencesFocusRequested(object? sender, EventArgs e)
    {
        await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Render);
        this.FindControl<ReferencesView>("ReferencesHost")?.FocusList();
    }

    /// <summary>The outline drops down from the header's outline button (Visual Studio's navigation bar), its filter focused.</summary>
    private async Task PlaceOutlineAsync()
    {
        await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Render);
        if (_viewModel?.IsOutlineOpen != true || this.FindControl<OutlineView>("OutlineHost") is not { } host
            || this.FindControl<Canvas>("CodeOverlay") is not { } overlay)
        {
            return;
        }

        Button? button = _viewModel.IsSourceView ? this.FindControl<Button>("SourceOutlineButton") : this.FindControl<Button>("OutlineButton");
        double x = button?.TranslatePoint(new Point(0, 0), overlay) is { } at ? Math.Clamp(at.X, 8, Math.Max(8, overlay.Bounds.Width - 468)) : 8;
        Canvas.SetLeft(host, x);
        Canvas.SetTop(host, 4);
        await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
        host.FocusFilter();
    }

    /// <summary>Scrolling and caret moves settle for a moment before the outline's current member follows.</summary>
    private void QueueReadingLine()
    {
        _readingTimer ??= new DispatcherTimer(Services.Timings.ReadingRefresh, DispatcherPriority.Background, (_, _) =>
        {
            _readingTimer!.Stop();
            ReportReadingLine();
        });
        _readingTimer.Stop();
        _readingTimer.Start();
    }

    /// <summary>Tells the view model the line the reader is on (head numbering; a base source view's own).</summary>
    internal void ReportReadingLine()
    {
        if (_viewModel is null)
        {
            return;
        }

        DiffEditor editor = _viewModel.ShowsSplit ? SplitEditor.Right : Editor;
        if (editor.Diff is not { } diff)
        {
            return;
        }

        int documentLine = editor.IsCaretOnScreen ? editor.CaretPosition.Line : editor.TopDocumentLine;
        for (int line = Math.Max(1, documentLine); line <= diff.Rows.Count; line++)
        {
            if (diff.RowAt(line) is { NewNumber: > 0, Kind: not DiffRowKind.Removed } row)
            {
                _viewModel.SetReadingLine(row.NewNumber);
                return;
            }
        }
    }
}
