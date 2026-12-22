namespace Lumen.Code.TypeScript.Modules;

/// <summary>What one script says about other modules, in reading order.</summary>
internal sealed record ModuleFile(IReadOnlyList<ModuleImport> Imports, IReadOnlyList<ModuleExport> Exports);
