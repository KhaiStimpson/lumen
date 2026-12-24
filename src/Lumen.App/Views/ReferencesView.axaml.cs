using System.ComponentModel;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Lumen.App.ViewModels;

namespace Lumen.App.Views;

/// <summary>The results panel: keeps the selected result in view and takes the list keys while it has the keyboard.</summary>
public partial class ReferencesView : UserControl
{
    private ReferencesViewModel? _viewModel;

    public ReferencesView()
    {
        InitializeComponent();
        AddHandler(KeyDownEvent, OnListKeyDown, Avalonia.Interactivity.RoutingStrategies.Bubble);
    }

    public void FocusList() => this.FindControl<Border>("ReferencesPanel")?.Focus();

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        _viewModel?.PropertyChanged -= OnViewModelPropertyChanged;
        _viewModel = DataContext as ReferencesViewModel;
        _viewModel?.PropertyChanged += OnViewModelPropertyChanged;
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(ReferencesViewModel.Selected))
        {
            Dispatcher.UIThread.Post(BringSelectedIntoView, DispatcherPriority.Background);
        }
    }

    private void BringSelectedIntoView()
    {
        if (_viewModel?.Selected is not { } selected || this.FindControl<ItemsControl>("ReferenceLines") is not { } list)
        {
            return;
        }

        // The first result has its file's name above it, which a new list opens on.
        list.ScrollIntoView(ReferenceEquals(_viewModel.Lines.ElementAtOrDefault(1), selected) ? 0 : list.Items.IndexOf(selected));
    }

    private async void OnListKeyDown(object? sender, KeyEventArgs e)
    {
        if (_viewModel is not { } panel || e.Handled || e.KeyModifiers != KeyModifiers.None)
        {
            return;
        }

        switch (e.Key)
        {
            case Key.Down:
                panel.Move(+1);
                break;
            case Key.Up:
                panel.Move(-1);
                break;
            case Key.PageDown:
                panel.Move(+10);
                break;
            case Key.PageUp:
                panel.Move(-10);
                break;
            case Key.Home:
                panel.Move(-panel.Visible.Count);
                break;
            case Key.End:
                panel.Move(panel.Visible.Count);
                break;
            case Key.Enter:
                e.Handled = true;
                await panel.OpenAsync(null).ConfigureAwait(true);

                // The panel keeps the keyboard, as Visual Studio's results list does after Enter.
                FocusList();
                return;
            case Key.Escape:
                panel.Close();
                break;
            default:
                return;
        }

        e.Handled = true;
    }
}
