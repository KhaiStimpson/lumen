using Lumen.Code.Symbols;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Lumen.Triage.Tests.Symbols;

/// <summary>
/// The code workspace built from project XML alone on a synthetic repository: project
/// references (transitive), &lt;Using&gt; items from Directory.Build.props, SDK implicit usings, Compile Remove, an
/// old-style project, a broken project file, loose files, and a package that isn't in the NuGet cache.
/// </summary>
public sealed class CodeWorkspaceTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "lumen-symbols-" + Guid.NewGuid().ToString("N")[..10]);
    private readonly string _emptyNuGet = Path.Combine(Path.GetTempPath(), "lumen-nuget-" + Guid.NewGuid().ToString("N")[..10]);

    public CodeWorkspaceTests()
    {
        Directory.CreateDirectory(_emptyNuGet);
        Write("Directory.Build.props", """
            <Project>
              <PropertyGroup><Nullable>enable</Nullable></PropertyGroup>
              <ItemGroup><Using Include="Acme.Core" /></ItemGroup>
            </Project>
            """);
        Write("src/Directory.Build.props", """
            <Project>
              <ItemGroup>
                <Using Include="System.Text" />
                <Using Include="System.Console" Static="true" />
              </ItemGroup>
            </Project>
            """);
        Write("src/Core/Core.csproj", """
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup>
                <TargetFramework>net10.0</TargetFramework>
                <ImplicitUsings>enable</ImplicitUsings>
                <DefineConstants>$(DefineConstants);ACME_FEATURE</DefineConstants>
              </PropertyGroup>
              <ItemGroup>
                <PackageReference Include="Acme.NotInTheCache" Version="1.2.3" />
                <Compile Remove="Excluded/**" />
                <InternalsVisibleTo Include="App" />
              </ItemGroup>
            </Project>
            """);
        Write("src/Core/Greeter.cs", """
            namespace Acme.Core;

            public class Greeter
            {
                public string Greet(List<string> names)
                {
                    var text = new StringBuilder();
                    foreach (var name in names) text.Append(name);
            #if ACME_FEATURE
                    WriteLine(text);
            #endif
                    return text.ToString();
                }

                internal int Secret => 42;
            }
            """);
        Write("src/Core/Excluded/Skipped.cs", "namespace Acme.Core; public class Skipped { }\n");
        Write("src/Mid/Mid.csproj", """
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup>
              <ItemGroup><ProjectReference Include="..\Core\Core.csproj" /></ItemGroup>
            </Project>
            """);
        Write("src/Mid/Middle.cs", "namespace Acme.Mid; public class Middle { public Acme.Core.Greeter Greeter { get; } = new(); }\n");
        Write("src/App/App.csproj", """
            <Project Sdk="Microsoft.NET.Sdk.Web">
              <PropertyGroup>
                <TargetFrameworks>net48;net10.0</TargetFrameworks>
                <ImplicitUsings>enable</ImplicitUsings>
              </PropertyGroup>
              <ItemGroup><ProjectReference Include="..\Mid\Mid.csproj" /></ItemGroup>
            </Project>
            """);
        Write("src/App/Program.cs", """
            var builder = WebApplication.CreateBuilder(args);
            var greeter = new Greeter();
            var middle = new Acme.Mid.Middle();
            var secret = greeter.Secret;
            builder.Build().Run();
            """);
        Write("legacy/Old.csproj", """
            <?xml version="1.0" encoding="utf-8"?>
            <Project ToolsVersion="15.0" xmlns="http://schemas.microsoft.com/developer/msbuild/2003">
              <PropertyGroup>
                <TargetFrameworkVersion>v4.8</TargetFrameworkVersion>
                <AssemblyName>Old</AssemblyName>
              </PropertyGroup>
              <ItemGroup>
                <Reference Include="System" />
                <Reference Include="System.Data" />
              </ItemGroup>
              <ItemGroup>
                <Compile Include="Old.cs" />
              </ItemGroup>
            </Project>
            """);
        Write("legacy/Old.cs", "namespace Legacy { public class Old { public System.Data.DataTable Table = new System.Data.DataTable(); } }\n");
        Write("legacy/NotCompiled.cs", "namespace Legacy { public class NotCompiled { } }\n");
        Write("broken/Broken.csproj", "<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup>\n");
        Write("scripts/Loose.cs", "public static class Loose { public static int Answer() => 42; }\n");
        Write("src/Core/obj/Debug/Generated.cs", "class ShouldNotAppear { }\n");
    }

    private void Write(string relative, string text)
    {
        string path = Path.Combine(_root, relative.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text.Replace("\r\n", "\n", StringComparison.Ordinal));
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_root, recursive: true);
            Directory.Delete(_emptyNuGet, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    private Task<CodeWorkspace> BuildAsync() =>
        CodeWorkspace.BuildAsync(CodeFiles.FromDirectory(_root), new CodeWorkspaceOptions { References = new ReferenceLocator(nugetRoot: _emptyNuGet) });

    [Fact]
    public async Task EachProjectFileBecomesAProjectWithItsOwnFiles()
    {
        using CodeWorkspace workspace = await BuildAsync();

        List<string> names = workspace.Projects.Select(p => p.IsFallback ? "fallback" : p.File.Name).Order().ToList();
        Assert.Equal(["App", "Core", "fallback", "Mid", "Old"], names);
        Assert.Equal("src/Core/Core.csproj", workspace.DocumentFor("src/Core/Greeter.cs")!.Project.FilePath);
        Assert.False(workspace.Contains("src/Core/Excluded/Skipped.cs"));
        Assert.False(workspace.Contains("src/Core/obj/Debug/Generated.cs"));
        Assert.True(workspace.Contains("legacy/Old.cs"));
        Assert.False(workspace.Contains("legacy/NotCompiled.cs"));
        Assert.Equal(CodeWorkspace.FallbackProjectName, workspace.DocumentFor("scripts/Loose.cs")!.Project.Name);
    }

    [Fact]
    public async Task APathologicallyNestedFileReadsAsAnErrorInsteadOfOverflowingRoslyn()
    {
        Write("scripts/Deep.cs", "class Deep { " + string.Concat(Enumerable.Repeat("a<", 20_000)) + " }");
        using CodeWorkspace workspace = await BuildAsync();

        Document deep = workspace.DocumentFor("scripts/Deep.cs")!;
        SyntaxTree? tree = await Task.Run(() => deep.GetSyntaxTreeAsync());

        Assert.NotNull(tree);
        Assert.Contains(tree.GetDiagnostics(), d => d.Severity == DiagnosticSeverity.Error);
        Assert.DoesNotContain("a<a<", (await tree.GetTextAsync()).ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task PathsThatDifferOnlyByCaseDoNotStopTheWorkspace()
    {
        CodeFiles files = new("", ["src/Order.cs", "src/order.cs"], (wanted, _) =>
            Task.FromResult<IReadOnlyDictionary<string, string>>(wanted.ToDictionary(p => p, _ => "class Order { }", StringComparer.Ordinal)));

        using CodeWorkspace workspace = await CodeWorkspace.BuildAsync(files);

        Assert.NotNull(workspace.DocumentFor("src/Order.cs"));
    }

    [Fact]
    public async Task ABrokenProjectFileIsSkippedWithAReason()
    {
        using CodeWorkspace workspace = await BuildAsync();

        SkippedProject skipped = Assert.Single(workspace.Skipped);
        Assert.Equal("broken/Broken.csproj", skipped.Path);
        Assert.Contains("valid XML", skipped.Reason, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ProjectReferencesAreTransitive()
    {
        using CodeWorkspace workspace = await BuildAsync();

        WorkspaceProject app = workspace.Projects.Single(p => p.File.Name == "App");
        List<string> referenced = workspace.Solution.GetProject(app.Id)!.ProjectReferences.Select(r => workspace.Solution.GetProject(r.ProjectId)!.Name).Order().ToList();
        Assert.Equal(["Core", "Mid"], referenced);
    }

    [Fact]
    public async Task UsingsFromPropsFilesAndTheSdkResolve()
    {
        using CodeWorkspace workspace = await BuildAsync();

        // StringBuilder (src/Directory.Build.props), List (implicit), WriteLine (static using, under a DefineConstants symbol).
        Dictionary<string, string> core = await SymbolsAsync(workspace, "src/Core/Greeter.cs");
        Assert.Equal("System.Text.StringBuilder", core["StringBuilder"]);
        Assert.Equal("System.Collections.Generic.List<string>", core["List"]);
        Assert.StartsWith("System.Console.WriteLine", core["WriteLine"], StringComparison.Ordinal);

        // Greeter comes through the root props' <Using Include="Acme.Core" /> and a transitive reference; WebApplication
        // from the Web SDK's implicit usings and ASP.NET Core reference pack; Secret through InternalsVisibleTo.
        Dictionary<string, string> app = await SymbolsAsync(workspace, "src/App/Program.cs");
        Assert.Equal("Acme.Core.Greeter", app["Greeter"]);
        Assert.Equal("Microsoft.AspNetCore.Builder.WebApplication", app["WebApplication"]);
        Assert.Equal("Acme.Core.Greeter.Secret", app["Secret"]);
    }

    [Fact]
    public async Task MultiTargetingPicksTheNewestDotNetAndOldStyleProjectsReadTheirReferences()
    {
        using CodeWorkspace workspace = await BuildAsync();

        WorkspaceProject app = workspace.Projects.Single(p => p.File.Name == "App");
        Assert.Equal(FrameworkFamily.NetCore, app.File.Framework.Family);
        Assert.Equal(new Version(10, 0), app.File.Framework.Version);

        WorkspaceProject old = workspace.Projects.Single(p => p.File.Name == "Old");
        Assert.Equal(ProjectSdk.Legacy, old.File.Sdk);
        Assert.Equal(FrameworkFamily.NetFramework, old.File.Framework.Family);
        Dictionary<string, string> symbols = await SymbolsAsync(workspace, "legacy/Old.cs");
        Assert.Equal("System.Data.DataTable", symbols["DataTable"]);
    }

    [Fact]
    public async Task APackageMissingFromTheCacheIsReportedAndNothingBreaks()
    {
        using CodeWorkspace workspace = await BuildAsync();

        WorkspaceProject core = workspace.Projects.Single(p => p.File.Name == "Core");
        Assert.Contains("Acme.NotInTheCache 1.2.3", core.PackagesMissing);
        Assert.Equal(1, workspace.Stats.PackagesMissing);

        // Packages flow through project references, as with MSBuild.
        Assert.Contains("Acme.NotInTheCache 1.2.3", workspace.Projects.Single(p => p.File.Name == "App").PackagesMissing);

        // The project still compiles what it can.
        Dictionary<string, string> symbols = await SymbolsAsync(workspace, "src/Core/Greeter.cs");
        Assert.Equal("System.Text.StringBuilder", symbols["StringBuilder"]);
    }

    [Fact]
    public async Task NothingIsWrittenIntoTheRepository()
    {
        List<(string f, DateTime)> before = Directory.EnumerateFiles(_root, "*", SearchOption.AllDirectories).Select(f => (f, File.GetLastWriteTimeUtc(f))).ToList();

        using (CodeWorkspace workspace = await BuildAsync())
        {
            _ = await SymbolsAsync(workspace, "src/App/Program.cs");
        }

        Assert.Equal(before, Directory.EnumerateFiles(_root, "*", SearchOption.AllDirectories).Select(f => (f, File.GetLastWriteTimeUtc(f))).ToList());
    }

    /// <summary>Each simple name in a file → the symbol it binds to (first occurrence), as a display string.</summary>
    private static async Task<Dictionary<string, string>> SymbolsAsync(CodeWorkspace workspace, string path)
    {
        Document document = workspace.DocumentFor(path)!;
        SemanticModel model = (await document.GetSemanticModelAsync())!;
        SyntaxNode root = (await document.GetSyntaxRootAsync())!;
        Dictionary<string, string> result = new(StringComparer.Ordinal);
        foreach (SimpleNameSyntax name in root.DescendantNodes().OfType<SimpleNameSyntax>())
        {
            SymbolInfo info = model.GetSymbolInfo(name);
            ISymbol? symbol = info.Symbol ?? info.CandidateSymbols.FirstOrDefault();
            if (symbol is not null && symbol.Kind != SymbolKind.ErrorType)
            {
                result.TryAdd(name.Identifier.ValueText, symbol is IMethodSymbol { MethodKind: MethodKind.Constructor } ctor ? ctor.ContainingType.ToDisplayString() : symbol.ToDisplayString());
            }
        }

        return result;
    }
}
