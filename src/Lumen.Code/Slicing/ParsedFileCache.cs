namespace Lumen.Code.Slicing;

/// <summary>
/// Parsed files keyed by path and a hash of their content, shared across commits so building the index for a new head
/// only parses what changed. Bounded: the oldest entries go first.
/// </summary>
public sealed class ParsedFileCache(int capacity = 50_000)
{
    private readonly Dictionary<(string Path, string Hash), object?> _parsed = [];
    private readonly Queue<(string, string)> _order = new();
    private readonly Lock _gate = new();

    public int Hits { get; private set; }

    public int Misses { get; private set; }

    public object? GetOrParse(string path, string text, Func<string, string, object?> parse)
    {
        (string path, string) key = (path, Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(text))));
        lock (_gate)
        {
            if (_parsed.TryGetValue(key, out object? hit))
            {
                Hits++;
                return hit;
            }
        }

        object? parsed = parse(path, text);
        lock (_gate)
        {
            Misses++;

            // Not read (its parser gave up, or couldn't start) isn't what the file holds: next time may go better.
            if (parsed is not null && _parsed.TryAdd(key, parsed))
            {
                _order.Enqueue(key);
                while (_order.Count > capacity)
                {
                    _parsed.Remove(_order.Dequeue());
                }
            }
        }

        return parsed;
    }
}
