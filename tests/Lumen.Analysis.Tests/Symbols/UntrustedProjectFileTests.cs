using Lumen.Roslyn.Symbols;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Emit;

namespace Lumen.Analysis.Tests.Symbols;

/// <summary>
/// Project files belong to whoever wrote the pull request. What they name (packages, framework packs, assemblies by
/// hint path) is looked up on this machine, so a name must never choose where: only inside the NuGet folder, the SDK's
/// packs, and the repository's own files.
/// </summary>
public sealed class UntrustedProjectFileTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "lumen-untrusted-" + Guid.NewGuid().ToString("N")[..10]);

    public UntrustedProjectFileTests() => Directory.CreateDirectory(NuGet);

    private string NuGet => Path.Combine(_root, "nuget");

    private string Outside => Path.Combine(_root, "outside");

    public void Dispose()
    {
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    [Theory]
    [InlineData("Newtonsoft.Json")]
    [InlineData("Microsoft.AspNetCore.App.Ref")]
    [InlineData("xunit.runner.visualstudio")]
    [InlineData("My_Package-2")]
    public void APlainNameIsAPackageId(string id) => Assert.True(NuGetCache.IsPackageId(id));

    [Theory]
    [InlineData("")]
    [InlineData(null)]
    [InlineData("..")]
    [InlineData(".")]
    [InlineData(@"..\..\somewhere")]
    [InlineData("../somewhere")]
    [InlineData(@"C:\Users\someone\folder")]
    [InlineData("C:folder")]
    [InlineData(@"\\host.invalid\share\package")]
    [InlineData("//host.invalid/share/package")]
    [InlineData("name with spaces")]
    [InlineData("name*")]
    public void AnythingThatCouldBeAPathIsNotAPackageId(string? id) => Assert.False(NuGetCache.IsPackageId(id));

    [Fact]
    public void AnIdLongerThanNuGetAllowsIsNotAPackageId() => Assert.False(NuGetCache.IsPackageId(new string('a', 101)));

    [Fact]
    public async Task APackageNamedByAPathIsNeverLookedUp()
    {
        // A folder laid out like an installed package, somewhere that isn't the NuGet folder.
        string planted = Path.Combine(Outside, "planted", "1.0.0");
        Directory.CreateDirectory(Path.Combine(planted, "lib", "net8.0"));
        await File.WriteAllTextAsync(Path.Combine(planted, ".nupkg.metadata"), "{}");
        await File.WriteAllBytesAsync(Path.Combine(planted, "lib", "net8.0", "Planted.dll"), Compile("Planted", "namespace Planted { public class Thing { } }"));

        // The same package where packages belong, to show the lookup itself works.
        string installed = Path.Combine(NuGet, "installed", "1.0.0");
        Directory.CreateDirectory(Path.Combine(installed, "lib", "net8.0"));
        await File.WriteAllTextAsync(Path.Combine(installed, ".nupkg.metadata"), "{}");
        await File.WriteAllBytesAsync(Path.Combine(installed, "lib", "net8.0", "Installed.dll"), Compile("Installed", "namespace Installed { public class Thing { } }"));

        using CodeWorkspace workspace = await BuildAsync(new()
        {
            ["src/App/App.csproj"] = $"""
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup><TargetFramework>net8.0</TargetFramework></PropertyGroup>
                  <ItemGroup>
                    <PackageReference Include="Installed" Version="1.0.0" />
                    <PackageReference Include="{Path.Combine(Outside, "planted")}" Version="1.0.0" />
                    <PackageReference Include="..\outside\planted" Version="1.0.0" />
                  </ItemGroup>
                </Project>
                """,
            ["src/App/A.cs"] = "class A { }\n",
        });

        WorkspaceProject app = workspace.Projects.Single(p => p.File.Name == "App");
        Assert.Equal(["Installed 1.0.0"], app.PackagesFound);
        Assert.Equal(2, app.PackagesMissing.Count);
        Assert.DoesNotContain(References(workspace), path => path.StartsWith(Outside, StringComparison.OrdinalIgnoreCase));
        Assert.Contains(References(workspace), path => path.EndsWith("Installed.dll", StringComparison.Ordinal));
    }

    [Fact]
    public async Task AFrameworkPackNamedByAPathIsNeverLookedUp()
    {
        // A folder laid out like a reference pack ("<name>.Ref/<version>/ref/<framework>"), outside the SDK.
        string pack = Path.Combine(Outside, "pack");
        Directory.CreateDirectory(Path.Combine(pack + ".Ref", "8.0.0", "ref", "net8.0"));
        await File.WriteAllBytesAsync(Path.Combine(pack + ".Ref", "8.0.0", "ref", "net8.0", "Planted.dll"), Compile("Planted", "namespace Planted { public class Thing { } }"));

        using CodeWorkspace workspace = await BuildAsync(new()
        {
            ["src/App/App.csproj"] = $"""
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup><TargetFramework>net8.0</TargetFramework></PropertyGroup>
                  <ItemGroup><FrameworkReference Include="{pack}" /></ItemGroup>
                </Project>
                """,
            ["src/App/A.cs"] = "class A { }\n",
        });

        Assert.Single(workspace.Projects);
        Assert.DoesNotContain(References(workspace), path => path.StartsWith(Outside, StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task AnAssemblyTheRepositoryHoldsIsReadFromItsFiles()
    {
        byte[] vendor = Compile("Vendor", "namespace Vendor { public class Thing { } }");
        Dictionary<string, string> files = LegacyProjectUsingVendor();

        // Nothing is on disk: the bytes come from the side's own files, as a pull request's do from git.
        List<string> asked = new List<string>();
        using CodeWorkspace workspace = await BuildAsync(files, (wanted, _) =>
        {
            asked.AddRange(wanted);
            Dictionary<string, byte[]> found = new Dictionary<string, byte[]>();
            if (wanted.Contains("lib/Vendor.dll"))
            {
                found["lib/Vendor.dll"] = vendor;
            }

            return Task.FromResult<IReadOnlyDictionary<string, byte[]>>(found);
        });

        Assert.Equal(["lib/Vendor.dll"], asked);
        Assert.DoesNotContain("Vendor", workspace.Projects.Single(p => p.File.Name == "Old").AssembliesMissing);
        Assert.Equal("Vendor.Thing", await FieldTypeAsync(workspace, "legacy/Uses.cs"));
    }

    [Fact]
    public async Task AHintPathOutsideTheRepositoryIsNeverRead()
    {
        List<string> asked = new List<string>();
        using CodeWorkspace workspace = await BuildAsync(LegacyProjectUsingVendor(), (wanted, _) =>
        {
            asked.AddRange(wanted);
            return Task.FromResult<IReadOnlyDictionary<string, byte[]>>(new Dictionary<string, byte[]>());
        });

        Assert.DoesNotContain(asked, path => path.Contains("Elsewhere", StringComparison.Ordinal));
        Assert.Contains("Elsewhere", workspace.Projects.Single(p => p.File.Name == "Old").AssembliesMissing);
    }

    [Fact]
    public async Task WithoutAWayToReadItAnAssemblyInTheRepositoryIsReportedMissing()
    {
        using CodeWorkspace workspace = await BuildAsync(LegacyProjectUsingVendor());

        Assert.Contains("Vendor", workspace.Projects.Single(p => p.File.Name == "Old").AssembliesMissing);
    }

    private static Dictionary<string, string> LegacyProjectUsingVendor() => new()
    {
        ["legacy/Old.csproj"] = """
            <?xml version="1.0" encoding="utf-8"?>
            <Project ToolsVersion="15.0" xmlns="http://schemas.microsoft.com/developer/msbuild/2003">
              <PropertyGroup>
                <TargetFrameworkVersion>v4.8</TargetFrameworkVersion>
                <AssemblyName>Old</AssemblyName>
              </PropertyGroup>
              <ItemGroup>
                <Reference Include="System" />
                <Reference Include="Vendor, Version=1.0.0.0">
                  <HintPath>..\lib\Vendor.dll</HintPath>
                </Reference>
                <Reference Include="Elsewhere">
                  <HintPath>..\..\outside\Elsewhere.dll</HintPath>
                </Reference>
              </ItemGroup>
              <ItemGroup><Compile Include="Uses.cs" /></ItemGroup>
            </Project>
            """,
        ["legacy/Uses.cs"] = "namespace Legacy { public class Uses { public Vendor.Thing Thing; } }\n",
        ["lib/Vendor.dll"] = "",
    };

    private Task<CodeWorkspace> BuildAsync(
        Dictionary<string, string> texts,
        Func<IReadOnlyList<string>, CancellationToken, Task<IReadOnlyDictionary<string, byte[]>>>? readBytes = null)
    {
        CodeFiles files = new CodeFiles("", [.. texts.Keys], (wanted, _) =>
            Task.FromResult<IReadOnlyDictionary<string, string>>(wanted.Where(texts.ContainsKey).ToDictionary(p => p, p => texts[p].Replace("\r\n", "\n", StringComparison.Ordinal))))
        {
            ReadBytesAsync = readBytes,
        };
        return CodeWorkspace.BuildAsync(files, new CodeWorkspaceOptions { References = new ReferenceLocator(nugetRoot: NuGet) });
    }

    private static List<string> References(CodeWorkspace workspace) =>
        [.. workspace.Solution.Projects.SelectMany(p => p.MetadataReferences).OfType<PortableExecutableReference>().Select(r => r.FilePath ?? "")];

    private static async Task<string> FieldTypeAsync(CodeWorkspace workspace, string path)
    {
        Document document = workspace.DocumentFor(path)!;
        SemanticModel model = (await document.GetSemanticModelAsync())!;
        VariableDeclarationSyntax field = (await document.GetSyntaxRootAsync())!.DescendantNodes().OfType<VariableDeclarationSyntax>().Single();
        ITypeSymbol type = model.GetTypeInfo(field.Type).Type!;
        Assert.NotEqual(TypeKind.Error, type.TypeKind);
        return type.ToDisplayString();
    }

    /// <summary>A small real assembly, compiled here.</summary>
    private static byte[] Compile(string name, string source)
    {
        CSharpCompilation compilation = CSharpCompilation.Create(
            name,
            [CSharpSyntaxTree.ParseText(source)],
            [MetadataReference.CreateFromFile(typeof(object).Assembly.Location)],
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        using MemoryStream stream = new MemoryStream();
        EmitResult result = compilation.Emit(stream);
        Assert.True(result.Success, string.Join("; ", result.Diagnostics));
        return stream.ToArray();
    }
}
