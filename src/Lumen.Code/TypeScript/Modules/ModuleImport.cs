namespace Lumen.Code.TypeScript.Modules;

/// <summary>One place a file names another module: an import, a dynamic <c>import()</c> or a <c>require</c>.</summary>
/// <param name="Start">Where the specifier's text starts, inside its quotes.</param>
/// <param name="Names">What it brings in; empty for a side effect (<c>import './x.css'</c>) and for calls.</param>
/// <param name="IsTypeOnly">Gone after compiling: every name it brings in is a type.</param>
internal sealed record ModuleImport(string Specifier, int Start, IReadOnlyList<ImportedName> Names, bool IsTypeOnly);

/// <param name="Name">The name in the other module; <c>default</c>, or <c>*</c> for all of it.</param>
/// <param name="Local">The name here.</param>
internal sealed record ImportedName(string Name, string Local);
