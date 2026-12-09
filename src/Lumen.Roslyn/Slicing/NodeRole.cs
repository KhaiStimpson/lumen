namespace Lumen.Roslyn.Slicing;

/// <summary>A node's role, for reading order and for where growth stops.</summary>
public enum NodeRole
{
    EntityOrInput,
    Data,
    Service,
    PageModel,
    View,
    Style,
    Script,
    Test,
    Config,
    Other,
}
