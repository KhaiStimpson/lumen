namespace Lumen.Code.Slicing;

/// <summary><c>[Route("api/[controller]")]</c> or <c>[HttpGet("{id}")]</c> on a controller or an action.</summary>
/// <param name="Verb">"GET"; null for <c>[Route]</c>, which allows them all.</param>
/// <param name="Template">Null when it has none.</param>
/// <param name="IsKnown">False when the template isn't written out (a constant), so where it leads isn't known.</param>
public sealed record RouteTemplate(string? Verb, string? Template, bool IsKnown);
