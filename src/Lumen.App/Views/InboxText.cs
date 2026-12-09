using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Media;
using Lumen.App.ViewModels;

namespace Lumen.App.Views;

/// <summary>A row title with the filter's free-text words marked (a quiet fill and an underline, never colour alone).</summary>
public static class InboxText
{
    public static readonly AttachedProperty<IReadOnlyList<TitlePart>?> PartsProperty =
        AvaloniaProperty.RegisterAttached<TextBlock, IReadOnlyList<TitlePart>?>("Parts", typeof(InboxText));

    static InboxText() => PartsProperty.Changed.AddClassHandler<TextBlock>((block, e) => Render(block, e.NewValue as IReadOnlyList<TitlePart>));

    public static void SetParts(TextBlock block, IReadOnlyList<TitlePart>? value) => block.SetValue(PartsProperty, value);

    public static IReadOnlyList<TitlePart>? GetParts(TextBlock block) => block.GetValue(PartsProperty);

    private static void Render(TextBlock block, IReadOnlyList<TitlePart>? parts)
    {
        block.Inlines ??= [];
        block.Inlines.Clear();
        foreach (TitlePart part in parts ?? [])
        {
            Run run = new Run(part.Text);
            if (part.IsMatch)
            {
                run.TextDecorations = TextDecorations.Underline;
                run.Classes.Add("match");
                run.Bind(TextElement.BackgroundProperty, block.GetResourceObservable("Surface.Active"));
            }

            block.Inlines.Add(run);
        }
    }
}
