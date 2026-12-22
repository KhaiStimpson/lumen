using Lumen.Code.Symbols;

namespace Lumen.Code.TypeScript.Navigation;

/// <summary>Something a TypeScript file declares: a function, a type, a variable, a parameter, an import or a member.</summary>
internal sealed class TsSymbol(int id, string name, string word, CodeSymbolKind kind, TsSpan span)
{
    public int Id { get; } = id;

    public string Name { get; } = name;

    /// <summary>What it is in the language's words: "function", "type", "const", "property".</summary>
    public string Word { get; } = word;

    public CodeSymbolKind Kind { get; } = kind;

    /// <summary>Every place that declares it, the one with a body first: overloads and merged interfaces are one symbol.</summary>
    public List<TsSpan> Places { get; } = [span];

    /// <summary>The symbol it is a member of, or -1.</summary>
    public int Container { get; init; } = -1;

    /// <summary>Declared at the top of its file, where other files can import it from.</summary>
    public bool IsTopLevel { get; init; }

    /// <summary>What an import binds.</summary>
    public TsModuleName? Import { get; init; }

    public Dictionary<string, TsSymbol> Members { get; } = new(StringComparer.Ordinal);

    /// <summary>A class's static members, or the types in a namespace: names that may also be among <see cref="Members"/>.</summary>
    public Dictionary<string, TsSymbol>? Others { get; set; }

    /// <summary>A class, or the constant that holds one.</summary>
    public bool IsClass { get; set; }

    /// <summary>Where members it doesn't have itself come from: its type, its class, what it extends.</summary>
    public TsShape? Shape { get; set; }

    /// <summary>For a component: the type of its props.</summary>
    public TsShape? Props { get; set; }

    /// <summary>The name with its parameters and type, as written.</summary>
    public string Detail { get; set; } = name;

    /// <summary>The <c>/** … */</c> above it.</summary>
    public string Comment { get; set; } = "";
}

/// <summary>A declaration's name, and the whole of what is declared.</summary>
internal readonly record struct TsSpan(int Start, int Length, int From, int To, bool HasBody = true);

/// <summary>A name in another module; <c>*</c> for the whole module.</summary>
internal sealed record TsModuleName(string Specifier, string Name);
