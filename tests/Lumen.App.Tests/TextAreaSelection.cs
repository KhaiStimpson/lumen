using AvaloniaEdit.Editing;

namespace Lumen.App.Tests;

internal static class TextAreaSelection
{
    /// <summary>
    /// Selects the way a reader does, with the caret at the end of the selection. After a caret move AvaloniaEdit
    /// queues a check that clears any selection the caret is outside of, so a selection set on its own can vanish a
    /// frame later, or not, depending on how fast the machine is.
    /// </summary>
    public static void SelectLikeAReader(this TextArea area, int start, int end)
    {
        area.Caret.Offset = end;
        area.Selection = Selection.Create(area, start, end);
    }
}
