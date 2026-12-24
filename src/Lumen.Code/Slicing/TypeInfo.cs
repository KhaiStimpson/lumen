using System.Collections.Frozen;

namespace Lumen.Code.Slicing;

public sealed record TypeInfo(string Name, string Namespace, string Path, string Kind, int StartLine, int EndLine)
{
    public string QualifiedName => Namespace.Length == 0 ? Name : $"{Namespace}.{Name}";

    /// <summary>The name without any enclosing types ("InputModel" for "EditModel.InputModel").</summary>
    public string SimpleName => Name[(Name.LastIndexOf('.') + 1)..];

    public IReadOnlyList<TypeRef> BaseTypes { get; init; } = [];

    public IReadOnlyList<string> Attributes { get; init; } = [];

    /// <summary>Raw attribute text, e.g. <c>HtmlTargetElement("currency-input")</c>.</summary>
    public IReadOnlyList<string> AttributeText { get; init; } = [];

    /// <summary>A controller's own <c>[Route]</c>s.</summary>
    public IReadOnlyList<RouteTemplate> Routes { get; init; } = [];

    /// <summary>Constructor and primary-constructor parameter types: what the type has injected.</summary>
    public IReadOnlyList<TypeRef> Injected { get; init; } = [];

    public IReadOnlyList<MemberInfo> Members { get; init; } = [];

    /// <summary>DbSet&lt;T&gt; properties: property name → entity type name.</summary>
    public IReadOnlyDictionary<string, string> DbSets { get; init; } = FrozenDictionary<string, string>.Empty;

    /// <summary>
    /// Simple names in the type that can name a type (for "references"): every name written where a type stands, and
    /// names in expressions that start a member access or stand alone and are not one of the type's own members,
    /// locals or parameters. <c>Activity</c> in <c>Activity.Current</c> counts; <c>Notes</c> in <c>customer.Notes</c>,
    /// or a <c>Notes</c> property being assigned, does not.
    /// </summary>
    public IReadOnlySet<string> Names { get; init; } = FrozenSet<string>.Empty;

    public IReadOnlySet<string> Constructed { get; init; } = FrozenSet<string>.Empty;

    public IReadOnlySet<string> Accessed { get; init; } = FrozenSet<string>.Empty;

    /// <summary>
    /// The declared type of each field, property and constructor parameter, by name: how <c>_orders.Save()</c> in a
    /// handler is traced to <c>IOrderService</c>. Empty when a request can't enter through any member.
    /// </summary>
    public IReadOnlyDictionary<string, TypeRef> MemberTypes { get; init; } = FrozenDictionary<string, TypeRef>.Empty;

    public bool IsInterface => Kind == "interface";

    /// <summary>An MVC or API controller: its public methods are actions.</summary>
    public bool IsController => DerivesFrom("Controller") || DerivesFrom("ControllerBase") || Attributes.Contains("ApiController");

    public bool DerivesFrom(string simpleName) => BaseTypes.Any(b => b.Name == simpleName);
}
