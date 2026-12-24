using System.Collections.Frozen;

namespace Lumen.Code.Slicing;

/// <summary>A member declared in a type: its name and the 1-based head lines it spans.</summary>
public sealed record MemberInfo(string Name, string Kind, int StartLine, int EndLine)
{
    /// <summary>Declared <c>public</c>: a controller's public methods are its actions.</summary>
    public bool IsPublic { get; init; }

    /// <summary>
    /// Simple names in this member that can name a type (see <see cref="TypeInfo.Names"/>), and the type's own fields,
    /// properties and constructor parameters it uses (<c>_orders</c> in <c>_orders.Save()</c>). Read only for the members
    /// a request can enter through (<see cref="LinkResolver.IsEntryMember"/> and the methods minimal APIs map); empty for the others.
    /// </summary>
    public IReadOnlySet<string> Names { get; init; } = FrozenSet<string>.Empty;

    /// <summary>Attribute names on the member, without the "Attribute" suffix.</summary>
    public IReadOnlyList<string> Attributes { get; init; } = [];

    /// <summary>An action's <c>[Route]</c> and <c>[HttpGet]</c> attributes.</summary>
    public IReadOnlyList<RouteTemplate> Routes { get; init; } = [];

    /// <summary>Types of parameters marked [FromServices] (handler injection).</summary>
    public IReadOnlyList<TypeRef> FromServices { get; init; } = [];

    /// <summary>Member-access names (<c>x.Orders</c> gives "Orders"), for DbSet use; read for the same members as <see cref="Names"/>.</summary>
    public IReadOnlySet<string> Accessed { get; init; } = FrozenSet<string>.Empty;
}
