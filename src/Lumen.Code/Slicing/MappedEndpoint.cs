namespace Lumen.Code.Slicing;

/// <summary>A minimal API: <c>orders.MapGet("/{id}", (int id, OrderService service) => …)</c>.</summary>
/// <param name="Verb">"GET"; null when it takes several.</param>
/// <param name="Template">The route with the groups around it that are in the same file.</param>
/// <param name="GroupMethod">
/// The method whose parameter it is mapped on (<c>MapOrders(this RouteGroupBuilder orders)</c>): the caller says what the route starts with.
/// </param>
public sealed record MappedEndpoint(string? Verb, string Template, string? GroupMethod, int StartLine, int EndLine)
{
    /// <summary>What the handler can name a type with, and the handler method when it is one.</summary>
    public IReadOnlySet<string> Names { get; init; } = new HashSet<string>(StringComparer.Ordinal);

    public IReadOnlySet<string> Accessed { get; init; } = new HashSet<string>(StringComparer.Ordinal);

    /// <summary>The type it is written in; null at the top level.</summary>
    public string? Type { get; init; }
}
