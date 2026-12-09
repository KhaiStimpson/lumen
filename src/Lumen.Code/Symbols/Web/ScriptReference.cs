namespace Lumen.Roslyn.Symbols.Web;

/// <summary>A use of a declaration of the same script (<see cref="Declaration"/> is its id).</summary>
internal sealed record ScriptReference(int Start, int Length, int Declaration);
