using System.Text.RegularExpressions;
using Lumen.Domain;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using static Lumen.Code.Flags.RedFlags;

namespace Lumen.Code.Flags;

/// <summary>Swallowed errors: an empty <c>catch</c>, a <c>catch</c> that neither logs nor rethrows, an empty jQuery <c>.fail(…)</c>.</summary>
public sealed partial class SwallowedErrorsDetector : IRedFlagDetector
{
    public IEnumerable<RedFlag> Detect(FlagFile file, FlagContext context)
    {
        HashSet<int> added = file.Added.Select(l => l.NewNumber!.Value).ToHashSet();
        if (file.HeadTree is { } tree)
        {
            foreach (CatchClauseSyntax clause in tree.GetRoot().DescendantNodes().OfType<CatchClauseSyntax>())
            {
                int line = LineOf(clause.CatchKeyword);
                if (!added.Contains(line))
                {
                    continue;
                }

                if (clause.Block.Statements.Count == 0)
                {
                    yield return new RedFlag(FlagKind.SwallowedErrors, file.Path, DiffSide.Right, line, "Empty `catch`: the error is dropped.");
                }
                else if (!Rethrows(clause) && !Logs(clause) && !HandsOn(clause) && !Retries(clause))
                {
                    yield return new RedFlag(FlagKind.SwallowedErrors, file.Path, DiffSide.Right, line, "`catch` neither logs nor rethrows.");
                }
            }
        }

        // TypeScript is read from its syntax, when it can be, by ScriptDetector.
        if (HasScript(file.Path) && file.HeadScript is null)
        {
            foreach (DiffLine line in file.AddedCode.Where(l => EmptyFail().IsMatch(l.Text)))
            {
                yield return new RedFlag(FlagKind.SwallowedErrors, file.Path, DiffSide.Right, line.NewNumber!.Value, $"Empty error handler: {InlineCode(EmptyFail().Match(line.Text).Value)}.");
            }
        }
    }

    private static bool Rethrows(CatchClauseSyntax clause) =>
        clause.Block.DescendantNodes().Any(n => n is ThrowStatementSyntax or ThrowExpressionSyntax);

    /// <summary>A filtered catch inside a loop (<c>when (ex.IsTransient &amp;&amp; retry &lt; max)</c>) retries; the last failure escapes.</summary>
    private static bool Retries(CatchClauseSyntax clause) =>
        clause.Filter is not null && clause.Ancestors().TakeWhile(a => a is not MemberDeclarationSyntax).Any(a => a is ForStatementSyntax or WhileStatementSyntax or DoStatementSyntax or ForEachStatementSyntax);

    /// <summary>The block uses the caught exception (returns its message, wraps it, records it): the error is passed on.</summary>
    private static bool HandsOn(CatchClauseSyntax clause) =>
        clause.Declaration?.Identifier.ValueText is { Length: > 0 } name
        && clause.Block.DescendantNodes().OfType<IdentifierNameSyntax>().Any(i => i.Identifier.ValueText == name);

    /// <summary>A call to a logger: <c>Log*</c>, or any call on something named like a logger.</summary>
    private static bool Logs(CatchClauseSyntax clause) =>
        clause.Block.DescendantNodes().OfType<InvocationExpressionSyntax>().Any(i => i.Expression switch
        {
            MemberAccessExpressionSyntax m => m.Name.Identifier.ValueText.StartsWith("Log", StringComparison.Ordinal)
                || m.Expression.ToString().Contains("log", StringComparison.OrdinalIgnoreCase),
            IdentifierNameSyntax n => n.Identifier.ValueText.StartsWith("Log", StringComparison.Ordinal),
            _ => false,
        });

    [GeneratedRegex(@"\.(fail|catch)\s*\(\s*(function\s*\([^)]*\)|\([^)]*\)\s*=>|\w+\s*=>)\s*\{\s*\}\s*\)")]
    private static partial Regex EmptyFail();
}
