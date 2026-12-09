namespace Lumen.Roslyn.Symbols.Web;

/// <summary>Where a markup link goes. <see cref="Key"/> ties links and declarations together for usage searches.</summary>
internal abstract record WebTarget(string Key);
