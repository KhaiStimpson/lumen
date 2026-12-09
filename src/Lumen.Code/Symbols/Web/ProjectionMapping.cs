namespace Lumen.Roslyn.Symbols.Web;

/// <summary>A span of generated C# copied from <see cref="Path"/> at <see cref="Original"/>.</summary>
internal readonly record struct ProjectionMapping(int Generated, string Path, int Original, int Length, ProjectionRole Role);
