using static Lumen.Roslyn.Slicing.Links.ViewResolution;

namespace Lumen.Roslyn.Slicing.Links;

internal static class WebFormsEdges
{
    internal static void WebFormsLinks(RepositoryIndex index, WebFormsFile form, List<Link> links)
    {
        string name = Path.GetFileName(form.Path);
        Lookups lookups = Lookups.For(index);

        // CodeBehind="Default.aspx.cs" is beside the page: another folder's Default.aspx.cs is never it.
        string? codeBehind = form.CodeBehind is { } cb && ResolveVirtual(index, form.Path, cb) is { } found && index.CSharp.ContainsKey(found)
            ? found
            : index.CSharp.ContainsKey(form.Path + ".cs") ? form.Path + ".cs" : null;
        if (codeBehind is not null)
        {
            links.Add(new Link(form.Path, codeBehind, EdgeKind.PageModel, $"`{name}` has its code-behind in `{Path.GetFileName(codeBehind)}`"));
            links.Add(new Link(codeBehind, form.Path, EdgeKind.PageModel, $"`{Path.GetFileName(codeBehind)}` is the code-behind of `{name}`"));
            if (lookups.PathAt(codeBehind[..^".cs".Length] + ".designer.cs") is { } d)
            {
                links.Add(new Link(form.Path, d, EdgeKind.PageModel, $"`{name}` has its designer file `{Path.GetFileName(d)}`"));
            }
        }

        if (form.MasterPage is { } master && ResolveVirtual(index, form.Path, master) is { } masterPath && masterPath != form.Path)
        {
            links.Add(new Link(form.Path, masterPath, EdgeKind.Layout, $"`{name}` uses master page `{Path.GetFileName(masterPath)}`", form.MasterPageLine));
        }

        foreach (MarkupRef register in form.Registers)
        {
            if (ResolveVirtual(index, form.Path, register.Value) is { } target && index.WebForms.ContainsKey(target))
            {
                links.Add(new Link(form.Path, target, EdgeKind.Partial, $"`{name}` registers control `{Path.GetFileName(target)}`", register.Line));
            }
        }

        foreach (MarkupRef script in form.Scripts)
        {
            if (ResolveVirtual(index, form.Path, script.Value) is { } target)
            {
                links.Add(new Link(form.Path, target, form.Path.EndsWith(".master", StringComparison.OrdinalIgnoreCase) ? EdgeKind.SiteWide : EdgeKind.Script,
                    $"`{name}` loads `{Path.GetFileName(target)}`", script.Line));
            }
        }
    }

    /// <summary>
    /// A WebForms path as ASP.NET reads it, without knowing the application root: "~/Controls/Header.ascx" and
    /// "/Scripts/app.js" end with that path under some folder (the one in the page's own project when two match);
    /// "Header.ascx" and "../js/app.js" are relative to the page's folder. A file whose name merely ends the same way
    /// ("PageHeader.ascx") never matches. Query strings and absolute URLs are ignored.
    /// </summary>
    internal static string? ResolveVirtual(RepositoryIndex index, string from, string reference)
    {
        string clean = reference.Split('?', '#')[0].Trim().Replace('\\', '/');
        if (clean.Length == 0 || clean.Contains("://", StringComparison.Ordinal) || clean.StartsWith("//", StringComparison.Ordinal) || clean.Contains("<%", StringComparison.Ordinal))
        {
            return null;
        }

        Lookups lookups = Lookups.For(index);
        if (clean.StartsWith('~') || clean.StartsWith('/'))
        {
            string suffix = "/" + clean.TrimStart('~', '/');
            List<string> matches = lookups.PathsNamed(Path.GetFileName(clean)).Where(p => ("/" + p).EndsWith(suffix, StringComparison.OrdinalIgnoreCase)).ToList();
            if (matches.Count <= 1)
            {
                return matches.FirstOrDefault();
            }

            int best = matches.Max(m => CommonPrefix(m, from));
            List<string> closest = matches.Where(m => CommonPrefix(m, from) == best).ToList();
            return closest.Count == 1 ? closest[0] : null;
        }

        string dir = Path.GetDirectoryName(from)?.Replace('\\', '/') ?? "";
        return lookups.PathAt(Normalize(dir.Length == 0 ? clean : dir + "/" + clean));
    }

    internal static int CommonPrefix(string a, string b)
    {
        int i = 0;
        while (i < a.Length && i < b.Length && a[i] == b[i])
        {
            i++;
        }

        return i;
    }
}
