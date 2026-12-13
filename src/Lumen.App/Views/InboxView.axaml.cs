using System.ComponentModel;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Lumen.App.ViewModels;

namespace Lumen.App.Views;

/// <summary>
/// The inbox workbench. Keys arrive through <see cref="HandleKeyAsync"/>: the window sees every key first and hands the
/// inbox its keys while it is showing.
/// </summary>
public sealed partial class InboxView : UserControl
{
    private InboxViewModel? _subscribed;

    /// <summary>Whether the inspector sheet is open; docked (1200px and wider), the inspector is always there.</summary>
    private bool _sheetOpen;

    private readonly InspectorDock _dock;

    public InboxView()
    {
        InitializeComponent();
        DataContextChanged += (_, _) => Subscribe();
        _dock = new InspectorDock(InboxLayout, 3, InboxSplitter, InboxInspectorPane, () => !_dock!.IsSheet || _sheetOpen, open =>
        {
            _sheetOpen = open;
            _dock!.Apply();
        });
    }

    /// <summary>A click on a row is the record being activated: in a narrow window the inspector opens as a sheet.</summary>
    private void OnRowClicked(object? sender, RoutedEventArgs e) => _dock.OpenForRecord();

    private void OnCloseInspector(object? sender, RoutedEventArgs e) => _dock.CloseSheet();

    private InboxViewModel? ViewModel => DataContext as InboxViewModel;

    private void Subscribe()
    {
        if (_subscribed is not null)
        {
            _subscribed.PropertyChanged -= OnViewModelChanged;
        }

        _subscribed = ViewModel;
        if (_subscribed is not null)
        {
            _subscribed.PropertyChanged += OnViewModelChanged;
        }
    }

    private void OnViewModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(InboxViewModel.Selected):
                Dispatcher.UIThread.Post(BringSelectedIntoView, DispatcherPriority.Background);
                break;
            // The layout role: the list fades in as a whole once it has loaded, never row by row.
            case nameof(InboxViewModel.IsLoading) when ViewModel is { IsLoading: false }:
                _ = App.Motion.FadeInAsync(Entries, CancellationToken.None);
                break;
            case nameof(InboxViewModel.IsSaveViewOpen) when ViewModel is { IsSaveViewOpen: true }:
                Dispatcher.UIThread.Post(() => SaveViewName.Focus(), DispatcherPriority.Background);
                break;
        }
    }

    private void BringSelectedIntoView()
    {
        if (ViewModel?.Selected is not { } selected)
        {
            return;
        }

        Button? row = Entries.GetVisualDescendants().OfType<Button>().FirstOrDefault(b => ReferenceEquals(b.DataContext, selected));
        row?.BringIntoView();
    }

    /// <summary>Puts the caret in the filter field (/ and Ctrl+F).</summary>
    public void FocusFilter()
    {
        Filter.Focus();
        Filter.CaretIndex = Filter.Text?.Length ?? 0;
    }

    /// <summary>The inbox's keys. Returns whether the key was used.</summary>
    public async Task<bool> HandleKeyAsync(KeyEventArgs e, TextBox? focused)
    {
        if (ViewModel is not { } vm)
        {
            return false;
        }

        bool ctrl = e.KeyModifiers == KeyModifiers.Control;
        if (ctrl && e.Key == Key.S)
        {
            vm.OpenSaveViewCommand.Execute(null);
            return true;
        }

        if (focused == SaveViewName)
        {
            switch (e.Key)
            {
                case Key.Enter:
                    await vm.ConfirmSaveViewCommand.ExecuteAsync(null).ConfigureAwait(true);
                    if (!vm.IsSaveViewOpen)
                    {
                        Focus();
                    }

                    return true;
                case Key.Escape:
                    vm.CancelSaveViewCommand.Execute(null);
                    FocusFilter();
                    return true;
                default:
                    return false;
            }
        }

        if (focused == Filter)
        {
            return await OnFilterKeyAsync(vm, e).ConfigureAwait(true);
        }

        if (focused is not null)
        {
            // The local branch form: its own text, its own Enter.
            return false;
        }

        if ((ctrl && e.Key == Key.F) || (e.KeyModifiers == KeyModifiers.None && e.Key is Key.Oem2 or Key.Divide))
        {
            FocusFilter();
            return true;
        }

        // Alt+Left / Alt+Right: back and forward through the rows selected.
        if (e.KeyModifiers == KeyModifiers.Alt && e.Key is Key.Left or Key.Right)
        {
            return vm.StepSelectionHistory(back: e.Key == Key.Left);
        }

        if (e.KeyModifiers != KeyModifiers.None)
        {
            return false;
        }

        switch (e.Key)
        {
            case Key.J or Key.Down:
                vm.MoveSelection(+1);
                return true;
            case Key.K or Key.Up:
                vm.MoveSelection(-1);
                return true;
            case Key.Enter:
                await vm.OpenSelectedCommand.ExecuteAsync(null).ConfigureAwait(true);
                return true;
            case >= Key.D1 and <= Key.D9:
                await vm.OpenSelectedAtSliceAsync(e.Key - Key.D0).ConfigureAwait(true);
                return true;
            case >= Key.NumPad1 and <= Key.NumPad9:
                await vm.OpenSelectedAtSliceAsync(e.Key - Key.NumPad0).ConfigureAwait(true);
                return true;
            case Key.Escape:
                return vm.ClearStep();
            default:
                return false;
        }
    }

    private async Task<bool> OnFilterKeyAsync(InboxViewModel vm, KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.Down when vm.IsSuggesting:
                vm.MoveSuggestion(+1);
                return true;
            case Key.Up when vm.IsSuggesting:
                vm.MoveSuggestion(-1);
                return true;
            case Key.Down:
                // Into the list: the selection stays where it was, the keys now move it.
                Focus();
                vm.MoveSelection(vm.Selected is null ? +1 : 0);
                return true;
            case Key.Tab when e.KeyModifiers == KeyModifiers.None:
                if (vm.AcceptSelectedSuggestion())
                {
                    FocusFilter();
                    return true;
                }

                return false;
            case Key.Enter:
                await vm.SubmitAsync().ConfigureAwait(true);
                if (this.IsAttachedToVisualTree())
                {
                    FocusFilter();
                }

                return true;
            case Key.Escape:
                if (!vm.ClearStep())
                {
                    Focus();
                }

                return true;
            case Key.Back when vm.QueryText.Length == 0:
                return vm.RemoveLastChip();
            default:
                return false;
        }
    }

    private void OnFilterFocus(object? sender, FocusChangedEventArgs e) => ViewModel?.SetFilterFocused(true);

    private void OnFilterBlur(object? sender, RoutedEventArgs e) => ViewModel?.SetFilterFocused(false);

    private void OnQueryBoxPressed(object? sender, PointerPressedEventArgs e)
    {
        if (e.Source is not Button)
        {
            FocusFilter();
        }
    }

    private void OnFacetOpening(object? sender, EventArgs e)
    {
        if (sender is Flyout { Target.DataContext: FacetViewModel facet })
        {
            facet.Refresh();
        }
    }

    private async void OnRowDoubleTapped(object? sender, TappedEventArgs e)
    {
        if (ViewModel is { } vm)
        {
            await vm.OpenSelectedCommand.ExecuteAsync(null).ConfigureAwait(true);
        }
    }

    private async void OnOpenFirstSlice(object? sender, RoutedEventArgs e)
    {
        if (ViewModel is { } vm)
        {
            await vm.OpenSelectedAtSliceAsync(1).ConfigureAwait(true);
        }
    }

    private async void OnOpenOnGitHub(object? sender, RoutedEventArgs e)
    {
        if (ViewModel?.Inspector is { HasUrl: true } inspector && Services.WebLink.TryParse(inspector.Url, out Uri? uri)
            && TopLevel.GetTopLevel(this)?.Launcher is { } launcher)
        {
            await launcher.LaunchUriAsync(uri).ConfigureAwait(true);
        }
    }

    private async void OnUpdateView(object? sender, RoutedEventArgs e)
    {
        if (ViewModel is { } vm && (sender as MenuItem)?.DataContext is RailItemViewModel item)
        {
            await vm.UpdateViewCommand.ExecuteAsync(item).ConfigureAwait(true);
        }
    }

    private void OnRenameView(object? sender, RoutedEventArgs e)
    {
        if (ViewModel is { } vm && (sender as MenuItem)?.DataContext is RailItemViewModel item)
        {
            vm.RenameViewCommand.Execute(item);
        }
    }

    private async void OnDeleteView(object? sender, RoutedEventArgs e)
    {
        if (ViewModel is { } vm && (sender as MenuItem)?.DataContext is RailItemViewModel item)
        {
            await vm.DeleteViewCommand.ExecuteAsync(item).ConfigureAwait(true);
        }
    }
}
