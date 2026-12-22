using Lumen.Code.Symbols.Web;
using Lumen.Code.TypeScript.Modules;

namespace Lumen.Code.TypeScript.Navigation;

/// <summary>One TypeScript, TSX or JSX file as names: what it declares, and every name it uses.</summary>
internal sealed class TsCodeFile(string path, string text, ModuleFile module)
{
    private TsName[] _names = [];

    public string Path { get; } = path;

    public string Text { get; } = text;

    public ModuleFile Module { get; } = module;

    public TextLines Lines { get; } = new(text);

    public List<TsSymbol> Symbols { get; } = [];

    /// <summary>In reading order. Two names share a place where one word is both: <c>{ orderId }</c> reads a prop and declares a variable.</summary>
    public IReadOnlyList<TsName> Names => _names;

    /// <summary>Texts that name another module, inside their quotes.</summary>
    public List<(int Start, int Length)> Specifiers { get; } = [];

    /// <summary>Calls, by where they end: where a request the slicer found is written.</summary>
    public Dictionary<int, TsCallSite> Calls { get; } = [];

    public Dictionary<string, TsSymbol> Values { get; } = new(StringComparer.Ordinal);

    public Dictionary<string, TsSymbol> Types { get; } = new(StringComparer.Ordinal);

    public void SetNames(List<TsName> names) => _names = [.. names.OrderBy(n => n.Start)];

    /// <summary>What the file declares under a name at its top; a type and a value may share one.</summary>
    public TsSymbol? TopLevel(string name, bool asType) =>
        (asType ? Types : Values).GetValueOrDefault(name) ?? (asType ? Values : Types).GetValueOrDefault(name);

    public IEnumerable<TsName> NamesFrom(int start)
    {
        for (int i = First(start); i < _names.Length && _names[i].Start == start; i++)
        {
            yield return _names[i];
        }
    }

    /// <summary>The names that start in a part of the file.</summary>
    public IEnumerable<TsName> NamesIn(int start, int end) => _names.Skip(First(start)).TakeWhile(n => n.Start < end);

    /// <summary>The names at an offset; a caret just after a name still means it.</summary>
    public IReadOnlyList<TsName> NamesAt(int offset)
    {
        List<TsName> at = Covering(n => offset >= n.Start && offset < n.End);
        return at.Count > 0 ? at : Covering(n => offset == n.End);

        List<TsName> Covering(Func<TsName, bool> covers)
        {
            // Names never overlap, so the ones near the offset are enough.
            int from = First(offset);
            while (from > 0 && _names[from - 1].End >= offset)
            {
                from--;
            }

            return [.. _names.Skip(from).TakeWhile(n => n.Start <= offset).Where(covers)];
        }
    }

    public TsSymbol? DeclaredAt(int offset) =>
        Symbols.Find(s => s.Name.Length > 0 && s.Places.Exists(p => offset >= p.Start && offset < p.Start + p.Length))
        ?? Symbols.Find(s => s.Name.Length > 0 && s.Places.Exists(p => offset == p.Start + p.Length));

    private int First(int start)
    {
        int low = 0;
        int high = _names.Length;
        while (low < high)
        {
            int middle = (low + high) / 2;
            if (_names[middle].Start < start)
            {
                low = middle + 1;
            }
            else
            {
                high = middle;
            }
        }

        return low;
    }
}

/// <param name="Start">What is called.</param>
/// <param name="Texts">The texts it is given, of which one may be an address.</param>
internal sealed record TsCallSite(int Start, int Length, IReadOnlyList<(int Start, int Length)> Texts);
