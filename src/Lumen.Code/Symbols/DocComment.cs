namespace Lumen.Roslyn.Symbols;

/// <summary>An XML doc comment as plain text: summary, parameters, type parameters, returns, remarks.</summary>
public sealed record DocComment(
    string Summary,
    IReadOnlyList<KeyValuePair<string, string>> Parameters,
    IReadOnlyList<KeyValuePair<string, string>> TypeParameters,
    string Returns,
    string Remarks)
{
    public static readonly DocComment Empty = new("", [], [], "", "");

    public bool IsEmpty => Summary.Length == 0 && Parameters.Count == 0 && TypeParameters.Count == 0 && Returns.Length == 0 && Remarks.Length == 0;
}
