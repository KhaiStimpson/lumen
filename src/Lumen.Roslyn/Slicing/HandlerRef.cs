namespace Lumen.Roslyn.Slicing;

/// <summary>
/// A page handler a view posts to or builds a URL for. <see cref="Page"/> is the <c>asp-page</c> or <c>Url.Page</c> page
/// ("/Contacts/Detail", "./Edit"); null means the page the view is rendered on; a value starting with <c>@</c> is chosen
/// at run time.
/// </summary>
public sealed record HandlerRef(string Handler, string? Page, int Line)
{
    public bool PageIsDynamic => Page is not null && Page.StartsWith('@');
}
