using System.Runtime.InteropServices;

namespace Lumen.ParseWorker;

/// <summary>
/// One node as it crosses the pipe: nodes in reading order, each parent before its children. Offsets are characters.
/// </summary>
/// <param name="Parent">The parent's index, or -1 for the root.</param>
/// <param name="After">The index after its last descendant.</param>
/// <param name="Kind">Into the grammar's kind names.</param>
/// <param name="Field">Into the grammar's field names; 0 is none.</param>
/// <param name="Named">1 for a named node, 0 for punctuation and keywords.</param>
[StructLayout(LayoutKind.Sequential)]
internal readonly record struct WireNode(int Start, int End, int Parent, int After, ushort Kind, ushort Field, int Named);
