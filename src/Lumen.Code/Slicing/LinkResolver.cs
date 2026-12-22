using System.Text.RegularExpressions;
using Lumen.Code.Slicing.Links;
using static Lumen.Code.Slicing.Links.BuildOutputLinks;
using static Lumen.Code.Slicing.Links.CSharpEdges;
using static Lumen.Code.Slicing.Links.PageResolution;
using static Lumen.Code.Slicing.Links.RazorEdges;
using static Lumen.Code.Slicing.Links.ScriptEdges;
using static Lumen.Code.Slicing.Links.StyleEdges;
using static Lumen.Code.Slicing.Links.TypeScriptEdges;
using static Lumen.Code.Slicing.Links.WebFormsEdges;

namespace Lumen.Code.Slicing;

/// <summary>
/// Builds the <see cref="LinkGraph"/>: C# edges (injection, interface → single implementation, <c>[FromServices]</c>,
/// DbSet use, references, tests), Razor edges (page model, partials, view components, tag helpers, scripts, page links,
/// form handlers), script edges (AJAX to handlers, <c>#id</c> selectors) and WebForms pairing. Every edge carries its
/// reason in words. Anything ambiguous is a possible link and never makes membership.
/// </summary>
public static partial class LinkResolver
{
    public static LinkGraph Build(RepositoryIndex index)
    {
        List<Link> links = new();
        Names resolver = new(index);
        List<PageRoute> pages = PageRoutes(index);
        foreach (CSharpFile file in index.CSharp.Values)
        {
            CSharpLinks(index, resolver, file, pages, links);
        }

        foreach (RazorFile view in index.Razor.Values)
        {
            RazorLinks(index, resolver, view, pages, links);
            LayoutLinks(index, view, links);
        }

        HostHandlerLinks(index, pages, links);

        // WebForms first: a master page's scripts are site-wide, which the script links need to know.
        foreach (WebFormsFile form in index.WebForms.Values)
        {
            WebFormsLinks(index, form, links);
        }

        BuildLinks(index, links);
        CollocatedLinks(index, links);
        ScriptLinks(index, pages, links);
        StyleLinks(index, links);
        EndpointLinks(index, resolver, links);
        TypeScriptLinks(index, links);

        return new LinkGraph(index, links);
    }

    /// <summary>A member a request enters through: a Razor Pages handler, or a controller's public action.</summary>
    public static bool IsEntryMember(TypeInfo type, MemberInfo member) =>
        IsHandler(member.Name) || (type.IsController && member is { Kind: "method", IsPublic: true } && !member.Attributes.Contains("NonAction"));

    public static bool IsDbContext(TypeInfo type) => type.DerivesFrom("DbContext") || type.DerivesFrom("IdentityDbContext") || type.DbSets.Count > 0;

    /// <summary>Razor Pages handlers: OnGet, OnPostSave, OnPostSaveAsync…</summary>
    public static bool IsHandler(string member) => HandlerName().IsMatch(member);

    /// <summary>"OnPostSaveAsync" → ("Post", "Save"); "OnGet" → ("Get", "").</summary>
    public static (string Verb, string Name) HandlerParts(string member)
    {
        Match m = HandlerName().Match(member);
        return (m.Groups["verb"].Value, m.Groups["name"].Value);
    }

    [GeneratedRegex(@"^On(?<verb>Get|Post|Put|Delete|Patch)(?<name>[A-Z]\w*?)?(?:Async)?$")]
    private static partial Regex HandlerName();

    /// <summary>A page and its route: "/Orders/Edit" (route template stripped), with its .cshtml path.</summary>
    public sealed record PageRoute(string Route, string View, string? PageModel);
}
