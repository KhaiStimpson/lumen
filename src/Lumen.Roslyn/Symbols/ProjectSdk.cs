namespace Lumen.Roslyn.Symbols;

/// <summary>Which SDK a project uses, which decides its implicit usings and framework references.</summary>
public enum ProjectSdk
{
    /// <summary>Microsoft.NET.Sdk.</summary>
    Plain,

    Web,

    Razor,

    Worker,

    BlazorWebAssembly,

    /// <summary>An old-style .NET Framework project file: explicit Compile items, Reference items, packages.config.</summary>
    Legacy,
}
