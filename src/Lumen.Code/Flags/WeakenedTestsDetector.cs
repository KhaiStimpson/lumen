using System.Globalization;
using System.Text.RegularExpressions;
using Lumen.Domain;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using static Lumen.Code.Flags.RedFlags;

namespace Lumen.Code.Flags;

/// <summary>
/// Weakened tests: a test method deleted, a skip added, asserts removed with no replacement, an assert made vacuous,
/// or <c>.only</c>/<c>xit</c> in JS tests.
/// </summary>
public sealed partial class WeakenedTestsDetector : IRedFlagDetector
{
    private static readonly HashSet<string> TestAttributes = new(StringComparer.Ordinal) { "Fact", "Theory", "Test", "TestMethod", "TestCase" };

    public IEnumerable<RedFlag> Detect(FlagFile file, FlagContext context)
    {
        if (!TestPaths.IsTest(file.Path) && !Regex.IsMatch(file.Path, @"\.(spec|test)\.[jt]s$", RegexOptions.IgnoreCase))
        {
            yield break;
        }

        foreach (DiffLine line in file.AddedCode)
        {
            if (file.IsCSharp && SkipAdded().Match(line.Text) is { Success: true } skip)
            {
                yield return new RedFlag(FlagKind.WeakenedTests, file.Path, DiffSide.Right, line.NewNumber!.Value, $"Test skipped: {InlineCode(skip.Value)} added.");
            }
            else if (file.IsCSharp && Vacuous(line.Text) is { } vacuous)
            {
                yield return new RedFlag(FlagKind.WeakenedTests, file.Path, DiffSide.Right, line.NewNumber!.Value, $"Assert can never fail: {InlineCode(vacuous)}.");
            }
            else if (IsJs(file.Path) && JsFocus().Match(line.Text) is { Success: true } focus)
            {
                yield return new RedFlag(FlagKind.WeakenedTests, file.Path, DiffSide.Right, line.NewNumber!.Value,
                    focus.Value.StartsWith('x') ? $"Test disabled: {InlineCode(focus.Value)}." : $"Only this test runs: {InlineCode(focus.Value)}.");
            }
        }

        if (file.BaseTree is not { } baseTree)
        {
            yield break;
        }

        Dictionary<string, MethodDeclarationSyntax> headMethods = (file.HeadTree?.GetRoot().DescendantNodes().OfType<MethodDeclarationSyntax>() ?? [])
            .GroupBy(m => m.Identifier.ValueText).ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
        HashSet<int> removedLines = file.Removed.Select(l => l.OldNumber!.Value).ToHashSet();
        foreach (MethodDeclarationSyntax test in baseTree.GetRoot().DescendantNodes().OfType<MethodDeclarationSyntax>().Where(IsTest))
        {
            string name = test.Identifier.ValueText;
            if (!headMethods.TryGetValue(name, out MethodDeclarationSyntax? now))
            {
                // Moved to another changed file is not deleted.
                bool movedTo = context.Files.Any(f => f != file && f.HeadTree?.GetRoot().DescendantNodes().OfType<MethodDeclarationSyntax>().Any(m => m.Identifier.ValueText == name && IsTest(m)) == true);
                if (!movedTo && removedLines.Contains(LineOf(test.Identifier)))
                {
                    yield return new RedFlag(FlagKind.WeakenedTests, file.Path, DiffSide.Left, LineOf(test.Identifier), $"Test `{name}` deleted.");
                }

                continue;
            }

            List<InvocationExpressionSyntax> before = Asserts(test);
            List<InvocationExpressionSyntax> after = Asserts(now);
            List<InvocationExpressionSyntax> removedAsserts = before.Where(a => removedLines.Contains(LineOf(a))).ToList();
            if (after.Count < before.Count && removedAsserts.Count > 0)
            {
                int gone = before.Count - after.Count;
                yield return new RedFlag(FlagKind.WeakenedTests, file.Path, DiffSide.Left, LineOf(removedAsserts[0]),
                    string.Create(CultureInfo.InvariantCulture, $"{gone} assert{(gone == 1 ? "" : "s")} removed from `{name}` with no replacement ({before.Count} → {after.Count})."));
            }
        }
    }

    private static bool IsTest(MethodDeclarationSyntax method) => method.AttributeLists.SelectMany(l => l.Attributes).Any(a => TestAttributes.Contains(AttributeName(a)));

    /// <summary>Assert.*, Should*, Verify* and Expect calls in a test body.</summary>
    private static List<InvocationExpressionSyntax> Asserts(MethodDeclarationSyntax method) =>
    [
        .. method.DescendantNodes().OfType<InvocationExpressionSyntax>().Where(i => i.Expression switch
        {
            MemberAccessExpressionSyntax { Expression: IdentifierNameSyntax { Identifier.ValueText: "Assert" or "CollectionAssert" or "StringAssert" } } => true,
            MemberAccessExpressionSyntax { Name.Identifier.ValueText: var n } => n.StartsWith("Should", StringComparison.Ordinal) || n is "Verify" or "VerifyAll",
            _ => false,
        }),
    ];

    private static string? Vacuous(string line)
    {
        if (VacuousLiteral().Match(line) is { Success: true } literal)
        {
            return literal.Value;
        }

        // Assert.Equal(x, x): the expected value replaced with the actual.
        return SameArguments().Match(line) is { Success: true } same && same.Groups["a"].Value.Trim() == same.Groups["b"].Value.Trim() ? same.Value : null;
    }

    [GeneratedRegex(@"\[\s*(Fact|Theory|Test|TestMethod)\s*\(\s*Skip\s*=[^\]]*\]|\[\s*(Ignore|Skip)\b[^\]]*\]")]
    private static partial Regex SkipAdded();

    [GeneratedRegex(@"Assert\.(True\(\s*true\s*\)|False\(\s*false\s*\)|Pass\(\s*\))")]
    private static partial Regex VacuousLiteral();

    [GeneratedRegex(@"Assert\.(Equal|Same|StrictEqual|AreEqual)\((?<a>[^,()]+),(?<b>[^,()]+)\)")]
    private static partial Regex SameArguments();

    [GeneratedRegex(@"\b(it|describe|test)\.only\s*\(|\bx(it|describe|test)\s*\(")]
    private static partial Regex JsFocus();
}
