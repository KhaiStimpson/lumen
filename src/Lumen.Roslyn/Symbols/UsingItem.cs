namespace Lumen.Roslyn.Symbols;

/// <summary>A <c>&lt;Using&gt;</c> item: a global using, optionally static or aliased.</summary>
public sealed record UsingItem(string Name, string Alias = "", bool Static = false)
{
    public string ToGlobalUsing() =>
        "global using " + (Static ? "static " : "") + (Alias.Length > 0 ? Alias + " = " : "") + "global::" + Name + ";";
}
