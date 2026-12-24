using System.Reflection;
using Lumen.Code.Slicing;
using Lumen.Code.Symbols;
using Lumen.Code.Symbols.Web;

namespace Lumen.Triage.Tests.Symbols;

/// <summary>A side's views, scripts and stylesheets are kept for as long as its review: only as what navigation asks for.</summary>
public sealed class WebCodeMemoryTests
{
    private static readonly Dictionary<string, string> Files = new(StringComparer.Ordinal)
    {
        ["src/Web/Web.csproj"] = """<Project Sdk="Microsoft.NET.Sdk.Web"><PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup></Project>""",
        ["src/Web/Pages/Index.cshtml"] = """
            @page
            <div id="total" class="amount" asp-for="Total">@(1 + 1)</div>
            <script>function show() { document.getElementById("total"); } show();</script>
            """,
        ["src/Web/wwwroot/js/site.js"] = "function total(a) { return a + a; }\ntotal(1);\ntotal(2);\n",
        ["src/Web/wwwroot/css/site.css"] = ".amount { color: red; }\n",
    };

    private static async Task<WebCode> BuildAsync()
    {
        CodeWorkspace workspace = await CodeWorkspace.BuildAsync(new CodeFiles("", [.. Files.Keys], (wanted, _) =>
            Task.FromResult<IReadOnlyDictionary<string, string>>(wanted.Where(Files.ContainsKey).ToDictionary(p => p, p => Files[p]))));
        return await workspace.WebAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task WhatTheSideWasBuiltFromIsNotKept()
    {
        WebCode web = await BuildAsync();

        Assert.NotNull(web.File("src/Web/Pages/Index.cshtml"));
        Assert.Empty(KeptBy(web).Where(o => o is RepositoryIndex or LinkGraph or RazorDocument or ScriptModel or StyleModel).Select(o => o.GetType().Name).Distinct());
    }

    [Fact]
    public async Task EveryUseOfAScriptsNameGoesToOneTarget()
    {
        WebFile script = Assert.IsType<WebFile>((await BuildAsync()).File("src/Web/wwwroot/js/site.js"));

        WebLink[] calls = [.. script.Links.Where(l => l.Name == "total")];
        Assert.Equal([2, 3], calls.Select(c => c.Line));
        Assert.Same(Assert.Single(calls[0].Targets), Assert.Single(calls[1].Targets));
        Assert.Equal(1, Assert.IsType<PlaceTarget>(calls[0].Targets[0]).Line);
    }

    /// <summary>Every object reached from one through Lumen's own types, the collections they use and what their lambdas captured.</summary>
    private static HashSet<object> KeptBy(object root)
    {
        HashSet<object> kept = new(ReferenceEqualityComparer.Instance);
        Stack<object> open = new([root]);
        while (open.TryPop(out object? next))
        {
            // The workspace is what the review keeps in any case.
            if (next is string or Type or Pointer or CodeWorkspace || !kept.Add(next))
            {
                continue;
            }

            if (next is Array array)
            {
                foreach (object item in array.OfType<object>())
                {
                    Visit(item);
                }

                continue;
            }

            for (Type? type = next.GetType(); type is not null; type = type.BaseType)
            {
                foreach (FieldInfo field in type.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
                {
                    if (!field.FieldType.IsPrimitive && !field.FieldType.IsPointer && !field.FieldType.IsByRefLike && field.GetValue(next) is { } value)
                    {
                        Visit(value);
                    }
                }
            }
        }

        return kept;

        void Visit(object value)
        {
            string? assembly = value.GetType().Assembly.GetName().Name;
            if (value is Array or Delegate || assembly?.StartsWith("Lumen", StringComparison.Ordinal) == true || value.GetType().Namespace?.StartsWith("System.Collections", StringComparison.Ordinal) == true
                || value.GetType() is { IsValueType: true, IsGenericType: true })
            {
                open.Push(value);
            }
        }
    }
}
