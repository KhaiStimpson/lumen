using Lumen.Domain;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using static Lumen.Roslyn.Flags.RedFlags;

namespace Lumen.Roslyn.Flags;

/// <summary>
/// Over-posting: a new settable property on a type that already existed and is bound from the request (a
/// <c>[BindProperty]</c> model, a handler parameter, an entity bound directly), or a new <c>[BindProperty]</c> on an
/// existing page. Brand-new pages and models are not flagged: everything on them is new.
/// </summary>
public sealed class OverPostingDetector : IRedFlagDetector
{
    public IEnumerable<RedFlag> Detect(FlagFile file, FlagContext context)
    {
        if (file.HeadTree is not { } headTree || file.BaseTree is not { } baseTree)
        {
            yield break;
        }

        HashSet<int> added = file.Added.Select(l => l.NewNumber!.Value).ToHashSet();
        HashSet<string> baseTypes = baseTree.GetRoot().DescendantNodes().OfType<TypeDeclarationSyntax>().Select(t => t.Identifier.ValueText).ToHashSet(StringComparer.Ordinal);
        HashSet<string> baseProperties = baseTree.GetRoot().DescendantNodes().OfType<PropertyDeclarationSyntax>()
            .Select(p => (p.Parent as TypeDeclarationSyntax)?.Identifier.ValueText + "." + p.Identifier.ValueText).ToHashSet(StringComparer.Ordinal);
        foreach (PropertyDeclarationSyntax property in headTree.GetRoot().DescendantNodes().OfType<PropertyDeclarationSyntax>())
        {
            if (property.Parent is not TypeDeclarationSyntax owner || !baseTypes.Contains(owner.Identifier.ValueText) || !added.Contains(LineOf(property.Identifier))
                || baseProperties.Contains(owner.Identifier.ValueText + "." + property.Identifier.ValueText) || !Settable(property))
            {
                continue;
            }

            if (HasAttribute(property.AttributeLists, "BindProperty"))
            {
                yield return new RedFlag(FlagKind.OverPosting, file.Path, DiffSide.Right, LineOf(property.Identifier),
                    $"New `[BindProperty]` `{property.Identifier.ValueText}` on `{owner.Identifier.ValueText}`: the request can set it.");
            }
            else if (context.BoundTypes.Contains(owner.Identifier.ValueText) && !HasAttribute(property.AttributeLists, "BindNever") && !HasAttribute(property.AttributeLists, "ValidateNever"))
            {
                yield return new RedFlag(FlagKind.OverPosting, file.Path, DiffSide.Right, LineOf(property.Identifier),
                    $"New settable property `{property.Identifier.ValueText}` on `{owner.Identifier.ValueText}`, which is bound from the request.");
            }
        }
    }

    private static bool Settable(PropertyDeclarationSyntax property) =>
        property.Modifiers.Any(SyntaxKind.PublicKeyword)
        && property.AccessorList?.Accessors.Any(a => a.Kind() is SyntaxKind.SetAccessorDeclaration or SyntaxKind.InitAccessorDeclaration && !a.Modifiers.Any(m => m.Kind() is SyntaxKind.PrivateKeyword or SyntaxKind.ProtectedKeyword or SyntaxKind.InternalKeyword)) == true;
}
