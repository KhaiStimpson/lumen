using System.Collections;
using System.Diagnostics.CodeAnalysis;

namespace Lumen.Code.Symbols;

/// <summary>Texts by path, each unpacked when it is read and not kept: ask for one at a time.</summary>
internal sealed class PackedTexts(IReadOnlyDictionary<string, PackedText> packed) : IReadOnlyDictionary<string, string>
{
    public int Count => packed.Count;

    public IEnumerable<string> Keys => packed.Keys;

    public IEnumerable<string> Values => packed.Values.Select(text => text.ToString());

    public string this[string key] => packed[key].ToString();

    public bool ContainsKey(string key) => packed.ContainsKey(key);

    public bool TryGetValue(string key, [MaybeNullWhen(false)] out string value)
    {
        value = packed.TryGetValue(key, out PackedText? text) ? text.ToString() : null;
        return value is not null;
    }

    public IEnumerator<KeyValuePair<string, string>> GetEnumerator() => packed.Select(kv => KeyValuePair.Create(kv.Key, kv.Value.ToString())).GetEnumerator();

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
}
