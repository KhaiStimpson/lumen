using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.VisualTree;
using Lumen.App.Services;
using Lumen.App.ViewModels;

namespace Lumen.App.Views;

/// <summary>
/// The inspector of a view (Sagaro standard section 3): docked on the right at the shared <c>InspectorWidth</c>
/// (default 360, 300 to half the window), resized with its splitter and reset by double-clicking it. Below
/// <see cref="Breakpoint"/> it stops docking and becomes a 360px sheet over the view, opened by activating a record
/// and closed with Escape or its close button, which gives focus back to the control that opened it.
/// </summary>
public sealed class InspectorDock
{
    public const double Breakpoint = 1200;

    public const double SheetWidth = 360;

    private static readonly List<InspectorDock> Attached = [];

    private readonly Grid _grid;
    private readonly int _column;
    private readonly GridSplitter _splitter;
    private readonly Control _inspector;
    private readonly Func<bool> _isOpen;
    private readonly Action<bool> _setOpen;
    private Window? _window;
    private MainWindowViewModel? _shell;
    private IInputElement? _opener;

    public InspectorDock(Grid grid, int column, GridSplitter splitter, Control inspector, Func<bool> isOpen, Action<bool> setOpen)
    {
        (_grid, _column, _splitter, _inspector, _isOpen, _setOpen) = (grid, column, splitter, inspector, isOpen, setOpen);
        _splitter.DragCompleted += (_, _) => _shell?.SaveInspectorWidth(_grid.ColumnDefinitions[_column].ActualWidth);
        _splitter.DoubleTapped += (_, e) =>
        {
            _shell?.SaveInspectorWidth(AppSettings.DefaultInspectorWidth);
            Apply();
            e.Handled = true;
        };
        _grid.AttachedToVisualTree += (_, _) => Attach();
        _grid.DetachedFromVisualTree += (_, _) => Detach();
        if (_grid.IsAttachedToVisualTree())
        {
            Attach();
        }
    }

    /// <summary>True while the window is narrower than <see cref="Breakpoint"/>: the inspector is a sheet.</summary>
    public bool IsSheet { get; private set; }

    /// <summary>The control that had focus when the sheet opened.</summary>
    public IInputElement? Opener => _opener;

    /// <summary>Escape: closes the open sheet, if any, and gives focus back. True when it closed one.</summary>
    public static bool CloseOpenSheet()
    {
        InspectorDock? open = Attached.LastOrDefault(d => d.IsSheet && d._isOpen() && d._inspector.IsEffectivelyVisible);
        if (open is null)
        {
            return false;
        }

        open.CloseSheet();
        return true;
    }

    /// <summary>Opens the sheet (narrow windows) for a record just activated; a docked inspector is open already.</summary>
    public void OpenForRecord()
    {
        if (IsSheet && !_isOpen())
        {
            _opener = TopLevel.GetTopLevel(_grid)?.FocusManager?.GetFocusedElement();
            _setOpen(true);
        }
    }

    /// <summary>The inspector was opened some other way (a key, a tab): remember where focus was, for Escape.</summary>
    public void NoteOpened()
    {
        if (IsSheet && _opener is null)
        {
            _opener = TopLevel.GetTopLevel(_grid)?.FocusManager?.GetFocusedElement();
        }
    }

    public void CloseSheet()
    {
        IInputElement? opener = _opener;
        _opener = null;
        _setOpen(false);
        if (opener is Visual { IsEffectivelyVisible: true } && opener.Focusable)
        {
            opener.Focus();
        }
        else
        {
            _window?.Focus();
        }
    }

    /// <summary>Lays the inspector out for the current window width, open state and shared width.</summary>
    public void Apply()
    {
        bool sheet = WindowWidth < Breakpoint;
        if (sheet != IsSheet)
        {
            IsSheet = sheet;

            // Crossing into the sheet: it waits to be opened by a record, so the narrow layout starts clear.
            if (sheet && _isOpen())
            {
                _setOpen(false);
            }
        }

        bool open = _isOpen();
        if (!open)
        {
            // However it closed, the next opening remembers its own opener.
            _opener = null;
        }

        ColumnDefinition column = _grid.ColumnDefinitions[_column];
        _inspector.Classes.Set("sheet", sheet);
        if (sheet)
        {
            column.MinWidth = 0;
            column.Width = new GridLength(0);
            Grid.SetColumn(_inspector, 0);
            Grid.SetColumnSpan(_inspector, _grid.ColumnDefinitions.Count);
            _inspector.HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Right;
            _inspector.Width = SheetWidth;
            _inspector.ZIndex = 10;
            _splitter.IsVisible = false;
            bool arriving = open && !_inspector.IsVisible;
            _inspector.IsVisible = open;
            if (arriving)
            {
                // The sheet arrives with the panel role: a motion-shift slide in from the right.
                _ = App.Motion.PanelInAsync(_inspector, CancellationToken.None);
            }

            return;
        }

        Grid.SetColumn(_inspector, _column);
        Grid.SetColumnSpan(_inspector, 1);
        _inspector.HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Stretch;
        _inspector.Width = double.NaN;
        _inspector.ZIndex = 0;
        _inspector.IsVisible = open;
        _splitter.IsVisible = open;
        column.MinWidth = open ? AppSettings.MinimumInspectorWidth : 0;
        column.MaxWidth = Math.Max(AppSettings.MinimumInspectorWidth, WindowWidth / 2);
        column.Width = new GridLength(open ? Math.Min(_shell?.InspectorWidth ?? AppSettings.DefaultInspectorWidth, column.MaxWidth) : 0);
    }

    /// <summary>The window's width; before its first layout (a review opened at start), the width it asked for.</summary>
    private double WindowWidth => _window switch
    {
        null => Breakpoint,
        { Bounds.Width: > 0 } window => window.Bounds.Width,
        { Width: var asked } when !double.IsNaN(asked) => asked,
        _ => Breakpoint,
    };

    private void Attach()
    {
        _window = _grid.FindAncestorOfType<Window>();
        _shell = _window?.DataContext as MainWindowViewModel;
        if (_window is not null)
        {
            _window.SizeChanged += OnWindowSizeChanged;
        }

        if (_shell is not null)
        {
            _shell.PropertyChanged += OnShellPropertyChanged;
        }

        Attached.Add(this);
        Apply();
    }

    private void Detach()
    {
        if (_window is not null)
        {
            _window.SizeChanged -= OnWindowSizeChanged;
        }

        if (_shell is not null)
        {
            _shell.PropertyChanged -= OnShellPropertyChanged;
        }

        Attached.Remove(this);
        (_window, _shell) = (null, null);
    }

    private void OnWindowSizeChanged(object? sender, SizeChangedEventArgs e) => Apply();

    private void OnShellPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MainWindowViewModel.InspectorWidth))
        {
            Apply();
        }
    }
}
