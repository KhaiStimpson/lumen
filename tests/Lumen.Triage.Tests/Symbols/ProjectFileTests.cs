using System.Xml.Linq;
using Lumen.Code.Symbols;

namespace Lumen.Triage.Tests.Symbols;

/// <summary>Project files read as XML: frameworks, conditions, central package versions and NuGet version picking.</summary>
public sealed class ProjectFileTests
{
    private static ProjectFile Read(Dictionary<string, string> files, string path) =>
        ProjectFileReader.Read(path, p => files.GetValueOrDefault(p), files.ContainsKey);

    [Theory]
    [InlineData("net10.0", FrameworkFamily.NetCore, "10.0")]
    [InlineData("net8.0-windows", FrameworkFamily.NetCore, "8.0")]
    [InlineData("netcoreapp3.1", FrameworkFamily.NetCore, "3.1")]
    [InlineData("netstandard2.0", FrameworkFamily.NetStandard, "2.0")]
    [InlineData("net48", FrameworkFamily.NetFramework, "4.8")]
    [InlineData("net472", FrameworkFamily.NetFramework, "4.7.2")]
    [InlineData("v4.6.1", FrameworkFamily.NetFramework, "4.6.1")]
    [InlineData("portable-net45+win8", FrameworkFamily.Unknown, "0.0")]
    public void FrameworkMonikersParse(string moniker, FrameworkFamily family, string version)
    {
        TargetFramework framework = TargetFramework.Parse(moniker);
        Assert.Equal(family, framework.Family);
        Assert.Equal(Version.Parse(version), framework.Version);
    }

    [Fact]
    public void APackageFolderIsChosenAsNuGetWould()
    {
        TargetFramework target = TargetFramework.Parse("net8.0");
        string[] folders = ["net462", "netstandard2.0", "netstandard2.1", "net6.0", "net9.0"];
        Assert.Equal("net6.0", target.Best(folders, f => TargetFramework.Parse(f)));
        Assert.Equal("net462", TargetFramework.Parse("net472").Best(folders, f => TargetFramework.Parse(f)));
        Assert.Equal("netstandard2.0", TargetFramework.Parse("net472").Best(["netstandard2.0", "net6.0"], f => TargetFramework.Parse(f)));
        Assert.Null(TargetFramework.Parse("net45").Best(["netstandard2.0", "net6.0"], f => TargetFramework.Parse(f)));
    }

    [Fact]
    public void VersionRangesAreSatisfiedAsNuGetDoes()
    {
        Func<string?, NuGetVersion?> at = NuGetVersion.Parse;
        Assert.True(VersionRange.Parse("1.2.3").Satisfies(at("1.4.0")!));
        Assert.False(VersionRange.Parse("1.2.3").Satisfies(at("1.2.2")!));
        Assert.False(VersionRange.Parse("[1.0,2.0)").Satisfies(at("2.0.0")!));
        Assert.True(VersionRange.Parse("[1.0,2.0)").Satisfies(at("1.9.9")!));
        Assert.True(VersionRange.Parse("6.*").Satisfies(at("6.0.4")!));
        Assert.False(VersionRange.Parse("6.*").Satisfies(at("7.0.0")!));
        Assert.True(at("1.0.0")! > at("1.0.0-rc.1")!);
        Assert.True(at("1.0.0-rc.10")! > at("1.0.0-rc.2")!);
    }

    [Fact]
    public void ProjectsReadThroughTheSamePropsFilesEachGetTheirOwnValues()
    {
        Dictionary<string, string> files = new()
        {
            ["Directory.Build.props"] = """
                <Project>
                  <PropertyGroup><TargetFramework>net10.0</TargetFramework><AssemblyName>Acme.$(MSBuildProjectName)</AssemblyName></PropertyGroup>
                  <ItemGroup>
                    <Compile Include="$(MSBuildThisFileDirectory)shared/Common.cs" />
                    <Using Include="Acme.Web" Condition="'$(MSBuildProjectName)' == 'Web'" />
                  </ItemGroup>
                </Project>
                """,
            ["broken/Directory.Build.props"] = "<Project>",
            ["src/Web/Web.csproj"] = """<Project Sdk="Microsoft.NET.Sdk.Web" />""",
            ["src/Core/Core.csproj"] = """<Project Sdk="Microsoft.NET.Sdk" />""",
            ["broken/One.csproj"] = """<Project Sdk="Microsoft.NET.Sdk" />""",
            ["broken/Two.csproj"] = """<Project Sdk="Microsoft.NET.Sdk" />""",
        };
        Dictionary<string, XDocument?> props = [];
        List<string> parsed = [];
        ProjectFile Shared(string path) => ProjectFileReader.Read(
            path,
            p =>
            {
                parsed.Add(p);
                return files.GetValueOrDefault(p);
            },
            files.ContainsKey,
            props: props);

        ProjectFile web = Shared("src/Web/Web.csproj");
        ProjectFile core = Shared("src/Core/Core.csproj");

        Assert.Equal(("Acme.Web", "Acme.Core"), (web.AssemblyName, core.AssemblyName));
        Assert.Equal(["shared/Common.cs"], web.CompileIncludes);
        Assert.Equal(["shared/Common.cs"], core.CompileIncludes);
        Assert.Equal("Acme.Web", Assert.Single(web.Usings).Name);
        Assert.Empty(core.Usings);
        Assert.Equal(["Acme.One", "Acme.Two"], new[] { Shared("broken/One.csproj"), Shared("broken/Two.csproj") }.Select(p => p.AssemblyName));
        Assert.Equal(parsed.Distinct(), parsed);
    }

    [Fact]
    public void PropertiesConditionsAndCentralVersionsAreRead()
    {
        Dictionary<string, string> files = new()
        {
            ["Directory.Packages.props"] = """
                <Project>
                  <ItemGroup><PackageVersion Include="Serilog" Version="4.0.0" /></ItemGroup>
                </Project>
                """,
            ["build/common.props"] = """
                <Project>
                  <PropertyGroup><LangVersion>12.0</LangVersion></PropertyGroup>
                  <ItemGroup><Compile Include="$(MSBuildThisFileDirectory)Shared.cs" /></ItemGroup>
                </Project>
                """,
            ["src/App/App.csproj"] = """
                <Project Sdk="Microsoft.NET.Sdk">
                  <Import Project="..\..\build\common.props" />
                  <PropertyGroup>
                    <TargetFrameworks>net48;net8.0</TargetFrameworks>
                    <AssemblyName>Acme.App</AssemblyName>
                  </PropertyGroup>
                  <PropertyGroup Condition="'$(TargetFramework)' == 'net8.0'">
                    <DefineConstants>$(DefineConstants);MODERN</DefineConstants>
                  </PropertyGroup>
                  <PropertyGroup Condition="'$(Configuration)' == 'Release'">
                    <DefineConstants>$(DefineConstants);SHIPPING</DefineConstants>
                  </PropertyGroup>
                  <ItemGroup>
                    <PackageReference Include="Serilog" />
                    <PackageReference Include="Legacy.Only" Version="1.0.0" Condition="'$(TargetFramework)' == 'net48'" />
                  </ItemGroup>
                </Project>
                """,
        };

        ProjectFile project = Read(files, "src/App/App.csproj");

        Assert.Null(project.Problem);
        Assert.Equal("Acme.App", project.AssemblyName);
        Assert.Equal("net8.0", project.Framework.Moniker);
        Assert.Contains("MODERN", project.DefineConstants);
        Assert.Contains("DEBUG", project.DefineConstants);
        Assert.DoesNotContain("SHIPPING", project.DefineConstants);
        Assert.Equal("12.0", project.LangVersion);
        Assert.Equal([new PackageRequest("Serilog", "4.0.0")], project.Packages);
        Assert.Equal(["build/Shared.cs"], project.CompileIncludes);
    }
}
