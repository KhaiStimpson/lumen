using Lumen.Code;
using Lumen.Code.Flags;
using Lumen.Code.Slicing;
using Lumen.Code.Triage;
using Lumen.Domain;
using Lumen.TestSupport;
using Lumen.Triage.Tests.Support;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace Lumen.Triage.Tests;

/// <summary>
/// A pull request's C# is attacker-controlled. Roslyn's parser recurses without a stack guard on some shapes (generic
/// argument scans, parentheses, interpolations, patterns, nested <c>#if</c>, doc-comment XML), and a stack overflow
/// kills the engine outright. Such files are not parsed: they read as a file with an error, and everything else still works.
/// </summary>
public sealed class HostileCSharpTests
{
    public static TheoryData<string> DeepShapes() => new()
    {
        "class C { " + string.Concat(Enumerable.Repeat("a<", 20_000)) + " }",
        "class C { void M() { " + string.Concat(Enumerable.Repeat("a<", 20_000)) + " } }",
        "class C { bool X = " + string.Concat(Enumerable.Repeat("a < ", 100_000)) + "b; }",
        "class C { int X = " + new string('(', 20_000) + "1" + new string(')', 20_000) + "; }",
        "class C { " + new string('(', 20_000) + " }",
        "class C { string X = " + string.Concat(Enumerable.Repeat("$\"{", 5_000)) + "1" + new string('}', 5_000) + "\"; }",
        "class C { bool X = a is " + string.Concat(Enumerable.Repeat("not ", 50_000)) + "null; }",
        "class C { int[] F = " + new string('[', 50_000) + new string(']', 50_000) + "; }",
        string.Concat(Enumerable.Repeat("#if A\n", 50_000)) + string.Concat(Enumerable.Repeat("#endif\n", 50_000)) + "class C { }",
        "/// " + string.Concat(Enumerable.Repeat("<a>", 20_000)) + "\nclass C { }",
        Body("return o" + Repeat("?.a", 6_000) + ";"),
        Body("return o" + Repeat("?.a<int, int>()", 6_000) + ";"),
        Body("return " + Repeat("o ?? ", 6_000) + "o;"),
        Body("return o" + Repeat(" as object", 6_000) + ";"),
        Body("return " + Repeat("b ? 1 : ", 6_000) + "2;"),
        Body("return " + Repeat("!", 6_000) + "b;"),
        Body("return o" + Repeat(" with { }", 6_000) + ";"),
        Body("return from x in o " + Repeat("select x into x ", 6_000) + "select x;"),
        Body("return " + Repeat("o ?? 1 + ", 6_000) + "2;"),
        Body("return " + Repeat("(int)-", 6_000) + "1;"),
        Body("return " + Repeat("- + ", 6_000) + "1;"),
        Body("return " + Repeat("await (int)-", 6_000) + "1;"),
        Body("return p" + Repeat("->a", 6_000) + ";"),
        Body(Repeat("if (b) { } else ", 6_000) + "{ }"),
        "class C { " + Repeat("=>%>", 6_000) + " }",
        "namespace N" + Repeat(".N", 6_000) + " { class C { } }",

        // Hidden from a scan that reads a line, a comment or a format string where Roslyn reads code.
        "//\u2028" + Body("return o" + Repeat("?.a", 6_000) + ";"),
        "#if X\n/*\n#endif\n" + Body("return o" + Repeat("?.a", 6_000) + ";") + "\n//*/\n",
        Body("var s = $\"{o:\"\"\"; return o" + Repeat("?.a", 6_000) + ";"),
        Body(Inferred(i => $"var a{i} = a{i - 1}; ")),
        Body(Inferred(i => $"var (a{i}, _) = (a{i - 1}, 1); ")),
        Body(Inferred(i => $"F(a{i - 1}, out var a{i}); ")),
        Body(Inferred(i => $"_ = a{i - 1} is var a{i}; ")),
        Body(Inferred(i => $"var a{i} = new {{ X = a{i - 1} }}.X; ")),
        Body(Inferred(i => $"const int a{i} = a{i - 1} + 1; ")),
        Body("const int a0 = 1" + string.Concat(Enumerable.Range(1, 2_000).Select(i => $", a{i} = a{i - 1}")) + ";"),
        Body(Inferred(i => $"var a{i} = a{i - 1}; System.Action f{i} = static () => {{ var a{i} = 0; }}; ")),

        // Two spellings of one name: an escape, and a character that is not part of it.
        Body(Inferred(i => $"var \\u0061{i} = a{i - 1}; ")),
        Body(Inferred(i => $"var a\u200d{i} = a{i - 1}; ")),

        // A class that is no class: what follows is a method's body, not members.
        "class C { void M<T>() where T : notnull class { const int a0 = 1; " + string.Concat(Enumerable.Range(1, 2_000).Select(i => $"const int a{i} = a{i - 1}; ")) + "} }",
        "class C { class void M() { const int a0 = 1; " + string.Concat(Enumerable.Range(1, 2_000).Select(i => $"const int a{i} = a{i - 1}; ")) + "} }",

        // A comparison that turns out to be type arguments after all.
        "class C { A" + Repeat("<1, 1>.A", 6_000) + " x; }",
        "class C { A" + Repeat("<x => 1, 1>.A", 6_000) + " x; }",
    };

    private static string Repeat(string text, int count) => string.Concat(Enumerable.Repeat(text, count));

    private static string Body(string statements) => "class C { object o; bool b; object M() { " + statements + " } }";

    /// <summary>Locals that each take their type from the one before: Roslyn infers them by recursion.</summary>
    private static string Inferred(Func<int, string> declaration) => "var a0 = 1; " + string.Concat(Enumerable.Range(1, 2_000).Select(declaration));

    [Theory]
    [MemberData(nameof(DeepShapes))]
    public void APathologicallyNestedFileReadsAsAFileWithAnErrorInsteadOfOverflowingTheStack(string text)
    {
        SyntaxTree tree = CSharpSource.Parse(text, CSharpParseOptions.Default, "src/Deep.cs");

        Assert.Contains(tree.GetDiagnostics(), d => d.Severity == DiagnosticSeverity.Error);
        Assert.Null(CodeFingerprint.Of(text));
        Assert.Empty(CSharpReader.Read("src/Deep.cs", text).Types);
    }

    [Fact]
    public void RedFlagDetectionSurvivesADeepFile()
    {
        string head = "class C { void M() { " + string.Concat(Enumerable.Repeat("a<", 20_000)) + " } }";
        PullRequestSnapshot snapshot = TestDiffs.Snapshot(TestDiffs.RewrittenFile("src/Deep.cs", "class C { }", head));
        TriageSources sources = new(new Dictionary<string, string> { ["src/Deep.cs"] = "class C { }" }, new Dictionary<string, string> { ["src/Deep.cs"] = head });

        Assert.Empty(RedFlags.Detect(snapshot, sources, new ReviewSettings()));
    }

    [Fact]
    public void NoFixtureFileIsTooDeepToRead()
    {
        string fixtures = Path.GetDirectoryName(FixtureRepository.FixtureDirectory)!;
        List<string> files = Directory.EnumerateFiles(fixtures, "*.cs", SearchOption.AllDirectories).ToList();

        Assert.NotEmpty(files);
        Assert.All(files, f => Assert.False(CSharpSource.IsTooDeep(File.ReadAllText(f)), f));
    }

    [Fact]
    public void OrdinaryNestingIsRead()
    {
        string text = "class C { int X = " + new string('(', 60) + "1" + new string(')', 60) + "; Dictionary<string, List<Tuple<int, Func<int, bool>>>> F; bool G = a < b && c < d && e < f; }";

        Assert.False(CSharpSource.IsTooDeep(text));
        Assert.DoesNotContain(CSharpSource.Parse(text, CSharpParseOptions.Default, "src/C.cs").GetDiagnostics(), d => d.Severity == DiagnosticSeverity.Error);
    }

    public static TheoryData<string> OrdinaryLongFiles() => new()
    {
        // Many short statements, members, attributes and labels are not a chain, however long the file.
        Body(Repeat("o = o?.a ?? o; ", 5_000)),
        "class C { " + string.Concat(Enumerable.Range(0, 3_000).Select(i => $"[A(1)] [B] public int M{i}() {{ var x = {i}; var y = x; return y; }} ")) + "}",
        "class C { int[] F = [" + Repeat("1 + 2, ", 5_000) + "0]; }",
        Body("switch (o) { " + string.Concat(Enumerable.Range(0, 2_000).Select(i => $"case {i}: ")) + "return 1; }"),
        Body(string.Concat(Enumerable.Range(0, 2_000).Select(i => $"foreach (var x{i} in o) {{ var y = x{i}; }} "))),
        Body("return \"a\"" + Repeat(" + \"a\" + o.Name(1)", 5_000) + ";"),
        Body("return b" + Repeat(" || o.a == 1 && o.b != -2", 5_000) + ";"),
        "/* " + Repeat("some words about nothing ", 5_000) + "*/ class C { }",
        "#if DEBUG\nclass C { string s = @\"\n text # here\"; }\n#endif\n",
        "#if DEBUG\nclass C { string s = @\"\n#nullable enable\n#region A\"; }\n#endif\n",
        "class C { object F = new Func<int, bool>[] { " + Repeat("x => x < 1, ", 180) + "}; }",
        "class C { bool M(object o) => o is " + Repeat("Kind.A or ", 2_000) + "Kind.B; }",
        "class C { void A() { } " + Repeat("[InlineData(1)] ", 3_000) + "void B(int x) { } }",
        "class C { const int A0 = 1; " + string.Concat(Enumerable.Range(1, 2_000).Select(i => $"const int A{i} = A{i - 1} + 1; ")) + "}",
        "class C { " + string.Concat(Enumerable.Range(0, 2_000).Select(i => $"bool M{i}(string s) => int.TryParse(s, out var x) && x > {i}; ")) + "}",
    };

    [Theory]
    [MemberData(nameof(OrdinaryLongFiles))]
    public void ALongFileOfOrdinaryStatementsIsRead(string text) => Assert.False(CSharpSource.IsTooDeep(text));
}
