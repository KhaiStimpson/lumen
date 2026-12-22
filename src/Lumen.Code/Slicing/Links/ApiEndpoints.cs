using System.Globalization;
using System.Text.RegularExpressions;

namespace Lumen.Code.Slicing.Links;

/// <summary>The routes the C# code answers, from the attributes of controllers and the minimal APIs it maps.</summary>
internal sealed partial class ApiEndpoints
{
    /// <summary>Endpoints a request may be for before saying so stops being useful.</summary>
    public const int MaxPossible = 3;

    private readonly Dictionary<int, List<ApiEndpoint>> _byLength = [];
    private readonly List<ApiEndpoint> _all = [];

    public ApiEndpoints(RepositoryIndex index)
    {
        Dictionary<string, List<string>> groups = index.CSharp.Values.SelectMany(f => f.GroupCalls).GroupBy(g => g.Method, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.Select(c => c.Prefix).Distinct(StringComparer.Ordinal).ToList(), StringComparer.Ordinal);
        foreach (CSharpFile file in index.CSharp.Values.Where(f => !Domain.TestPaths.IsTest(f.Path)))
        {
            foreach (MappedEndpoint endpoint in file.Endpoints)
            {
                // Mapped on several groups, it is at several addresses.
                foreach (string prefix in endpoint.GroupMethod is { } method && groups.TryGetValue(method, out List<string>? known) ? known : [""])
                {
                    Add(endpoint.Verb, $"{prefix}/{endpoint.Template}", NodeOf(file, endpoint), file.Path, endpoint.StartLine, endpoint.EndLine, Path.GetFileName(file.Path));
                }
            }

            foreach (TypeInfo type in file.Types.Where(t => t.Kind == "class"))
            {
                Controller(index, file, type);
            }
        }

        foreach (ApiEndpoint endpoint in _all)
        {
            if (!_byLength.TryGetValue(endpoint.Segments.Length, out List<ApiEndpoint>? list))
            {
                _byLength[endpoint.Segments.Length] = list = [];
            }

            list.Add(endpoint);
        }
    }

    public static string NodeOf(CSharpFile file, MappedEndpoint endpoint) => string.Create(CultureInfo.InvariantCulture, $"{file.Path}::{endpoint.Verb ?? "ANY"} {string.Join('/', Split(endpoint.Template))}");

    public bool IsEmpty => _all.Count == 0;

    public IEnumerable<ApiEndpoint> In(string path) => _all.Where(e => e.File == path);

    private void Controller(RepositoryIndex index, CSharpFile file, TypeInfo type)
    {
        List<RouteTemplate>? routes = Inherited(index, type);
        if (routes is null && !type.IsController)
        {
            return;
        }

        string controller = type.SimpleName.EndsWith("Controller", StringComparison.Ordinal) ? type.SimpleName[..^"Controller".Length] : type.SimpleName;
        foreach (MemberInfo action in type.Members.Where(m => m is { Kind: "method", IsPublic: true } && m.Routes.Count > 0 && !m.Attributes.Contains("NonAction")))
        {
            List<RouteTemplate> verbs = [.. action.Routes.Where(r => r.Verb is not null)];
            List<RouteTemplate> own = [.. action.Routes.Where(r => r.Verb is null)];
            if (action.Routes.Any(r => !r.IsKnown) || (routes ?? []).Any(r => !r.IsKnown))
            {
                continue;
            }

            // [HttpGet] with [Route("x")] is GET x; [HttpGet("x")] is that by itself.
            IEnumerable<(string? Verb, string Template)> templates = verbs.Count == 0 ? own.Select(r => ((string?)null, r.Template ?? ""))
                : verbs.SelectMany(v => v.Template is not null || own.Count == 0 ? [(v.Verb, v.Template ?? "")] : own.Select(r => (v.Verb, r.Template ?? "")));
            foreach ((string? verb, string template) in templates)
            {
                bool isRooted = template.StartsWith('/') || template.StartsWith("~/", StringComparison.Ordinal);
                foreach (string prefix in isRooted || routes is not { Count: > 0 } ? [""] : routes.Select(r => r.Template ?? ""))
                {
                    string full = $"{prefix}/{template.TrimStart('~')}".Replace("[controller]", controller, StringComparison.OrdinalIgnoreCase).Replace("[action]", action.Name, StringComparison.OrdinalIgnoreCase);
                    Add(verb, full, $"{file.Path}::{type.SimpleName}.{action.Name}", file.Path, action.StartLine, action.EndLine, $"{type.SimpleName}.{action.Name}");
                }
            }
        }
    }

    /// <summary>The routes of a controller, or of the base class it has them from; null when neither has any.</summary>
    private static List<RouteTemplate>? Inherited(RepositoryIndex index, TypeInfo type)
    {
        for (int i = 0; i < 5; i++)
        {
            List<RouteTemplate> own = [.. type.Routes.Where(r => r.Verb is null)];
            if (own.Count > 0)
            {
                return own;
            }

            if (type.BaseTypes.Select(b => index.Named(b.Name)).FirstOrDefault(n => n is [{ Kind: "class" }]) is not [var parent])
            {
                return null;
            }

            type = parent;
        }

        return null;
    }

    private void Add(string? verb, string template, string node, string file, int startLine, int endLine, string name)
    {
        string[] segments = Split(template);
        _all.Add(new ApiEndpoint(verb, segments, node, file, startLine, endLine, name));

        // {id?} may be left out.
        if (segments.Length > 0 && segments[^1].EndsWith("?}", StringComparison.Ordinal))
        {
            _all.Add(new ApiEndpoint(verb, segments[..^1], node, file, startLine, endLine, name));
        }
    }

    private static string[] Split(string template) => template.Split('/', StringSplitOptions.RemoveEmptyEntries);

    /// <summary>
    /// The endpoint a request goes to, when only one fits; otherwise those it may go to. ASP.NET's own rule decides between
    /// two that fit: a written segment before a parameter.
    /// </summary>
    public (ApiEndpoint? Certain, IReadOnlyList<ApiEndpoint> Possible) Find(ScriptRequest request)
    {
        string[] path = Split(request.Path);
        List<(ApiEndpoint Endpoint, Fit Fit, int Written)> fits = [];
        foreach (ApiEndpoint endpoint in request.IsOpen ? _all.Where(e => e.Segments.Length >= path.Length) : Candidates(path.Length))
        {
            if (request.Verb is not null && endpoint.Verb is not null && endpoint.Verb != request.Verb)
            {
                continue;
            }

            (Fit fit, int written) = Compare(path, request.IsOpen ? endpoint.Segments[^path.Length..] : endpoint.Segments);
            if (fit != Fit.No)
            {
                fits.Add((endpoint, fit, written));
            }
        }

        List<(ApiEndpoint Endpoint, Fit Fit, int Written)> sure = [.. fits.Where(f => f.Fit == Fit.Yes)];
        if (sure.Count > 0)
        {
            int most = sure.Max(f => f.Written);
            List<ApiEndpoint> best = [.. sure.Where(f => f.Written == most).Select(f => f.Endpoint).DistinctBy(e => e.Node)];
            return best is [var only] && !request.IsGuess && request.Verb is not null ? (only, [])
                : (null, request.Verb is null ? [.. sure.Select(f => f.Endpoint).DistinctBy(e => e.Node)] : best);
        }

        if (fits.Count == 0 && !request.IsOpen && path.Length > 1)
        {
            // A proxy that takes its prefix off ("/api") leaves the rest.
            return (null, Find(request with { Path = string.Join('/', path[1..]), IsGuess = true }).Possible);
        }

        return (null, [.. fits.Select(f => f.Endpoint).DistinctBy(e => e.Node)]);
    }

    private IEnumerable<ApiEndpoint> Candidates(int length) => (_byLength.GetValueOrDefault(length) ?? [])
        .Concat(_all.Where(e => e.Segments.Length != length && e.Segments.Length <= length + 1 && e.Segments.Length > 0 && IsRest(e.Segments[^1])));

    private static bool IsRest(string segment) => segment.StartsWith("{*", StringComparison.Ordinal);

    private static (Fit Fit, int Written) Compare(string[] path, string[] template)
    {
        Fit fit = Fit.Yes;
        int written = 0;
        for (int i = 0; i < template.Length; i++)
        {
            string wanted = template[i];
            if (IsRest(wanted))
            {
                return (fit, written);
            }

            if (i >= path.Length)
            {
                return (Fit.No, 0);
            }

            string given = path[i];
            bool isPartlyKnown = given.Contains('*', StringComparison.Ordinal);
            if (wanted.Contains('{', StringComparison.Ordinal) && !(wanted[0] == '{' && wanted.IndexOf('}', StringComparison.Ordinal) == wanted.Length - 1))
            {
                // "{name}.json": what is written around the parameter has to be there.
                string around = Parameters().Replace(wanted, "*");
                if (!isPartlyKnown && !System.IO.Enumeration.FileSystemName.MatchesSimpleExpression(around, given))
                {
                    return (Fit.No, 0);
                }

                fit = isPartlyKnown ? Fit.Maybe : fit;
            }
            else if (wanted[0] == '{')
            {
                if (!isPartlyKnown && !Allows(wanted, given))
                {
                    return (Fit.No, 0);
                }
            }
            else if (string.Equals(wanted, given, StringComparison.OrdinalIgnoreCase))
            {
                written++;
            }
            else if (isPartlyKnown && System.IO.Enumeration.FileSystemName.MatchesSimpleExpression(given, wanted))
            {
                fit = Fit.Maybe;
            }
            else
            {
                return (Fit.No, 0);
            }
        }

        // A path that matches nothing written says too little: "/*" fits every route with one parameter.
        return path.Length > template.Length || written == 0 ? (Fit.No, 0) : (fit, written);
    }

    private static bool Allows(string parameter, string value) =>
        parameter.Contains(":int", StringComparison.Ordinal) || parameter.Contains(":long", StringComparison.Ordinal) ? long.TryParse(value, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out _)
        : !parameter.Contains(":guid", StringComparison.Ordinal) || Guid.TryParse(value, out _);

    [GeneratedRegex(@"\{[^{}]*\}")]
    private static partial Regex Parameters();

    private enum Fit
    {
        No,
        Maybe,
        Yes,
    }
}

/// <param name="Segments">The route: "api", "orders", "{id:int}".</param>
/// <param name="Node">Its node in the graph: "Api/OrdersController.cs::OrdersController.Get".</param>
internal sealed record ApiEndpoint(string? Verb, string[] Segments, string Node, string File, int StartLine, int EndLine, string Name)
{
    public string Label => $"{Verb ?? "any method"} /{string.Join('/', Segments)}";
}
