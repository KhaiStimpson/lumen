using System.Globalization;
using Lumen.App.Diff;

namespace Lumen.App.ViewModels;

/// <summary>
/// A place the reader was (docs/code-area.md, part 3 item 5): the file, whether it was a changed file's diff or a
/// read-only source view, the side and line at the caret, the exact scroll offset and whether the full file was shown,
/// so going back lands exactly where they left.
/// </summary>
public sealed record NavigationPlace(string Path, bool IsSource, LineSide Side, int Line, int Column, double ScrollOffset, bool FullFile, int DocumentLine)
{
    public string FileName => Path[(Path.LastIndexOf('/') + 1)..];

    /// <summary>"InvoiceService.cs line 28" (or "… base line 12").</summary>
    public string Label => Line > 0
        ? string.Create(CultureInfo.InvariantCulture, $"{FileName} {(Side == LineSide.Left ? "base line" : "line")} {Line}")
        : FileName;
}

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

        var target = from[^1];
        from.RemoveAt(from.Count - 1);
        if (current is not null)
        {
            to.Add(current);
        }

        Changed?.Invoke(this, EventArgs.Empty);
        return target;
    }

    private static bool Same(NavigationPlace a, NavigationPlace b) =>
        a.Path == b.Path && a.IsSource == b.IsSource && a.Side == b.Side && a.Line == b.Line && Math.Abs(a.ScrollOffset - b.ScrollOffset) < 1;
}
