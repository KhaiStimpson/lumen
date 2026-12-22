namespace Lumen.Code.TypeScript.Modules;

/// <summary>One name a file exports, declared here or passed on from another module.</summary>
/// <param name="Name">The name others import; <c>default</c>, or <c>*</c> for everything <paramref name="Specifier"/> exports.</param>
/// <param name="Source">The name it stands for: here, or in <paramref name="Specifier"/> (<c>*</c> for all of it). Null for an unnamed default.</param>
/// <param name="Specifier">The module it is passed on from, or null.</param>
/// <param name="Start">Where the exporting name (or statement) starts.</param>
internal sealed record ModuleExport(string Name, string? Source, string? Specifier, int Start);
