namespace Lumen.Code.TypeScript.Modules;

/// <summary>Specifiers a config sends elsewhere.</summary>
/// <param name="Pattern">Up to its one <c>*</c>, or the whole of it.</param>
/// <param name="Suffix">What follows the <c>*</c>; null when there is none and only the exact specifier matches.</param>
/// <param name="Targets">Repository paths to try in order; a <c>*</c> in one stands for what matched.</param>
internal sealed record PathAlias(string Pattern, string? Suffix, IReadOnlyList<string> Targets)
{
    /// <summary>What the <c>*</c> stands for in <paramref name="specifier"/> (empty without one), or null when it doesn't match.</summary>
    public string? Match(string specifier)
    {
        if (Suffix is null)
        {
            return specifier == Pattern ? "" : null;
        }

        return specifier.Length >= Pattern.Length + Suffix.Length && specifier.StartsWith(Pattern, StringComparison.Ordinal) && specifier.EndsWith(Suffix, StringComparison.Ordinal)
            ? specifier[Pattern.Length..(specifier.Length - Suffix.Length)]
            : null;
    }
}
