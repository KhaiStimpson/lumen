using Lumen.Domain;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Lumen.Code.Flags;

/// <summary>What a changed C# file's head says to the detectors of the other files: names and texts, never its syntax.</summary>
/// <param name="Tests">The names of its test methods.</param>
/// <param name="AddedIfs">Its <c>if</c> statements that start on an added line, normalised.</param>
/// <param name="BoundTypes">The type names it binds from a request.</param>
internal sealed record HeadFacts(IReadOnlySet<string> Tests, IReadOnlySet<string> AddedIfs, IReadOnlySet<string> BoundTypes)
{
    public static HeadFacts Of(SyntaxTree tree, HashSet<int> addedLines)
    {
        List<MethodDeclarationSyntax> methods = [.. tree.GetRoot().DescendantNodes().OfType<MethodDeclarationSyntax>()];
        return new HeadFacts(
            methods.Where(WeakenedTestsDetector.IsTest).Select(m => m.Identifier.ValueText).ToHashSet(StringComparer.Ordinal),
            FlagFile.IfStatements(tree).Where(i => addedLines.Contains(RedFlags.LineOf(i))).Select(i => RedFlag.Normalise(i.ToString())).ToHashSet(StringComparer.Ordinal),
            Bound(tree.GetRoot(), methods));
    }

    private static HashSet<string> Bound(SyntaxNode root, List<MethodDeclarationSyntax> methods)
    {
        HashSet<string> names = new(StringComparer.Ordinal);
        foreach (PropertyDeclarationSyntax property in root.DescendantNodes().OfType<PropertyDeclarationSyntax>().Where(p => RedFlags.HasAttribute(p.AttributeLists, "BindProperty")))
        {
            names.UnionWith(NamesIn(property.Type));
        }

        foreach (ParameterSyntax parameter in methods.Where(RedFlags.IsHandler).SelectMany(m => m.ParameterList.Parameters)
                     .Where(p => p.Type is not null && !RedFlags.HasAttribute(p.AttributeLists, "FromServices")))
        {
            names.UnionWith(NamesIn(parameter.Type!));
        }

        return names;
    }

    private static IEnumerable<string> NamesIn(TypeSyntax type) => type.DescendantNodesAndSelf().OfType<SimpleNameSyntax>().Select(n => n.Identifier.ValueText);
}
