namespace Lumen.App.ViewModels;

/// <summary>
/// One term of an inbox query: <c>checks:failing,pending</c> (alternatives, any may match), <c>-author:bot</c>
/// (excluded) or a free-text word (<see cref="Key"/> empty).
/// </summary>
public sealed record QueryTerm(string Key, IReadOnlyList<string> Values, bool Negated)
{
    public bool IsText => Key.Length == 0;

    /// <summary>A key with no value yet ("checks:" while typing) filters nothing.</summary>
    public bool IsEmpty => Values.Count == 0;

    public override string ToString() => IsText
        ? (Negated ? "-" : "") + Quote(Values.Count == 0 ? "" : Values[0])
        : $"{(Negated ? "-" : "")}{Key}:{string.Join(',', Values.Select(Quote))}";

    private static string Quote(string value) => value.Contains(' ', StringComparison.Ordinal) ? $"\"{value}\"" : value;
}
