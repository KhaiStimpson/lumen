using System.Text;
using System.Xml;
using System.Xml.Linq;
using Microsoft.CodeAnalysis;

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

/// <summary>Reads doc comments, following <c>&lt;inheritdoc/&gt;</c> to the overridden or implemented member.</summary>
public static class DocComments
{
    public static DocComment For(ISymbol symbol, CancellationToken cancellationToken = default)
    {
        ISymbol? current = symbol;
        for (int depth = 0; depth < 6 && current is not null; depth++)
        {
            string xml = current.GetDocumentationCommentXml(expandIncludes: false, cancellationToken: cancellationToken) ?? "";
            if (xml.Length > 0 && !xml.Contains("<inheritdoc", StringComparison.Ordinal))
            {
                return Parse(xml);
            }

            if (xml.Length == 0 && depth == 0 && current is not (IMethodSymbol or IPropertySymbol or IEventSymbol or INamedTypeSymbol))
            {
                return DocComment.Empty;
            }

            current = Inherited(current);
        }

        return DocComment.Empty;
    }

    /// <summary>Where an inherited comment comes from: the overridden member, the implemented interface member, or the base type.</summary>
    private static ISymbol? Inherited(ISymbol symbol)
    {
        switch (symbol)
        {
            case IMethodSymbol { OverriddenMethod: { } overridden }:
                return overridden;
            case IPropertySymbol { OverriddenProperty: { } overridden }:
                return overridden;
            case IEventSymbol { OverriddenEvent: { } overridden }:
                return overridden;
            case INamedTypeSymbol type:
                return type.BaseType is { SpecialType: not SpecialType.System_Object } baseType ? baseType : type.Interfaces.FirstOrDefault();
        }

        INamedTypeSymbol type2 = symbol.ContainingType;
        if (type2 is null)
        {
            return null;
        }

        foreach (ISymbol member in type2.AllInterfaces.SelectMany(i => i.GetMembers(symbol.Name)))
        {
            if (SymbolEqualityComparer.Default.Equals(type2.FindImplementationForInterfaceMember(member), symbol))
            {
                return member;
            }
        }

        return null;
    }

    public static DocComment Parse(string xml)
    {
        XElement root;
        try
        {
            root = XElement.Parse(xml.TrimStart().StartsWith("<member", StringComparison.Ordinal) ? xml : "<member>" + xml + "</member>", LoadOptions.PreserveWhitespace);
        }
        catch (XmlException)
        {
            return DocComment.Empty;
        }

        string Text(string name) => root.Elements(name).FirstOrDefault() is { } element ? Plain(element) : "";
        List<KeyValuePair<string, string>> Named(string name) =>
            [.. root.Elements(name).Select(e => KeyValuePair.Create((string?)e.Attribute("name") ?? "", Plain(e))).Where(kv => kv.Key.Length > 0)];

        string returns = Text("returns");
        if (returns.Length == 0)
        {
            returns = Text("value");
        }

        return new DocComment(Text("summary"), Named("param"), Named("typeparam"), returns, Text("remarks"));
    }

    /// <summary>An element's text with references written as names and whitespace folded; paragraphs and list items keep their breaks.</summary>
    public static string Plain(XElement element)
    {
        StringBuilder text = new StringBuilder();
        Append(element, text);
        List<string> lines = text.ToString().Split('\n').Select(l => string.Join(' ', l.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))).ToList();
        return string.Join('\n', lines.Where((l, i) => l.Length > 0 || (i > 0 && lines[i - 1].Length > 0))).Trim();
    }

    private static void Append(XElement element, StringBuilder text)
    {
        foreach (XNode node in element.Nodes())
        {
            switch (node)
            {
                case XText t:
                    text.Append(t.Value.Replace('\r', ' ').Replace('\n', ' '));
                    break;
                case XElement e:
                    switch (e.Name.LocalName)
                    {
                        case "see" or "seealso":
                            text.Append(
                                (string?)e.Attribute("langword")
                                ?? (e.Nodes().Any() ? Plain(e) : null)
                                ?? CrefName((string?)e.Attribute("cref") ?? (string?)e.Attribute("href") ?? ""));
                            break;
                        case "paramref" or "typeparamref":
                            text.Append((string?)e.Attribute("name") ?? "");
                            break;
                        case "para" or "br":
                            text.Append('\n');
                            Append(e, text);
                            text.Append('\n');
                            break;
                        case "item":
                            text.Append("\n• ");
                            Append(e, text);
                            break;
                        case "term":
                            Append(e, text);
                            text.Append(" – ");
                            break;
                        default:
                            Append(e, text);
                            break;
                    }

                    break;
            }
        }
    }

    /// <summary>"T:System.Collections.Generic.List`1" → "List"; "M:Shop.Orders.Save(System.Int32)" → "Save".</summary>
    public static string CrefName(string cref)
    {
        string name = cref.Length > 2 && cref[1] == ':' ? cref[2..] : cref;
        int paren = name.IndexOf('(', StringComparison.Ordinal);
        if (paren >= 0)
        {
            name = name[..paren];
        }

        int tick = name.IndexOf('`', StringComparison.Ordinal);
        if (tick >= 0)
        {
            name = name[..tick];
        }

        int dot = name.LastIndexOf('.');
        return dot >= 0 ? name[(dot + 1)..] : name;
    }
}
