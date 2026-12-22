using Lumen.Code.TypeScript.Modules;

namespace Lumen.Code.Slicing;

/// <summary>One TypeScript, TSX or JSX file: what it declares, what each of those uses and calls, and the routes it maps.</summary>
public sealed class TypeScriptFile
{
    private readonly Dictionary<string, ScriptDeclaration> _byName;

    internal TypeScriptFile(string path, ModuleFile module, IReadOnlyList<ScriptDeclaration> declarations, IReadOnlyList<ScriptRoute> routes, IReadOnlyDictionary<string, int> importLines)
    {
        Path = path;
        Module = module;
        Declarations = declarations;
        Routes = routes;
        ImportLines = importLines;
        _byName = declarations.ToDictionary(d => d.Name, StringComparer.Ordinal);
    }

    public string Path { get; }

    internal ModuleFile Module { get; }

    /// <summary>Top-level names, the members of objects and classes among them as "orderApi.list", and "" for loose statements.</summary>
    internal IReadOnlyList<ScriptDeclaration> Declarations { get; }

    internal IReadOnlyList<ScriptRoute> Routes { get; }

    /// <summary>The line each specifier is imported on.</summary>
    internal IReadOnlyDictionary<string, int> ImportLines { get; }

    internal ScriptDeclaration? Find(string name) => _byName.GetValueOrDefault(name);
}
