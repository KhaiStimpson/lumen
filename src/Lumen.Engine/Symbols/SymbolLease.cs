using Lumen.Code.Symbols;

namespace Lumen.Engine.Symbols;

/// <summary>One side's queries; its workspace stays for as long as this is held.</summary>
public sealed class SymbolLease : IDisposable
{
    private Action? _release;

    internal SymbolLease(CodeWorkspace workspace, SymbolChange change, Action release)
    {
        Queries = new SymbolQueries(workspace, change);
        _release = release;
    }

    public SymbolQueries Queries { get; }

    public void Dispose() => Interlocked.Exchange(ref _release, null)?.Invoke();
}
