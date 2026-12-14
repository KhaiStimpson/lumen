using Lumen.Code.Symbols.Web;

namespace Lumen.Triage.Tests.Symbols;

/// <summary>
/// Views, scripts and stylesheets in a pull request are attacker-controlled. Nesting past what a real file holds must
/// end in fewer pieces, never in a stack overflow (which kills the engine) or an exception that loses the file.
/// </summary>
public sealed class HostileWebFileTests
{
    public static TheoryData<string> DeepViews() => new()
    {
        string.Concat(Enumerable.Repeat("@{ ", 20_000)),
        string.Concat(Enumerable.Repeat("@if (x) { ", 20_000)),
        string.Concat(Enumerable.Repeat("@{ <p>", 20_000)),
        string.Concat(Enumerable.Repeat("@section S { ", 20_000)),
        string.Concat(Enumerable.Repeat("<p a=\"@{ ", 20_000)),
        string.Concat(Enumerable.Repeat("@{ @<p>", 20_000)),
    };

    [Theory]
    [MemberData(nameof(DeepViews))]
    public void AViewNestedFarPastAnyRealOneParsesWithoutOverflowingTheStack(string text)
    {
        RazorDocument document = RazorDocument.Parse(text);

        Assert.NotEmpty(document.Code.Concat<object>(document.Blocks).Concat(document.Elements));
    }

    [Fact]
    public void MarkupAfterADeepRunIsStillRead()
    {
        const int depth = 5_000;
        string text = string.Concat(Enumerable.Repeat("@if (x) { ", depth)) + new string('}', depth) + "\n<div id=\"after\"></div>";

        RazorDocument document = RazorDocument.Parse(text);

        RazorElement after = Assert.Single(document.Elements, e => e.Name == "div");
        Assert.Equal(text.Length, after.End);
    }

    [Fact]
    public void RealisticNestingIsReadInFull()
    {
        const int depth = 40;
        string text = string.Concat(Enumerable.Repeat("@if (x) { <div>", depth)) + string.Concat(Enumerable.Repeat("</div> }", depth));

        RazorDocument document = RazorDocument.Parse(text);

        Assert.Equal(depth, document.Blocks.Count(b => b.Kind == "if"));
        Assert.Equal(depth, document.Elements.Count(e => e.Name == "div"));
    }

    [Fact]
    public void AnEndTagClosesTheNearestOpenElementOfItsNameAndWhatIsOpenInsideIt()
    {
        const string text = "<a><b><c></b><x></x></y></a>";

        RazorDocument document = RazorDocument.Parse(text);

        int End(string name) => document.Elements.Single(e => e.Name == name).End;
        Assert.Equal(text.IndexOf("</b>", StringComparison.Ordinal) + 4, End("b"));
        Assert.Equal(text.Length, End("a"));
        Assert.Equal(text.IndexOf("</x>", StringComparison.Ordinal) + 4, End("x"));
    }

    [Fact]
    public void DeeplyNestedScriptReadsAsUnparsedInsteadOfThrowing()
    {
        string text = string.Concat(Enumerable.Repeat("a(b,", 10_000));

        ScriptModel model = ScriptModel.Analyze(text, 0, text.Length);

        Assert.Empty(model.Declarations);
    }

    [Fact]
    public void ManyLessVariablesAreEachReadOnce()
    {
        const string text = "@size: 1px;\n.a { width: @size; height: @size; }\n";

        StyleModel model = StyleModel.Analyze(text, sass: false, less: true);

        Assert.Equal(
            [(1, true), (text.IndexOf("@size;", StringComparison.Ordinal) + 1, false), (text.LastIndexOf("@size", StringComparison.Ordinal) + 1, false)],
            model.Names.Where(n => n.Kind == StyleNameKind.Variable).OrderBy(n => n.Start).Select(n => (n.Start, n.IsDefinition)));
    }
}
