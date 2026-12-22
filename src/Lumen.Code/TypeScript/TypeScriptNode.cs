namespace Lumen.Code.TypeScript;

/// <summary>One node of a <see cref="TypeScriptTree"/>. Offsets are characters into the file's text.</summary>
/// <param name="Kind">The grammar's name for it (<c>jsx_element</c>), or the token itself (<c>=&gt;</c>).</param>
/// <param name="Field">What it is to its parent (<c>name</c>, <c>source</c>), when the grammar says.</param>
/// <param name="Parent">The parent's index, or -1 for the root.</param>
/// <param name="After">The index after its last descendant: the next sibling's, when there is one.</param>
/// <param name="IsNamed">False for punctuation and keywords.</param>
internal readonly record struct TypeScriptNode(string Kind, string? Field, int Start, int End, int Parent, int After, bool IsNamed);
