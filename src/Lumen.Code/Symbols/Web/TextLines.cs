namespace Lumen.Code.Symbols.Web;

/// <summary>Line starts of a text: offsets to 1-based lines and 0-based UTF-16 columns and back.</summary>
internal sealed class TextLines
{
    private readonly string _text;
    private readonly List<int> _starts = [0];

    public TextLines(string text)
    {
        _text = text;
        for (int i = 0; i < text.Length; i++)
        {
            if (text[i] == '\n')
            {
                _starts.Add(i + 1);
            }
        }
    }

    public int Count => _starts.Count;

    public (int Line, int Column) Position(int offset)
    {
        offset = Math.Clamp(offset, 0, _text.Length);
        int index = _starts.BinarySearch(offset);
        if (index < 0)
        {
            index = ~index - 1;
        }

        return (index + 1, offset - _starts[index]);
    }

    /// <summary>The offset of a 1-based line and 0-based column, clamped to the line; -1 when the line doesn't exist.</summary>
    public int Offset(int line, int column)
    {
        if (line < 1 || line > _starts.Count)
        {
            return -1;
        }

        int start = _starts[line - 1];
        int end = LineEnd(line);
        return start + Math.Clamp(column, 0, end - start);
    }

    /// <summary>The offset where a line's text ends (before its line break).</summary>
    public int LineEnd(int line)
    {
        int end = line < _starts.Count ? _starts[line] - 1 : _text.Length;
        if (end > _starts[line - 1] && end - 1 < _text.Length && end > 0 && _text[end - 1] == '\r')
        {
            end--;
        }

        return Math.Max(end, _starts[line - 1]);
    }

    /// <summary>The start of a line: a bundle's one line is too much to copy for every name on it.</summary>
    public string LineText(int line, int max) => line < 1 || line > _starts.Count ? "" : _text[_starts[line - 1]..Math.Min(LineEnd(line), _starts[line - 1] + max)];

    public string LineText(int line) => line < 1 || line > _starts.Count ? "" : _text[_starts[line - 1]..LineEnd(line)];
}
