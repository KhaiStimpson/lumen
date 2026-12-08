using System.ComponentModel;
using Avalonia.Controls;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Lumen.App.ViewModels;

namespace Lumen.App.Views;

/// <summary>The outline drop-down: keeps the selected entry in view; the window routes its filter box's keys.</summary>
public partial class OutlineView : UserControl
{
    private FileOutlineViewModel? _viewModel;

    public OutlineView()
    {
        InitializeComponent();
    }

    /// <summary>Puts the keyboard in the filter box.</summary>
    public void FocusFilter() => this.FindControl<TextBox>("OutlineFilter")?.Focus();

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        _viewModel?.PropertyChanged -= OnViewModelPropertyChanged;
        _viewModel = DataContext as FileOutlineViewModel;
        _viewModel?.PropertyChanged += OnViewModelPropertyChanged;
        Dispatcher.UIThread.Post(BringSelectedIntoView, DispatcherPriority.Background);
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(FileOutlineViewModel.Selected))
        {
            Dispatcher.UIThread.Post(BringSelectedIntoView, DispatcherPriority.Background);
        }
    }

    private void BringSelectedIntoView()
    {
        if (_viewModel?.Selected is { } selected)
        {
            this.GetVisualDescendants().OfType<Button>().FirstOrDefault(b => ReferenceEquals(b.DataContext, selected))?.BringIntoView();
        }
    }
}
