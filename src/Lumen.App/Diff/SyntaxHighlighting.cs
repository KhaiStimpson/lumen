using Avalonia.VisualTree;
using AvaloniaEdit;
using AvaloniaEdit.TextMate;

namespace Lumen.App.Diff;

/// <summary>
/// TextMate's colours for one editor, running only while the editor is in the window and has text. TextMate reads a
/// document on a worker that takes a thread-pool thread and holds the editor until it is told to stop; an editor on a
/// card that merely goes away would keep both for good, and with them the review the card belongs to.
/// </summary>
internal sealed class SyntaxHighlighting
{
    private readonly TextEditor _editor;
    private TextMate.Installation? _running;
    private string? _path;

    public SyntaxHighlighting(TextEditor editor)
    {
        _editor = editor;

        // Its own place among the editor's transformers, kept from run to run: what is added after it paints over it.
#pragma warning disable CA2000 // Lives and goes with the editor: disposing only takes its handler off the editor's own view.
        editor.TextArea.TextView.LineTransformers.Add(new TextMateColoringTransformer(editor.TextArea.TextView, null));
#pragma warning restore CA2000
        editor.AttachedToVisualTree += (_, _) => StartIfNeeded();
        editor.DetachedFromVisualTree += (_, _) => Stop();
        editor.DocumentChanged += (_, _) => StartIfNeeded();
        editor.ActualThemeVariantChanged += (_, _) => ApplyTheme();
    }

    public bool IsRunning => _running is not null;

    /// <summary>Colours the document as the language <paramref name="path"/>'s extension names, or not at all.</summary>
    public void SetLanguage(string? path)
    {
        _path = path;
        if (_running is { } running)
        {
            SyntaxThemes.SetLanguage(running, path);
        }
    }

    private void StartIfNeeded()
    {
        if (_running is not null || !_editor.IsAttachedToVisualTree() || _editor.Document is not { TextLength: > 0 })
        {
            return;
        }

        _running = SyntaxThemes.Install(_editor);
        ApplyTheme();
        SyntaxThemes.SetLanguage(_running, _path);
    }

    private void Stop()
    {
        _running?.Dispose();
        _running = null;
    }

    private void ApplyTheme()
    {
        if (_running is { } running)
        {
            SyntaxThemes.Apply(running, _editor);
        }
    }
}
