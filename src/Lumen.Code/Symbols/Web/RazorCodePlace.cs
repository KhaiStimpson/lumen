namespace Lumen.Roslyn.Symbols.Web;

/// <summary>Where a piece of C# goes: the render method's body, or the class (<c>@functions</c>, <c>@code</c>).</summary>
internal enum RazorCodePlace
{
    Body,
    Members,
}
