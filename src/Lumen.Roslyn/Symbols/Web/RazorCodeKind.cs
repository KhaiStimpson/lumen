namespace Lumen.Roslyn.Symbols.Web;

/// <summary>What a piece of a view's C# becomes in its projection.</summary>
internal enum RazorCodeKind
{
    /// <summary>C# copied as it is (a code block's statements, a control-flow header, a closing brace).</summary>
    Chunk,

    /// <summary>An expression whose value is written (<c>@Model.Name</c>, <c>@(a + b)</c>, a C# attribute value).</summary>
    Expression,

    /// <summary>A tag helper's model expression (<c>asp-for="Input.Email"</c>): a lambda over the model.</summary>
    ModelExpression,

    /// <summary>Text the projection needs where markup stood (a template <c>@&lt;p&gt;…&lt;/p&gt;</c> becomes <c>null</c>).</summary>
    Literal,
}
