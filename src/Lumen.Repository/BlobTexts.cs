using System.Collections.Concurrent;
using System.Diagnostics.CodeAnalysis;
using System.Text;

namespace Lumen.Repository;

/// <summary>
/// The text of file contents somebody still holds, by git's own id for them. Slicing, symbols and triage each read much
/// the same files, and the merge-base, an earlier head and the next pull request share most of theirs with a head
/// already open: they all get the one string instead of a copy each. The strings are held weakly, so this keeps nothing
/// in memory by itself.
/// </summary>
internal sealed class BlobTexts
{
    private const int SmallestPrune = 4096;

    private readonly ConcurrentDictionary<string, WeakReference<string>> _texts = new(StringComparer.Ordinal);
    private int _pruneAt = SmallestPrune;

    /// <summary>One for the process: an id names the same contents in every clone.</summary>
    public static BlobTexts Shared { get; } = new();

    public int Count => _texts.Count;

    public bool TryGet(string blobId, [NotNullWhen(true)] out string? text)
    {
        text = null;
        return _texts.TryGetValue(blobId, out WeakReference<string>? held) && held.TryGetTarget(out text);
    }

    /// <summary>The text to use for this content: the one already in use, or <paramref name="text"/> from now on.</summary>
    public string Share(string blobId, string text)
    {
        WeakReference<string> mine = new(text);
        string? inUse = null;
        _texts.AddOrUpdate(blobId, mine, (_, held) => held.TryGetTarget(out inUse) ? held : mine);
        if (_texts.Count > Volatile.Read(ref _pruneAt))
        {
            Prune();
        }

        return inUse ?? text;
    }

    /// <summary>
    /// The text of a file's bytes, decoded as <see cref="File.ReadAllText(string)"/> decodes a file: UTF-8 unless a byte
    /// order mark says otherwise, and no byte order mark in the text.
    /// </summary>
    public static string Decode(byte[] bytes, int count)
    {
        ReadOnlySpan<byte> content = bytes.AsSpan(0, count);
        if (content.StartsWith((ReadOnlySpan<byte>)[0xEF, 0xBB, 0xBF]))
        {
            return Encoding.UTF8.GetString(content[3..]);
        }

        // Every other byte order mark starts with one of these, none of which can start a character in UTF-8 or appears in
        // text; the reader works out which mark it is.
        if (content is [0xFE or 0xFF or 0x00, ..])
        {
            using StreamReader reader = new(new MemoryStream(bytes, 0, count), Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
            return reader.ReadToEnd();
        }

        return Encoding.UTF8.GetString(content);
    }

    /// <summary>Forgets contents nobody holds any more, once the ids have doubled since the last time.</summary>
    private void Prune()
    {
        foreach (KeyValuePair<string, WeakReference<string>> entry in _texts)
        {
            if (!entry.Value.TryGetTarget(out _))
            {
                _texts.TryRemove(entry);
            }
        }

        Volatile.Write(ref _pruneAt, Math.Max(SmallestPrune, _texts.Count * 2));
    }
}
