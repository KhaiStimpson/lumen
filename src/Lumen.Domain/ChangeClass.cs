using System.Text.Json.Serialization;

namespace Lumen.Domain;

/// <summary>What kind of change a hunk is. Mechanical classes must be proven, never guessed.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<ChangeClass>))]
public enum ChangeClass
{
    Formatting,
    CommentsOnly,
    ImportsOnly,
    Rename,
    Move,
    Ripple,
    Generated,
    NewCode,
    BehaviourChange,
}
