using System.Text.Json.Nodes;
using Lumen.Domain;

namespace Lumen.Code.Slicing.Report;

/// <summary>
/// The check every export runs before anything is written. Two layers:
/// <list type="number">
/// <item>No name from the repository or the change (type, member, file, folder, namespace, id, route, script, the
/// repository and branch names, the clone path) may appear, unless it is on the allowlist or is a report word.</item>
/// <item>Every word in the report must be a report word, an allowlisted name, a stand-in or a number, so a name the
/// index never saw (a commit message, an author) can't slip through either.</item>
/// </list>
/// Case is ignored. Either failure names the field at fault.
/// </summary>
public static class ReportLeakCheck
{
    /// <summary>Name-like tokens of the repository at head, the change and the slicer's output, by what they are.</summary>
    public static Dictionary<string, string> RepositoryTokens(RepositoryIndex index, IEnumerable<string> changedPaths, SliceResult? result, IEnumerable<string> extra)
    {
        Dictionary<string, string> tokens = new(StringComparer.OrdinalIgnoreCase);
        void Add(string? text, string what)
        {
            if (string.IsNullOrEmpty(text))
            {
                return;
            }

            foreach (string token in ReportAllowlist.TokensOf(text))
            {
                tokens.TryAdd(token, what);
            }
        }

        foreach (string path in index.AllPaths.Concat(changedPaths))
        {
            string[] segments = path.Split('/');
            foreach (string folder in segments[..^1])
            {
                Add(folder, "a folder name");
            }

            Add(segments[^1], "a file name");
        }

        foreach (CSharpFile file in index.CSharp.Values)
        {
            Add(file.Namespace, "a namespace");
            file.Usings.Concat(file.GlobalUsings).ToList().ForEach(u => Add(u, "a namespace"));
            file.PathLiterals.ToList().ForEach(l => Add(l, "a path in code"));
            file.MinimalApis.ToList().ForEach(r => Add(r.Route, "a route"));
            file.Registrations.ToList().ForEach(r => Add(r.Service + " " + r.Implementation, "a type name"));
            foreach (TypeInfo type in file.Types)
            {
                Add(type.Name, "a type name");
                Add(type.Namespace, "a namespace");
                type.Members.ToList().ForEach(m => Add(m.Name, "a member name"));
                type.BaseTypes.ToList().ForEach(b => Add(b.ToString(), "a type name"));
                type.Injected.ToList().ForEach(i => Add(i.ToString(), "a type name"));
                type.DbSets.ToList().ForEach(kv => Add(kv.Key + " " + kv.Value, "a member name"));
                type.AttributeText.ToList().ForEach(a => Add(a, "an attribute"));
            }
        }

        foreach (RazorFile view in index.Razor.Values)
        {
            Add(view.PageRoute, "a route");
            Add(view.Model, "a type name");
            Add(view.Layout, "a file name");
            Add(view.Namespace, "a namespace");
            view.Usings.ToList().ForEach(u => Add(u, "a namespace"));
            foreach (MarkupRef reference in view.Partials.Concat(view.ViewComponents).Concat(view.Elements).Concat(view.Scripts).Concat(view.PageLinks)
                .Concat(view.DynamicPageLinks).Concat(view.Handlers).Concat(view.Injected).Concat(view.AjaxUrls))
            {
                Add(reference.Value, "a name in a view");
            }

            view.Ids.ToList().ForEach(i => Add(i.Value, "an element id"));
        }

        foreach (ScriptFile script in index.Scripts.Values)
        {
            script.AjaxUrls.Concat(script.LooseAjax).ToList().ForEach(u => Add(u.Value, "a URL in a script"));
            script.IdSelectors.ToList().ForEach(i => Add(i.Value, "an element id"));
        }

        foreach (TypeScriptFile file in index.TypeScript.Values)
        {
            file.Declarations.ToList().ForEach(d => Add(d.Name, "a name in a script"));
            file.Routes.ToList().ForEach(r => Add(r.Path, "a route"));
            file.Module.Imports.ToList().ForEach(i => Add(i.Specifier, "a module name"));
        }

        foreach (WebFormsFile form in index.WebForms.Values)
        {
            Add(form.CodeBehind, "a file name");
            Add(form.Inherits, "a type name");
            Add(form.MasterPage, "a file name");
            form.Registers.Concat(form.Scripts).ToList().ForEach(r => Add(r.Value, "a name in a WebForms page"));
        }

        foreach (Slice slice in result?.Slices ?? [])
        {
            Add(slice.Title, "a slice title");
            Add(slice.SeedPath, "a file name");
            foreach (SliceFile file in slice.Files)
            {
                file.Members.ToList().ForEach(m => Add(m, "a member name"));
                Add(file.Section, "a handler name");
            }
        }

        foreach (string text in extra)
        {
            Add(text, "the repository, branch or author");
        }

        return tokens;
    }

    /// <summary>The first leak in a report's JSON, or null when there is none.</summary>
    public static ReportLeak? Check(string json, IReadOnlyDictionary<string, string> repositoryTokens, IReadOnlySet<string> standIns)
    {
        JsonNode? root = JsonNode.Parse(json);
        return Walk(root, "$", repositoryTokens, standIns);
    }

    private static ReportLeak? Walk(JsonNode? node, string field, IReadOnlyDictionary<string, string> repositoryTokens, IReadOnlySet<string> standIns)
    {
        switch (node)
        {
            case JsonObject obj:
                foreach ((string? key, JsonNode? value) in obj)
                {
                    string at = $"{field}.{key}";
                    if ((Text(key, at, repositoryTokens, standIns) ?? Walk(value, at, repositoryTokens, standIns)) is { } leak)
                    {
                        return leak;
                    }
                }

                return null;
            case JsonArray array:
                for (int i = 0; i < array.Count; i++)
                {
                    if (Walk(array[i], $"{field}[{i}]", repositoryTokens, standIns) is { } leak)
                    {
                        return leak;
                    }
                }

                return null;
            case JsonValue value when value.TryGetValue<string>(out string? text):
                return Text(text, field, repositoryTokens, standIns);
            default:
                return null;
        }
    }

    private static ReportLeak? Text(string text, string field, IReadOnlyDictionary<string, string> repositoryTokens, IReadOnlySet<string> standIns)
    {
        foreach (string token in ReportAllowlist.TokensOf(text))
        {
            if (standIns.Contains(token))
            {
                continue;
            }

            bool known = SlicingReportBuilder.Vocabulary.Contains(token) || ReportAllowlist.Tokens.Contains(token);
            if (!known && repositoryTokens.TryGetValue(token, out string? what))
            {
                return new ReportLeak(field, token, $"contains {what} from the repository");
            }

            if (!known)
            {
                return new ReportLeak(field, token, "contains a word that is neither a report word, an allowlisted name nor a stand-in");
            }
        }

        return null;
    }
}
