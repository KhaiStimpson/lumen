using System.Text.Json.Serialization;

namespace Lumen.Domain;

/// <summary>
/// Whether a hunk is folded behind a one-line reason. Folding is never inferred from a class: only a proof
/// (<see cref="Mechanical"/>) or one of a short list of boilerplate shapes (<see cref="Boilerplate"/>) folds, and an
/// opened fold always shows every line. The zero value is the safe one: unset means open.
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter<FoldKind>))]
public enum FoldKind
{
    /// <summary>Stays visible. Everything that might change behaviour or security, and proven changes worth seeing.</summary>
    Open,

    /// <summary>"Mechanical · Proven": a classifier proved the change is mechanical.</summary>
    Mechanical,

    /// <summary>"Boilerplate · Not verified": new code matching one of the listed shapes.</summary>
    Boilerplate,
}
