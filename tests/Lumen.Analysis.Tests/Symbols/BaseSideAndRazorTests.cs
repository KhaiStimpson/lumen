using Lumen.Analysis.Tests.Slicing;
using Lumen.Roslyn.Symbols;
using Lumen.Roslyn.Symbols.Web;
using Lumen.TestSupport;

namespace Lumen.Analysis.Tests.Symbols;

/// <summary>
/// The base side on the fixture's merge-base tree, and the Razor reading the projection is
/// written from, on views that use every construct (part 5, "C# inside Razor").
/// </summary>
public sealed class BaseSideAndRazorTests
{
    private const string EditModel = "src/Shop.Web/Pages/Orders/Edit.cshtml.cs";

    private static readonly Lazy<Task<CodeWorkspace>> Base = new(async () =>
    {
        CodeWorkspace workspace = await CodeWorkspace.BuildAsync(CodeFiles.FromDirectory(Path.Combine(FixtureRepository.FixtureDirectory, "base")));
        await workspace.WebReadyAsync();
        return workspace;
    });

    [Fact]
    public async Task ARemovedLineNavigatesOnTheBaseAndItsTargetStaysOnTheBase()
    {
        SymbolQueries queries = new SymbolQueries(await Base.Value, SymbolChange.BaseOf(FixtureChange.Value.Snapshot.Files));

        // Base line 28: "var order = await _orderService.GetOrder(id, cancellationToken);", renamed GetOrderAsync at head.
        string[] text = File.ReadAllLines(Path.Combine(FixtureRepository.FixtureDirectory, "base", EditModel));
        Assert.Contains("GetOrder(id", text[27], StringComparison.Ordinal);
        DefinitionResult definition = Assert.Single(await queries.DefinitionAsync(EditModel, 28, text[27].IndexOf("GetOrder(", StringComparison.Ordinal) + 2));

        Assert.Equal("src/Shop.Web/Services/IOrderService.cs", definition.Place.Path);
        Assert.Equal("GetOrder(int, CancellationToken)", definition.Place.Name);
        Assert.True(definition.Place.InChange);

        // The usage itself is a removed line of the base.
        IReadOnlyList<Usage> usages = Must(await queries.SearchUsagesAsync(definition.Place.Path, definition.Place.Line, definition.Place.Column, UsageSearch.References, null)).Usages;
        Usage removed = Assert.Single(usages, u => u.Place.Path == EditModel && u.Place.Line == 28);
        Assert.True(removed.Place.OnChangedLine);

        // The base's outline marks the members the change touched.
        FileSemantics file = Must(await queries.FileAsync(EditModel));
        Assert.Contains(file.Outline, o => o.Name == "OnGetAsync" && o.Changed);
        Assert.Contains(file.Outline, o => o.Name == "InputModel" && !o.Changed);
    }

    [Fact]
    public async Task TheBasesViewsNavigateToo()
    {
        SymbolQueries queries = new SymbolQueries(await Base.Value, SymbolChange.BaseOf(FixtureChange.Value.Snapshot.Files));

        FileSemantics file = Must(await queries.FileAsync("src/Shop.Web/Pages/Orders/Edit.cshtml"));

        Assert.Contains(file.Navigable, n => n.Target == NavigationTarget.Link && n.Place!.Path == "src/Shop.Web/Pages/Shared/_OrderLines.cshtml");
        Assert.Contains(file.Navigable, n => n.Target == NavigationTarget.Source && n.Place!.Path == EditModel);
        Assert.Contains(file.Navigable, n => n.Target == NavigationTarget.Link && n.Place!.Path.EndsWith("orders-edit.js", StringComparison.Ordinal));

        // The refresh button arrived with the change: the base's view has no such id.
        Assert.DoesNotContain(file.Navigable, n => n.Place?.LineText.Contains("refresh-lines", StringComparison.Ordinal) ?? false);
    }

    [Fact]
    public void TheBaseChangeMarksRemovedLinesUnderTheOldPath()
    {
        SymbolChange change = SymbolChange.BaseOf(FixtureChange.Value.Snapshot.Files);

        Assert.True(change.InChange(EditModel));
        Assert.True(change.IsChangedLine(EditModel, 28));
        Assert.False(change.IsChangedLine(EditModel, 1));
        Assert.False(change.InChange("src/Shop.Web/Pages/Orders/BulkEdit.cshtml"));
    }

    [Fact]
    public async Task EveryRazorConstructsCSharpResolves()
    {
        const string view = """
            @page
            @model Demo.Web.Pages.IndexModel
            @inject Demo.Web.Clock Clock
            @using Demo.Web.Services
            @{
                var title = Model.Title;
                Layout = null;
            }
            <h1 class="title">@title</h1>
            <p>Mail us: team@example.com, or @@handle. Total @(Model.Count * 2).</p>
            @if (Model.Count > 0)
            {
                <ul>
                    @foreach (var item in Model.Items)
                    {
                        <li data-id="@item.Id">@item.Name</li>
                        @: plain @item.Name
                        <text>@Clock.Now</text>
                    }
                </ul>
            }
            else
            {
                <p>@Model.Empty</p>
            }
            @switch (Model.Count)
            {
                case 1:
                    <span>@Helper(Model.Title)</span>
                    break;
            }
            <input asp-for="Title" />
            @section Scripts {
                <script>
                    var count = @Model.Count;
                    console.log(count);
                </script>
            }
            @functions {
                private string Helper(string value) => value + Clock.Now;
            }
            """;
        string code = """
            namespace Demo.Web.Pages
            {
                public class IndexModel : Microsoft.AspNetCore.Mvc.RazorPages.PageModel
                {
                    public string Title { get; set; } = "";
                    public int Count { get; set; }
                    public string Empty { get; set; } = "";
                    public System.Collections.Generic.List<Item> Items { get; } = new();
                }

                public class Item
                {
                    public int Id { get; set; }
                    public string Name { get; set; } = "";
                }
            }

            namespace Demo.Web
            {
                public class Clock
                {
                    public System.DateTime Now => System.DateTime.Now;
                }
            }

            namespace Demo.Web.Services
            {
                public class Unused { }
            }
            """;
        Dictionary<string, string> files = new Dictionary<string, string>
        {
            ["Demo.Web/Demo.Web.csproj"] = "<Project Sdk=\"Microsoft.NET.Sdk.Web\"><PropertyGroup><TargetFramework>net10.0</TargetFramework><ImplicitUsings>enable</ImplicitUsings></PropertyGroup></Project>",
            ["Demo.Web/Pages/Index.cshtml"] = view,
            ["Demo.Web/Pages/Index.cshtml.cs"] = code,
        };
        CodeWorkspace workspace = await CodeWorkspace.BuildAsync(new CodeFiles("", [.. files.Keys], (wanted, _) =>
            Task.FromResult<IReadOnlyDictionary<string, string>>(wanted.Where(files.ContainsKey).ToDictionary(p => p, p => files[p]))));
        WebStats stats = await workspace.WebReadyAsync();
        Assert.Equal(1, stats.ViewsProjected);
        SymbolQueries queries = new SymbolQueries(workspace, SymbolChange.None);
        string[] lines = view.Split('\n');

        async Task<string> NameAt(string needle, int occurrence = 1, int offset = 1)
        {
            int seen = 0;
            for (int i = 0; i < lines.Length; i++)
            {
                for (int at = lines[i].IndexOf(needle, StringComparison.Ordinal); at >= 0; at = lines[i].IndexOf(needle, at + 1, StringComparison.Ordinal))
                {
                    if (++seen == occurrence)
                    {
                        IReadOnlyList<DefinitionResult> definitions = await queries.DefinitionAsync("Demo.Web/Pages/Index.cshtml", i + 1, at + offset);
                        return definitions.Count == 0 ? "" : definitions[0].Place.Name;
                    }
                }
            }

            throw new InvalidOperationException(needle);
        }

        Assert.Equal("IndexModel", await NameAt("IndexModel"));
        Assert.Equal("Clock", await NameAt("Demo.Web.Clock", offset: "Demo.Web.".Length + 1));
        Assert.Equal("Title", await NameAt("Model.Title", offset: "Model.".Length + 1));
        Assert.Equal("title", await NameAt("@title", offset: 2));
        Assert.Equal("Count", await NameAt("Model.Count * 2", offset: "Model.".Length + 1));
        Assert.Equal("Items", await NameAt("Model.Items", offset: "Model.".Length + 1));
        Assert.Equal("Id", await NameAt("item.Id", offset: "item.".Length + 1));
        Assert.Equal("Name", await NameAt("item.Name", occurrence: 2, offset: "item.".Length + 1));
        Assert.Equal("Now", await NameAt("Clock.Now", offset: "Clock.".Length + 1));
        Assert.Equal("Empty", await NameAt("Model.Empty", offset: "Model.".Length + 1));
        Assert.Equal("Helper(string)", await NameAt("Helper(Model.Title)"));
        Assert.Equal("Title", await NameAt("asp-for=\"Title\"", offset: "asp-for=\"".Length + 1));
        Assert.Equal("Count", await NameAt("@Model.Count;", offset: "@Model.".Length + 1));

        // Text is never read as code: the e-mail address and @@ have nothing.
        Assert.Equal("", await NameAt("example", offset: 1));
        Assert.Equal("", await NameAt("handle", offset: 1));

        // The inline script's own names navigate.
        Assert.Equal("count", await NameAt("console.log(count)", offset: "console.log(".Length + 1));

        // @functions members are the view's outline.
        FileSemantics file = Must(await queries.FileAsync("Demo.Web/Pages/Index.cshtml"));
        Assert.Contains(file.Outline, o => o.Name == "Helper" && o.Depth == 1);
        Assert.Contains(file.Outline, o => o.Name == "@functions");
        Assert.Contains(file.Outline, o => o.Name == "Scripts");
        Assert.DoesNotContain(file.Outline, o => o.Name.StartsWith("__Lumen", StringComparison.Ordinal) || o.Name == "ExecuteAsync");
    }

    private static T Must<T>(T? value)
        where T : class
    {
        Assert.NotNull(value);
        return value;
    }

    private static T Must<T>(T? value)
        where T : struct
    {
        Assert.NotNull(value);
        return value.Value;
    }
}
