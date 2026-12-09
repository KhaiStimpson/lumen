namespace Lumen.App.Diff.Outline;

/// <summary>
/// Where fold ranges and the outline of a file come from. The app ships <see cref="BraceStructureProvider"/>, which
/// reads braces and indentation. The engine's symbol service (file semantics: an
/// outline, fold ranges) will provide a Roslyn-backed implementation over gRPC; plug it in by setting
/// <see cref="DiffEditor.StructureProvider"/>, falling back to the brace provider for files the engine can't read.
/// </summary>
public interface ICodeStructureProvider
{
    /// <param name="path">Repository-relative path; the extension picks the language.</param>
    /// <param name="side">Which side of the change <paramref name="text"/> is (head for the full-file view).</param>
    /// <param name="text">The file's whole text at that side, lines separated by <c>\n</c>.</param>
    ValueTask<CodeStructure> GetStructureAsync(string path, LineSide side, string text, CancellationToken cancellationToken);
}
