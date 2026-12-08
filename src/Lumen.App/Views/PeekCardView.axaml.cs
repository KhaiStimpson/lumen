using Avalonia.Controls;
using Avalonia.Threading;
using Lumen.App.Diff;
using Lumen.App.ViewModels;

namespace Lumen.App.Views;

/// <summary>The peek card: fills its small editor and lands on the definition's name.</summary>
public partial class PeekCardView : UserControl
{
    public PeekCardView()
    {
        InitializeComponent();
    }

    public DiffEditor Editor => this.FindControl<DiffEditor>("PeekEditor")!;

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (DataContext is not PeekViewModel peek)
        {
            return;
        }

        Editor.Diff = peek.Document;
        Editor.Symbols = peek.Symbols;
    }

    protected override void OnLoaded(Avalonia.Interactivity.RoutedEventArgs e)
    {
        base.OnLoaded(e);
        if (DataContext is PeekViewModel peek)
        {
            // Once laid out, the definition sits near the top of the small editor with its name selected.
            Dispatcher.UIThread.Post(
                () => _ = Editor.RevealSymbolAsync(peek.TargetDocumentLine, peek.Target.Column, peek.Target.Length, null),
                DispatcherPriority.Background);
        }
    }
}
