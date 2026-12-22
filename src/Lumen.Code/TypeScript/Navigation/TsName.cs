namespace Lumen.Code.TypeScript.Navigation;

/// <summary>A name used in a file.</summary>
internal sealed class TsName(int start, int length)
{
    public int Start { get; } = start;

    public int Length { get; } = length;

    public int End => Start + Length;

    public TsNameUse Use { get; init; }

    /// <summary>Written where a type goes.</summary>
    public bool IsType { get; init; }

    /// <summary>What it means in this file, or null when nothing here declares it.</summary>
    public TsSymbol? Symbol { get; set; }

    /// <summary>For a name in an import or a re-export.</summary>
    public TsModuleName? Module { get; init; }

    /// <summary>For a member: what it is read from.</summary>
    public TsShape? Owner { get; init; }

    /// <summary>A JSX attribute: its owner is the component, and it is one of its props.</summary>
    public bool IsProp { get; init; }

    /// <summary>What it stands for across files, once asked. Any thread may set it: the answer is the same.</summary>
    public TsAnswer? Answer { get; set; }
}

internal enum TsNameUse
{
    Reference,
    Call,

    /// <summary>A JSX element.</summary>
    Render,

    /// <summary>The closing tag of an element already counted.</summary>
    Closing,
    Extends,
    Implements,
}

/// <param name="Target">Null when it isn't known.</param>
internal sealed record TsAnswer(TsTarget? Target);

/// <summary>What a name stands for: a symbol of a file, a whole file, or something of a package.</summary>
/// <param name="Symbol">Null for the file itself.</param>
/// <param name="Package">The package, when it isn't in this repository; <paramref name="Path"/> is then empty.</param>
internal sealed record TsTarget(string Path, TsSymbol? Symbol, string? Package = null, string Name = "");
