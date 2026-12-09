using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Lumen.App.ViewModels;

namespace Lumen.App.Views;

/// <summary>The hover card; the signature's runs are coloured from the <c>Code.Syntax.*</c> tokens.</summary>
public partial class HoverCardView : UserControl
{
    public HoverCardView()
    {
        InitializeComponent();
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        TextBlock signature = this.FindControl<TextBlock>("Signature")!;
        signature.Inlines?.Clear();
        if (DataContext is not HoverCardViewModel hover)
        {
            return;
        }

        signature.Inlines ??= [];
        foreach (SignatureRun run in hover.Signature)
        {
            Run inline = new Run(run.Text);
            inline[!TextElement.ForegroundProperty] = this.GetResourceObservable(run.Token).ToBinding();
            signature.Inlines.Add(inline);
        }
    }
}
