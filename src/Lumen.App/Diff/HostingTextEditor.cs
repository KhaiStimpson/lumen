using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.VisualTree;
using AvaloniaEdit;

namespace Lumen.App.Diff;

/// <summary>
/// TextEditor redirects focus to its TextArea whenever anything inside it gets focus, which would make text boxes in
/// inline review cards impossible to type into. Let hosted inputs keep focus.
/// </summary>
internal sealed class HostingTextEditor : TextEditor
{
    protected override Type StyleKeyOverride => typeof(TextEditor);

    protected override void OnGotFocus(FocusChangedEventArgs e)
    {
        // Inputs inside hosted cards (the comment box, buttons) keep their own focus, and so does an editor hosted in a
        // card (peek definition's small editor).
        if (e.Source is TextBox or Button
            || (e.Source is Visual source && source.FindAncestorOfType<TextEditor>(includeSelf: true) is { } owner && owner != this))
        {
            return;
        }

        base.OnGotFocus(e);
    }
}
