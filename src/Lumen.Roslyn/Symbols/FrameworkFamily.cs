namespace Lumen.Roslyn.Symbols;

/// <summary>The family a target framework belongs to; it decides which reference assemblies a project compiles against.</summary>
public enum FrameworkFamily
{
    Unknown,

    /// <summary>.NET 5 and later, and .NET Core (netcoreapp).</summary>
    NetCore,

    NetStandard,

    /// <summary>.NET Framework 2.0 to 4.8.x.</summary>
    NetFramework,
}
