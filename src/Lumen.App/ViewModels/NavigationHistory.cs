namespace Lumen.App.ViewModels;

/// <summary>Back and forward stacks, as a browser or Visual Studio keeps them: a new jump clears forward.</summary>
public sealed class NavigationHistory
{
    /// <summary>Past this many places the oldest are forgotten.</summary>
    public const int Capacity = 100;

    private readonly List<NavigationPlace> _back = [];
    private readonly List<NavigationPlace> _forward = [];

    public bool CanGoBack => _back.Count > 0;

    public bool CanGoForward => _forward.Count > 0;

    public NavigationPlace? BackTarget => _back.Count > 0 ? _back[^1] : null;

    public NavigationPlace? ForwardTarget => _forward.Count > 0 ? _forward[^1] : null;

    public IReadOnlyList<NavigationPlace> Back => _back;

    public IReadOnlyList<NavigationPlace> Forward => _forward;

    public event EventHandler? Changed;

    /// <summary>Remembers where the reader is before a jump. A place equal to the last one isn't repeated.</summary>
    public void Record(NavigationPlace from)
    {
        if (_back.Count > 0 && Same(_back[^1], from))
        {
            _forward.Clear();
            Changed?.Invoke(this, EventArgs.Empty);
            return;
        }

        _back.Add(from);
        if (_back.Count > Capacity)
        {
            _back.RemoveAt(0);
        }

        _forward.Clear();
        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Steps back: returns the place to go to, and keeps <paramref name="current"/> for forward.</summary>
    public NavigationPlace? GoBack(NavigationPlace? current) => Step(_back, _forward, current);

    public NavigationPlace? GoForward(NavigationPlace? current) => Step(_forward, _back, current);

    public void Clear()
    {
        _back.Clear();
        _forward.Clear();
        Changed?.Invoke(this, EventArgs.Empty);
    }

    private NavigationPlace? Step(List<NavigationPlace> from, List<NavigationPlace> to, NavigationPlace? current)
    {
        if (from.Count == 0)
        {
            return null;
        }

        NavigationPlace target = from[^1];
        from.RemoveAt(from.Count - 1);
        if (current is not null)
        {
            to.Add(current);
        }

        Changed?.Invoke(this, EventArgs.Empty);
        return target;
    }

    private static bool Same(NavigationPlace a, NavigationPlace b) =>
        a.Path == b.Path && a.IsSource == b.IsSource && a.SourceSide == b.SourceSide && a.Side == b.Side && a.Line == b.Line && Math.Abs(a.ScrollOffset - b.ScrollOffset) < 1;
}
