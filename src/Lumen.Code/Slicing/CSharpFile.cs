namespace Lumen.Code.Slicing;

/// <summary>One C# file: namespace, usings, its types, string literals (script paths in tag helpers) and DI registrations.</summary>
public sealed record CSharpFile(string Path, string Namespace, IReadOnlyList<string> Usings, IReadOnlyList<TypeInfo> Types)
{
    public bool HasGlobalUsings { get; init; }

    public IReadOnlyList<string> GlobalUsings { get; init; } = [];

    /// <summary>String literals that look like script or page paths ("/js/x.js", "?handler=X").</summary>
    public IReadOnlyList<string> PathLiterals { get; init; } = [];

    /// <summary>Simple names used in top-level statements (Program.cs).</summary>
    public IReadOnlySet<string> TopLevelNames { get; init; } = new HashSet<string>(StringComparer.Ordinal);

    /// <summary><c>services.AddX&lt;TService, TImpl&gt;()</c>: service → implementation simple names, with the line.</summary>
    public IReadOnlyList<(string Service, string Implementation, int Line)> Registrations { get; init; } = [];

    /// <summary>
    /// String arguments of HTTP client calls (<c>client.GetAsync("/Orders/Edit/5")</c>): the pages an integration test
    /// requests. An interpolated string gives its text up to the first hole.
    /// </summary>
    public IReadOnlyList<string> RequestPaths { get; init; } = [];

    /// <summary>Minimal-API routes: <c>app.MapGet("/x", …)</c> patterns with their line.</summary>
    public IReadOnlyList<(string Route, int Line)> MinimalApis { get; init; } = [];

    /// <summary>The minimal APIs whose whole route is written out, with what their handlers use.</summary>
    public IReadOnlyList<MappedEndpoint> Endpoints { get; init; } = [];

    /// <summary>Methods that map routes, called on a group: "MapOrders" and "/api/orders".</summary>
    public IReadOnlyList<(string Method, string Prefix)> GroupCalls { get; init; } = [];
}
