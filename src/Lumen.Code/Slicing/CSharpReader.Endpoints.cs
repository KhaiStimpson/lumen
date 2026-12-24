using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Lumen.Code.Slicing;

public static partial class CSharpReader
{
    /// <summary>Groups inside groups that are followed.</summary>
    private const int MaxGroups = 5;

    /// <summary>Calls in one chain (<c>app.MapGroup(…).WithTags(…).RequireAuthorization()</c>) that are followed.</summary>
    private const int MaxChain = 50;

    private static List<RouteTemplate> Routes(SyntaxList<AttributeListSyntax> lists)
    {
        List<RouteTemplate> routes = [];
        foreach (AttributeSyntax attribute in lists.SelectMany(l => l.Attributes))
        {
            string name = TrimAttribute(attribute.Name.ToString());
            string? verb = name switch
            {
                "HttpGet" => "GET",
                "HttpPost" => "POST",
                "HttpPut" => "PUT",
                "HttpDelete" => "DELETE",
                "HttpPatch" => "PATCH",
                _ => null,
            };
            if (verb is null && name != "Route")
            {
                continue;
            }

            // [HttpGet(Name = "GetOrder")] names the route; it is not its template.
            ExpressionSyntax? template = attribute.ArgumentList?.Arguments.FirstOrDefault(a => a.NameEquals is null)?.Expression;
            routes.Add(new RouteTemplate(verb, TextOf(template), template is null || TextOf(template) is not null));
        }

        return routes;
    }

    private static string? TextOf(ExpressionSyntax? expression) =>
        expression is LiteralExpressionSyntax literal && literal.IsKind(SyntaxKind.StringLiteralExpression) ? literal.Token.ValueText : null;

    private static List<MappedEndpoint> Endpoints(SyntaxTree tree, SyntaxWalk walk)
    {
        List<MappedEndpoint> found = [];
        Dictionary<SyntaxNode, Dictionary<string, ExpressionSyntax?>> variables = [];
        foreach (InvocationExpressionSyntax call in walk.Invocations)
        {
            if (call.Expression is not MemberAccessExpressionSyntax { Name.Identifier.ValueText: var name } access
                || name is not ("MapGet" or "MapPost" or "MapPut" or "MapDelete" or "MapPatch" or "MapMethods")
                || TextOf(call.ArgumentList.Arguments.FirstOrDefault()?.Expression) is not { } template
                || Prefix(access.Expression, variables) is not { } prefix)
            {
                continue;
            }

            HashSet<string> declared = call.ArgumentList.DescendantNodes().Select(n => DeclaredIdentifier(n).ValueText).Where(n => n.Length > 0).ToHashSet(StringComparer.Ordinal);
            FileLinePositionSpan span = tree.GetLineSpan(call.Span);
            MappedEndpoint endpoint = new(null, $"{prefix.Template}/{template}", prefix.Method, span.StartLinePosition.Line + 1, span.EndLinePosition.Line + 1)
            {
                Names = Compact(TypeNames(call.ArgumentList.DescendantNodes().OfType<SimpleNameSyntax>(), declared, null)),
                Accessed = Compact(call.ArgumentList.DescendantNodes().OfType<MemberAccessExpressionSyntax>().Select(a => a.Name.Identifier.ValueText).ToHashSet(StringComparer.Ordinal)),
                Type = call.Ancestors().OfType<TypeDeclarationSyntax>().FirstOrDefault()?.Identifier.ValueText,
            };
            found.AddRange(Verbs(name, call).Select(verb => endpoint with { Verb = verb }));
        }

        return found;
    }

    /// <summary>The methods a call maps: MapGet's one, or those in the list given to MapMethods. A list that isn't written out there maps nothing we can name.</summary>
    private static IEnumerable<string> Verbs(string name, InvocationExpressionSyntax call)
    {
        if (name != "MapMethods")
        {
            return [name["Map".Length..].ToUpperInvariant()];
        }

        return call.ArgumentList.Arguments.Count < 2 ? []
            : call.ArgumentList.Arguments[1].Expression.DescendantNodesAndSelf().OfType<ExpressionSyntax>()
                .Select(e => TextOf(e) ?? (e is MemberAccessExpressionSyntax { Expression: IdentifierNameSyntax { Identifier.ValueText: "HttpMethods" }, Name.Identifier.ValueText: var method } ? method : null))
                .OfType<string>().Select(v => v.ToUpperInvariant()).Distinct(StringComparer.Ordinal);
    }

    /// <summary><c>app.MapGroup("/api/orders").MapOrders()</c>: what the routes a method maps start with.</summary>
    private static List<(string Method, string Prefix)> GroupCalls(SyntaxWalk walk)
    {
        List<(string, string)> found = [];
        Dictionary<SyntaxNode, Dictionary<string, ExpressionSyntax?>> variables = [];
        foreach (InvocationExpressionSyntax call in walk.Invocations)
        {
            if (call.Expression is not MemberAccessExpressionSyntax { Name.Identifier.ValueText: var name } access || !name.StartsWith("Map", StringComparison.Ordinal))
            {
                continue;
            }

            // MapOrders(app.MapGroup("/api/orders")) is the same call written the other way.
            ExpressionSyntax target = access.Expression is IdentifierNameSyntax type && char.IsUpper(type.Identifier.ValueText[0]) && call.ArgumentList.Arguments is [var only] ? only.Expression : access.Expression;
            if (Prefix(target, variables) is { Method: null, Template.Length: > 0 } prefix)
            {
                found.Add((name, prefix.Template));
            }
        }

        return found;
    }

    /// <summary>What the routes mapped on an expression start with; null when a group's route isn't written out.</summary>
    private static (string Template, string? Method)? Prefix(ExpressionSyntax target, Dictionary<SyntaxNode, Dictionary<string, ExpressionSyntax?>> variables)
    {
        string template = "";
        int groups = 0;
        for (int step = 0; step < MaxChain && groups <= MaxGroups; step++)
        {
            switch (target)
            {
                case InvocationExpressionSyntax { Expression: MemberAccessExpressionSyntax inner } call:
                    if (inner.Name.Identifier.ValueText == "MapGroup")
                    {
                        if (TextOf(call.ArgumentList.Arguments.FirstOrDefault()?.Expression) is not { } group)
                        {
                            return null;
                        }

                        template = $"/{group}/{template}";
                        groups++;
                    }

                    target = inner.Expression;
                    continue;
                case IdentifierNameSyntax { Identifier.ValueText: var name }:
                    if (target.FirstAncestorOrSelf<BaseMethodDeclarationSyntax>() is { } method && method.ParameterList.Parameters.Any(p => p.Identifier.ValueText == name))
                    {
                        return (template, (method as MethodDeclarationSyntax)?.Identifier.ValueText);
                    }

                    // var orders = app.MapGroup("/api/orders").WithTags("Orders");
                    if (target.Ancestors().FirstOrDefault(a => a is BaseMethodDeclarationSyntax or CompilationUnitSyntax) is not { } scope)
                    {
                        return (template, null);
                    }

                    if (!variables.TryGetValue(scope, out Dictionary<string, ExpressionSyntax?>? declared))
                    {
                        variables[scope] = declared = scope.DescendantNodes().OfType<VariableDeclaratorSyntax>().GroupBy(v => v.Identifier.ValueText, StringComparer.Ordinal)
                            .ToDictionary(g => g.Key, g => g.First().Initializer?.Value, StringComparer.Ordinal);
                    }

                    ExpressionSyntax? value = declared.GetValueOrDefault(name);
                    if (value is not InvocationExpressionSyntax)
                    {
                        return (template, null);
                    }

                    target = value;
                    groups++;
                    continue;
                default:
                    return (template, null);
            }
        }

        return null;
    }
}
