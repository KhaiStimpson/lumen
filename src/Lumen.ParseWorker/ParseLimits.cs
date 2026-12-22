namespace Lumen.ParseWorker;

internal static class ParseLimits
{
    public const int MaxChars = 500_000;

    /// <summary>Real code nests in the tens; anything reading a tree may recurse this deep.</summary>
    public const int MaxDepth = 500;

    /// <summary>The densest real shape has three nodes for two characters.</summary>
    public const int MaxNodes = 2 * MaxChars;
}
