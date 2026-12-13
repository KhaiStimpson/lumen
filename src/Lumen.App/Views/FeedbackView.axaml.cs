using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Lumen.App.ViewModels;

namespace Lumen.App.Views;

public sealed partial class FeedbackView : UserControl
{
    private PullRequestViewModel? _viewModel;

    /// <summary>Whether each page's inspector sheet is open (narrow windows); docked, it is always there.</summary>
    private bool _commentsSheetOpen;

    private bool _sinceSheetOpen;

    private readonly InspectorDock _commentsDock;

    private readonly InspectorDock _sinceDock;

    public FeedbackView()
    {
        InitializeComponent();
        _commentsDock = new InspectorDock(CommentsPage, 2, FeedbackSplitter, FeedbackInspector, () => !_commentsDock!.IsSheet || _commentsSheetOpen, open =>
        {
            _commentsSheetOpen = open;
            _commentsDock!.Apply();
        });
        _sinceDock = new InspectorDock(SincePage, 2, SinceSplitter, SincePanel, () => !_sinceDock!.IsSheet || _sinceSheetOpen, open =>
        {
            _sinceSheetOpen = open;
            _sinceDock!.Apply();
        });
        DataContextChanged += (_, _) =>
        {
            if (_viewModel is not null)
            {
                _viewModel.Feedback.FeedbackFocusRequested -= OnFocusRequested;
                _viewModel.Feedback.FeedbackRevealRequested -= OnRevealRequested;
            }

            _viewModel = DataContext as PullRequestViewModel;
            if (_viewModel is not null)
            {
                _viewModel.Feedback.FeedbackFocusRequested += OnFocusRequested;
                _viewModel.Feedback.FeedbackRevealRequested += OnRevealRequested;
            }
        };
    }

    /// <summary>A click on a row selects it (and gives the keyboard back to the list, so J / K carry on from there).</summary>
    private void OnRowPressed(object? sender, PointerPressedEventArgs e)
    {
        if (sender is Control { Tag: FeedbackItemViewModel item } && _viewModel is not null)
        {
            _viewModel.Feedback.SelectFeedback(item);
            _commentsDock.OpenForRecord();
            if (TopLevel.GetTopLevel(this) is Window window)
            {
                window.Focus();
            }

            e.Handled = true;
        }
    }

    private async void OnPrimaryClick(object? sender, RoutedEventArgs e)
    {
        if (_viewModel is not null)
        {
            await _viewModel.Feedback.SendFeedbackReplyAsync().ConfigureAwait(true);
        }
    }

    private void OnFocusRequested(object? sender, string target) =>
        Dispatcher.UIThread.Post(
            () =>
            {
                TextBox? box = this.FindControl<TextBox>(target == "filter" ? "FeedbackFilter" : "FeedbackReply");
                if (box is { IsEffectivelyVisible: true })
                {
                    box.Focus();
                    box.CaretIndex = box.Text?.Length ?? 0;
                }
            },
            DispatcherPriority.Background);

    /// <summary>Brings the selected row, or a reviewer's section, into view.</summary>
    private void OnRevealRequested(object? sender, string key) =>
        Dispatcher.UIThread.Post(
            () =>
            {
                ItemsControl? groups = this.FindControl<ItemsControl>("FeedbackGroups");
                if (groups is null || _viewModel is null)
                {
                    return;
                }

                Control? target = key == "selected"
                    ? groups.GetVisualDescendants().OfType<Border>().FirstOrDefault(b => b.Tag is FeedbackItemViewModel item && item == _viewModel.Feedback.SelectedFeedback)
                    : groups.GetVisualDescendants().OfType<StackPanel>().FirstOrDefault(p => p.DataContext is FeedbackGroupViewModel g && g.Key == key);
                target?.BringIntoView(key == "selected" ? new Rect(target.Bounds.Size).Inflate(new Thickness(0, 24)) : new Rect(target.Bounds.Size));
            },
            DispatcherPriority.Background);

    private void OnCloseInspector(object? sender, RoutedEventArgs e) => InspectorDock.CloseOpenSheet();
}
