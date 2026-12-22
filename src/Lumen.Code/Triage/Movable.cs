namespace Lumen.Code.Triage;

/// <summary>Something that can move as a whole: a C# member, or a declaration at the top of a TypeScript file or in a class.</summary>
/// <param name="Key">The same for two with the same code.</param>
/// <param name="Container">What it is declared in.</param>
/// <param name="Surroundings">What its names depend on in its file: in another file with the same, they mean the same.</param>
/// <param name="OrderCaveat">Why its place among the others matters; null when it doesn't.</param>
internal sealed record Movable(
    string Path,
    string Kind,
    string Name,
    string Key,
    string Container,
    Lazy<IReadOnlyList<string>> Surroundings,
    string? OrderCaveat,
    IReadOnlyList<MovableLine> Lines);

internal sealed record MovableLine(int Number, string Text);
