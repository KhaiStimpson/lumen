using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Security.Cryptography;

namespace Lumen.Code.Slicing;

/// <summary>
/// Parsed files keyed by path and a hash of their content, shared across commits so building the index for a new head
/// only parses what changed. Bounded by how much source the parsed files came from, which their size follows; the ones
/// used longest ago go first.
/// </summary>
public sealed class ParsedFileCache(long capacityChars = 100_000_000)
{
    /// <summary>What an entry counts for on top of its source, so that very many tiny files are bounded too.</summary>
    private const int EntryChars = 500;

    private readonly Dictionary<(string Path, UInt128 Hash), Entry> _parsed = [];
    private readonly Lock _gate = new();
    private long _chars;
    private long _uses;

    public int Hits { get; private set; }

    public int Misses { get; private set; }

    public object? GetOrParse(string path, string text, Func<string, string, object?> parse)
    {
        (string path, UInt128) key = (path, Hash(text));
        lock (_gate)
        {
            if (_parsed.TryGetValue(key, out Entry? hit))
            {
                Hits++;
                hit.LastUse = _uses++;
                return hit.Parsed;
            }
        }

        object? parsed = parse(path, text);
        lock (_gate)
        {
            Misses++;

            // Not read (its parser gave up, or couldn't start) isn't what the file holds: next time may go better.
            Entry entry = new(parsed, text.Length + EntryChars) { LastUse = _uses++ };
            if (parsed is not null && _parsed.TryAdd(key, entry))
            {
                _chars += entry.Chars;
            }
        }

        return parsed;
    }

    /// <summary>
    /// Drops what doesn't fit. Called once an index is built rather than for each file: dropping during a build would,
    /// in a repository bigger than the cache, throw out each file just before it is asked for.
    /// </summary>
    public void Trim()
    {
        lock (_gate)
        {
            if (_chars <= capacityChars)
            {
                return;
            }

            foreach (((string, UInt128) key, Entry entry) in _parsed.OrderBy(p => p.Value.LastUse).ToList())
            {
                _parsed.Remove(key);
                _chars -= entry.Chars;
                if (_chars <= capacityChars)
                {
                    break;
                }
            }

            _parsed.TrimExcess();
        }
    }

    private static UInt128 Hash(string text)
    {
        Span<byte> hash = stackalloc byte[SHA256.HashSizeInBytes];
        SHA256.HashData(MemoryMarshal.AsBytes(text.AsSpan()), hash);
        return BinaryPrimitives.ReadUInt128LittleEndian(hash);
    }

    private sealed class Entry(object? parsed, int chars)
    {
        public object? Parsed { get; } = parsed;

        public int Chars { get; } = chars;

        public long LastUse { get; set; }
    }
}
