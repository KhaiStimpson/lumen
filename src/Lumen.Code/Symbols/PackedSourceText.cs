using System.Text;
using Microsoft.CodeAnalysis.Text;

namespace Lumen.Code.Symbols;

/// <summary>
/// A file's text as Roslyn reads it. A syntax tree keeps its text for as long as it lives and hardly looks at it once it is
/// parsed, so the characters are unpacked when they are read and let go again after.
/// </summary>
internal sealed class PackedSourceText(PackedText packed, string text, SourceHashAlgorithm checksumAlgorithm) : SourceText(checksumAlgorithm: checksumAlgorithm)
{
    private readonly WeakReference<string> _characters = new(text);

    public override Encoding Encoding => Encoding.UTF8;

    public override int Length => packed.Length;

    public override char this[int position] => Characters()[position];

    public override void CopyTo(int sourceIndex, char[] destination, int destinationIndex, int count) =>
        Characters().CopyTo(sourceIndex, destination, destinationIndex, count);

    public override string ToString(TextSpan span) => Characters().Substring(span.Start, span.Length);

    private string Characters()
    {
        if (!_characters.TryGetTarget(out string? characters))
        {
            characters = packed.ToString();
            _characters.SetTarget(characters);
        }

        return characters;
    }
}
