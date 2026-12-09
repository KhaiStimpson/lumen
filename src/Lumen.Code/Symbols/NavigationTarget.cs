namespace Lumen.Roslyn.Symbols;

public enum NavigationTarget
{
    /// <summary>The symbol is declared in the repository: <see cref="NavigableRun.Place"/> is its declaration.</summary>
    Source,

    /// <summary>The symbol comes from a framework or package assembly.</summary>
    Metadata,

    /// <summary>Not a symbol: a link the slicer knows (a partial, a script) with a target and a reason in words.</summary>
    Link,
}
