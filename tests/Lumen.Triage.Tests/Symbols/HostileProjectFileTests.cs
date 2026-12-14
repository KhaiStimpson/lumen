using System.Text;
using Lumen.Code.Symbols;

namespace Lumen.Triage.Tests.Symbols;

/// <summary>
/// Project files, monikers, versions and doc comments are a pull request's text. Whatever they say, reading them ends
/// with an answer: no stack overflow (which would kill the engine), no exception, no runaway time or memory.
/// </summary>
public sealed class HostileProjectFileTests
{
    private const string ProjectPath = "src/Contoso.Shop/Contoso.Shop.csproj";

    private static ProjectFile Read(string project) =>
        ProjectFileReader.Read(ProjectPath, p => p == ProjectPath ? project : null, _ => false);

    private static string Repeat(string text, int count) => string.Concat(Enumerable.Repeat(text, count));

    [Fact]
    public void DeeplyNestedChooseIsBoundedNotOverflowed()
    {
        string project = "<Project Sdk=\"Microsoft.NET.Sdk\">" + Repeat("<Choose><When Condition=\"true\">", 20_000)
            + "<PropertyGroup><AssemblyName>Deep</AssemblyName></PropertyGroup>" + Repeat("</When></Choose>", 20_000) + "</Project>";

        ProjectFile file = Read(project);

        Assert.NotNull(file.Problem);
    }

    [Fact]
    public void ChooseNestedPastTheLimitIsNotWalked()
    {
        static string Nested(int levels) => "<Project Sdk=\"Microsoft.NET.Sdk\">" + Repeat("<Choose><When Condition=\"true\">", levels)
            + "<PropertyGroup><AssemblyName>Deep</AssemblyName></PropertyGroup>" + Repeat("</When></Choose>", levels) + "</Project>";

        Assert.Equal("Deep", Read(Nested(3)).AssemblyName);
        Assert.Equal("Contoso.Shop", Read(Nested(40)).AssemblyName);
    }

    [Theory]
    [InlineData('!')]
    [InlineData('(')]
    public void AConditionNestedTooDeeplyCountsAsUnparseable(char opener)
    {
        string condition = opener == '!' ? new string('!', 20_000) + "false" : new string('(', 20_000) + "false" + new string(')', 20_000);
        string project = $"<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup Condition=\"{condition}\"><AssemblyName>Fallback</AssemblyName></PropertyGroup></Project>";

        ProjectFile file = Read(project);

        Assert.Null(file.Problem);
        Assert.Equal("Fallback", file.AssemblyName);
    }

    [Fact]
    public void AShallowConditionStillEvaluates()
    {
        string project = "<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup Condition=\"!(!(false))\"><AssemblyName>Wrong</AssemblyName></PropertyGroup></Project>";

        Assert.Equal("Contoso.Shop", Read(project).AssemblyName);
    }

    [Fact]
    public void DeeplyNestedElementsAreRejected()
    {
        string project = "<Project Sdk=\"Microsoft.NET.Sdk\">" + Repeat("<PropertyGroup><a>", 20_000) + "x" + Repeat("</a></PropertyGroup>", 20_000) + "</Project>";

        ProjectFile file = Read(project);

        Assert.Equal("the project file is nested too deeply", file.Problem);
    }

    [Fact]
    public void ADeeplyNestedImportIsSkipped()
    {
        Dictionary<string, string> files = new()
        {
            [ProjectPath] = "<Project Sdk=\"Microsoft.NET.Sdk\"><Import Project=\"deep.props\" /></Project>",
            ["src/Contoso.Shop/deep.props"] = "<Project>" + Repeat("<PropertyGroup><a>", 20_000) + "x" + Repeat("</a></PropertyGroup>", 20_000) + "</Project>",
        };

        ProjectFile file = ProjectFileReader.Read(ProjectPath, p => files.GetValueOrDefault(p), files.ContainsKey);

        Assert.Null(file.Problem);
        Assert.Equal("Contoso.Shop", file.AssemblyName);
    }

    [Fact]
    public void ASelfDoublingPropertyIsCapped()
    {
        StringBuilder project = new("<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><A>x</A></PropertyGroup>");
        for (int i = 0; i < 60; i++)
        {
            project.Append("<PropertyGroup><A>$(A)$(A)</A></PropertyGroup>");
        }

        project.Append("<PropertyGroup><AssemblyName>$(A)$(A)$(A)</AssemblyName></PropertyGroup></Project>");

        ProjectFile file = Read(project.ToString());

        Assert.InRange(file.AssemblyName.Length, 1, 64 * 1024);
    }

    [Theory]
    [InlineData("C:/Windows/win.ini")]
    [InlineData("../../../../outside.props")]
    [InlineData("/etc/passwd")]
    public void AnExistsConditionOutsideTheRepositoryIsFalseAndNeverAsked(string path)
    {
        string project = $"<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup Condition=\"Exists('{path}')\"><AssemblyName>Outside</AssemblyName></PropertyGroup></Project>";
        List<string> asked = [];

        ProjectFile file = ProjectFileReader.Read(ProjectPath, p => p == ProjectPath ? project : null, p =>
        {
            asked.Add(p);
            return true;
        });

        Assert.Equal("Contoso.Shop", file.AssemblyName);
        Assert.All(asked, p => Assert.False(p.Contains(':', StringComparison.Ordinal) || p.Contains("..", StringComparison.Ordinal) || p.StartsWith('/')));
    }

    [Theory]
    [InlineData("net48999999999999")]
    [InlineData("net4\u0668")]
    [InlineData("net\u0664\u0668")]
    [InlineData("net4.\u0668")]
    [InlineData("net2147483647.0")]
    [InlineData("net99999999.0")]
    [InlineData("netcoreapp99999999999.0")]
    [InlineData("v1000.0")]
    public void AnAbsurdMonikerIsUnknown(string moniker) => Assert.False(TargetFramework.Parse(moniker).IsKnown);

    [Fact]
    public void AnAbsurdMonikerInAProjectFileIsSkipped()
    {
        ProjectFile file = Read("<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><TargetFrameworks>net48999999999999;net8.0</TargetFrameworks></PropertyGroup></Project>");

        Assert.Null(file.Problem);
        Assert.Equal("net8.0", Assert.Single(file.Frameworks).Moniker);
    }

    [Fact]
    public void PreprocessorSymbolsOfAHugeMajorVersionStayFew()
    {
        TargetFramework huge = new(FrameworkFamily.NetCore, new Version(int.MaxValue, 0));

        Assert.InRange(huge.PreprocessorSymbols().Count(), 1, 200);
    }

    [Fact]
    public void RankingHugeVersionsDoesNotOverflow()
    {
        TargetFramework target = new(FrameworkFamily.NetCore, new Version(int.MaxValue, 0));
        TargetFramework[] candidates = [TargetFramework.Parse("net5.0"), new(FrameworkFamily.NetCore, new Version(21_474_837, 0))];

        Assert.Equal(21_474_837, target.Best(candidates, f => f)!.Version.Major);
    }

    [Theory]
    [InlineData("99999999999")]
    [InlineData("1.99999999999.0")]
    [InlineData("\u0663.0")]
    [InlineData("1.\u0663")]
    public void AnUnparseableNuGetVersionIsNull(string text)
    {
        Assert.Null(NuGetVersion.Parse(text));
        Assert.Null(VersionRange.Parse(text).Min);
    }

    [Theory]
    [InlineData("[")]
    [InlineData("(")]
    public void ALoneBracketIsAnOpenRange(string text)
    {
        VersionRange range = VersionRange.Parse(text);

        Assert.Null(range.Min);
        Assert.Null(range.Max);
    }

    [Fact]
    public void DeeplyNestedDocCommentParagraphsAreBounded()
    {
        string xml = "<summary>start " + Repeat("<para>", 20_000) + "deep" + Repeat("</para>", 20_000) + "</summary>";

        DocComment comment = DocComments.Parse(xml);

        Assert.StartsWith("start", comment.Summary, StringComparison.Ordinal);
        Assert.DoesNotContain("deep", comment.Summary, StringComparison.Ordinal);
    }

    [Fact]
    public void DeeplyNestedSeeElementsAreBounded()
    {
        string xml = "<summary>start " + Repeat("<see>", 20_000) + "deep" + Repeat("</see>", 20_000) + "</summary>";

        DocComment comment = DocComments.Parse(xml);

        Assert.StartsWith("start", comment.Summary, StringComparison.Ordinal);
    }
}
