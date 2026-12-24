using System.Buffers;
using System.IO.Compression;
using System.Runtime.InteropServices;

namespace Lumen.Code.Symbols;

/// <summary>
/// A file's text, compressed to about a seventh of the string. A workspace holds every file of a repository and a review
/// reads few of them; unpacking one takes some microseconds.
/// </summary>
internal sealed class PackedText
{
    // Quality 1 is the fastest that is worth having; a window of 256 KB covers nearly every source file.
    private const int Quality = 1;
    private const int Window = 18;

    private readonly byte[] _packed;

    private PackedText(byte[] packed, int length)
    {
        _packed = packed;
        Length = length;
    }

    /// <summary>How many characters the text has.</summary>
    public int Length { get; }

    public static PackedText Of(string text)
    {
        // The UTF-16 itself is packed, so any string comes back exactly, half a surrogate pair included.
        ReadOnlySpan<byte> bytes = MemoryMarshal.AsBytes(text.AsSpan());
        byte[] buffer = ArrayPool<byte>.Shared.Rent(BrotliEncoder.GetMaxCompressedLength(bytes.Length));
        try
        {
            return BrotliEncoder.TryCompress(bytes, buffer, out int written, Quality, Window)
                ? new PackedText(buffer[..written], text.Length)
                : throw new InvalidOperationException("The text couldn't be packed.");
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    public override string ToString() => string.Create(Length, _packed, static (text, packed) =>
    {
        Span<byte> bytes = MemoryMarshal.AsBytes(text);
        if (!BrotliDecoder.TryDecompress(packed, bytes, out int written) || written != bytes.Length)
        {
            throw new InvalidOperationException("The text couldn't be unpacked.");
        }
    });
}
