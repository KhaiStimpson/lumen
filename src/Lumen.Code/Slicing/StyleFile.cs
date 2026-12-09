namespace Lumen.Roslyn.Slicing;

/// <summary>
/// One stylesheet (.css, .scss, .sass, .less): what it imports and the element ids its selectors name. Read with
/// patterns, not a Sass compiler.
/// </summary>
public sealed record StyleFile(string Path)
{
    /// <summary><c>@use</c>, <c>@forward</c> and <c>@import</c> targets as written ("variables", "../base/_mixins.scss").</summary>
    public IReadOnlyList<MarkupRef> Imports { get; init; } = [];

    /// <summary><c>#id</c> in selectors (never in declarations, so <c>color: #fff</c> is not one).</summary>
    public IReadOnlyList<MarkupRef> IdSelectors { get; init; } = [];

    /// <summary>A Sass partial (<c>_name.scss</c>): compiled only into the stylesheets that import it.</summary>
    public bool IsPartial => System.IO.Path.GetFileName(Path).StartsWith('_') && IsSass;

    public bool IsSass => System.IO.Path.GetExtension(Path).ToLowerInvariant() is ".scss" or ".sass";
}
