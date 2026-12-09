namespace Lumen.App.Diff.Outline;

/// <summary>What a structural range is. Types and members name the sticky header; every multi-line range can fold.</summary>
public enum StructureKind
{
    Namespace,

    /// <summary>A class, struct, interface, record or enum; in a style sheet, a rule; in Razor, an <c>@code</c> block.</summary>
    Type,

    /// <summary>A method, constructor, property, function or arrow function.</summary>
    Member,

    /// <summary>Any other braced block (control flow, object literals, <c>@media</c>).</summary>
    Block,

    /// <summary><c>#region</c> … <c>#endregion</c>.</summary>
    Region,

    /// <summary>A multi-line comment or a run of documentation comment lines.</summary>
    Comment,

    /// <summary>A run of <c>using</c> or <c>import</c> lines.</summary>
    Imports,

    /// <summary>A Razor or HTML element whose body spans lines.</summary>
    Markup,
}
