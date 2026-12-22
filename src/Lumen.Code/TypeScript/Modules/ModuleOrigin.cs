namespace Lumen.Code.TypeScript.Modules;

/// <param name="Name">The name it is declared under there; <c>default</c> when it has none, <c>*</c> for the whole module.</param>
internal readonly record struct ModuleOrigin(string Path, string Name);
