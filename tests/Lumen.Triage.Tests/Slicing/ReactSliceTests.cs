using Lumen.Code.Slicing;
using Lumen.Code.Slicing.Report;
using Lumen.Domain;

namespace Lumen.Triage.Tests.Slicing;

/// <summary>A React app with a .NET API behind it: a page's slice goes from the route's component down to the data.</summary>
public sealed class ReactSliceTests
{
    private static readonly (string Path, string Text)[] Repository =
    [
        ("web/package.json", """{ "name": "shop" }"""),
        ("web/src/main.tsx", """
            import { createRoot } from 'react-dom/client';
            import App from './App';
            createRoot(document.getElementById('root')!).render(<App />);
            """),
        ("web/src/App.tsx", """
            import { BrowserRouter, Route, Routes } from 'react-router-dom';
            import { OrdersPage } from './pages/OrdersPage';
            import { OrderPage } from './pages/OrderPage';
            import { ProductsPage } from './pages/ProductsPage';
            import { Layout } from './Layout';
            export default function App() {
              return (
                <BrowserRouter>
                  <Routes>
                    <Route path="/" element={<Layout />}>
                      <Route path="orders" element={<OrdersPage />} />
                      <Route path="orders/:id" element={<OrderPage />} />
                      <Route path="products" element={<ProductsPage />} />
                    </Route>
                  </Routes>
                </BrowserRouter>
              );
            }
            """),
        ("web/src/Layout.tsx", "import { NavBar } from './NavBar';\nexport function Layout() { return <NavBar />; }"),
        ("web/src/NavBar.tsx", "export function NavBar() { return <nav />; }"),
        ("web/src/pages/OrdersPage.tsx", """
            import { useOrders } from '../hooks/useOrders';
            import { OrderTable } from '../components/OrderTable';
            import './orders.css';
            export function OrdersPage() { const orders = useOrders(); return <OrderTable orders={orders} />; }
            """),
        ("web/src/pages/orders.css", ".orders { color: red; }"),
        ("web/src/pages/OrderPage.tsx", """
            import { useOrder } from '../hooks/useOrder';
            export function OrderPage() { return <p>{useOrder(1)}</p>; }
            """),
        ("web/src/pages/ProductsPage.tsx", """
            import { productApi } from '../api/shopApi';
            export function ProductsPage() { productApi.list(); return <p />; }
            """),
        ("web/src/components/OrderTable.tsx", "export function OrderTable(props: { orders: unknown }) { return <table />; }"),
        ("web/src/hooks/useOrders.ts", "import { orderApi } from '../api/shopApi';\nexport function useOrders() { return orderApi.list(); }"),
        ("web/src/hooks/useOrder.ts", "import { orderApi } from '../api/shopApi';\nexport const useOrder = (id: number) => orderApi.get(id);"),
        ("web/src/api/shopApi.ts", """
            import { client } from './client';
            export const orderApi = {
              list: () => client.get('/orders'),
              get: (id: number) => client.get(`/orders/${id}`),
            };
            export const productApi = { list: () => client.get('/products') };
            """),
        ("web/src/api/client.ts", "import axios from 'axios';\nexport const client = axios.create({ baseURL: '/api' });\nclient.interceptors.response.use(r => r, () => client.post('/session/refresh'));"),
        ("web/src/pages/OrdersPage.test.tsx", "import { render } from '@testing-library/react';\nimport { OrdersPage } from './OrdersPage';\ntest('shows orders', () => { render(<OrdersPage />); });"),
        ("api/Controllers/OrdersController.cs", """
            using Shop.Services;
            namespace Shop.Controllers;
            [ApiController]
            [Route("api/[controller]")]
            public class OrdersController(IOrderList list, OrderReader reader) : ControllerBase
            {
                [HttpGet]
                public object List() => list.All();
                [HttpGet("{id:int}")]
                public object Get(int id) => reader.Read(id);
            }
            """),
        ("api/Controllers/ProductsController.cs", """
            using Shop.Services;
            namespace Shop.Controllers;
            [ApiController]
            [Route("api/products")]
            public class ProductsController(ProductList list) : ControllerBase
            {
                [HttpGet]
                public object List() => list.All();
            }
            """),
        ("api/Controllers/SessionController.cs", "namespace Shop.Controllers; [Route(\"api/session\")] public class SessionController : ControllerBase { [HttpPost(\"refresh\")] public object Refresh() => 1; }"),
        ("api/Services/IOrderList.cs", "namespace Shop.Services; public interface IOrderList { object All(); }"),
        ("api/Services/OrderList.cs", "using Shop.Data; namespace Shop.Services; public class OrderList(OrderRepository repository) : IOrderList { public object All() => repository.All(); }"),
        ("api/Services/OrderReader.cs", "namespace Shop.Services; public class OrderReader { public object Read(int id) => id; }"),
        ("api/Services/ProductList.cs", "namespace Shop.Services; public class ProductList { public object All() => 1; }"),
        ("api/Data/OrderRepository.cs", "namespace Shop.Data; public class OrderRepository { public object All() => 1; }"),
    ];

    private static readonly int[] EveryLine = [.. Enumerable.Range(1, 40)];

    private static SliceResult Slice(params (string Path, int[] Lines)[] changed)
    {
        LinkGraph graph = LinkResolver.Build(RepositoryIndex.Build(Repository.Select(f => new KeyValuePair<string, string>(f.Path, f.Text))));
        return Slicer.Slice(graph, [.. changed.Select(c => new ChangedFileFacts(c.Path, FileChangeKind.Modified, c.Lines.ToHashSet(), c.Lines.Length, false, c.Lines.Length))]);
    }

    private static SliceResult Slice(params string[] changed) => Slice([.. changed.Select(p => (p, EveryLine))]);

    private static Slice Holding(SliceResult result, string path) => Assert.Single(result.Slices, s => s.Files.Any(f => f.Path == path));

    [Fact]
    public void APageIsReadFromItsRouteDownToTheData()
    {
        SliceResult result = Slice("api/Data/OrderRepository.cs", "api/Services/OrderList.cs", "api/Controllers/OrdersController.cs", "web/src/api/shopApi.ts",
            "web/src/hooks/useOrders.ts", "web/src/components/OrderTable.tsx", "web/src/pages/OrdersPage.tsx", "web/src/pages/orders.css", "web/src/pages/OrdersPage.test.tsx");

        Slice page = Assert.Single(result.Slices);
        Assert.Equal((SliceKind.Feature, SeedKind.ReactPage, "OrdersPage"), (page.Kind, page.Seed, page.Title));
        Assert.Equal(
            ["web/src/pages/OrdersPage.tsx", "web/src/components/OrderTable.tsx", "web/src/hooks/useOrders.ts", "web/src/api/shopApi.ts", "web/src/pages/orders.css",
             "api/Controllers/OrdersController.cs", "api/Services/OrderList.cs", "api/Data/OrderRepository.cs", "web/src/pages/OrdersPage.test.tsx"],
            page.Files.Select(f => f.Path));
        Assert.Equal("page `/orders`", page.Files[0].Why);
        Assert.Equal("`orderApi.list` calls `GET /api/Orders` (`OrdersController.List`)", page.Files.Single(f => f.Path == "api/Controllers/OrdersController.cs").Why);
        Assert.Contains("orderApi.list", page.Files.Single(f => f.Path == "web/src/api/shopApi.ts").Members);
    }

    [Fact]
    public void AGeneratedClientStillLeadsFromThePageToTheEndpoint()
    {
        string[] chain = ["web/src/pages/OrdersPage.tsx", "web/src/api/shopApi.ts", "api/Controllers/OrdersController.cs"];
        LinkGraph graph = LinkResolver.Build(RepositoryIndex.Build(Repository.Select(f => new KeyValuePair<string, string>(f.Path, f.Text))));

        SliceResult result = Slicer.Slice(graph, [.. chain.Select(p => new ChangedFileFacts(p, FileChangeKind.Modified, EveryLine.ToHashSet(), EveryLine.Length, p.EndsWith("shopApi.ts", StringComparison.Ordinal), EveryLine.Length))]);

        Assert.Equal(chain, Assert.Single(result.Slices).Files.Select(f => f.Path));
    }

    [Fact]
    public void AnEndpointTwoChangedPagesCallIsSharedCode()
    {
        SliceResult result = Slice("web/src/pages/OrdersPage.tsx", "web/src/pages/OrderPage.tsx", "api/Controllers/OrdersController.cs");

        Slice shared = Holding(result, "api/Controllers/OrdersController.cs");
        Assert.Equal((SliceKind.Shared, "used by OrderPage and OrdersPage"), (shared.Kind, shared.Caption));
        Assert.Equal(3, result.Slices.Count);
    }

    [Fact]
    public void PagesThatShareAnApiFileDoNotShareWhatItCalls()
    {
        SliceResult result = Slice("web/src/pages/OrdersPage.tsx", "web/src/pages/ProductsPage.tsx", "web/src/api/shopApi.ts", "api/Services/OrderList.cs", "api/Services/ProductList.cs");

        Assert.Equal(SliceKind.Shared, Holding(result, "web/src/api/shopApi.ts").Kind);
        Assert.Equal("OrdersPage", Holding(result, "api/Services/OrderList.cs").Title);
        Assert.Equal("ProductsPage", Holding(result, "api/Services/ProductList.cs").Title);
    }

    [Fact]
    public void AControllerIsReadWithThePageWhoseEndpointChangedThoughAnotherPageCallsTheRest()
    {
        SliceResult result = Slice(("web/src/pages/OrdersPage.tsx", [4]), ("web/src/pages/OrderPage.tsx", [2]), ("api/Controllers/OrdersController.cs", [8]));

        Assert.Equal("OrdersPage", Holding(result, "api/Controllers/OrdersController.cs").Title);
        Assert.Equal(["OrderPage", "OrdersPage"], result.Slices.Select(s => s.Title));
    }

    [Fact]
    public void WhatNoPageUsesOfASharedFileIsNotSharedWithIt()
    {
        SliceResult result = Slice("web/src/pages/OrdersPage.tsx", "web/src/pages/OrderPage.tsx", "web/src/api/shopApi.ts", "api/Services/ProductList.cs");

        Assert.Equal(SliceKind.Shared, Holding(result, "web/src/api/shopApi.ts").Kind);
        Assert.Equal(SliceKind.UnlinkedUsed, Holding(result, "api/Services/ProductList.cs").Kind);
    }

    [Fact]
    public void AnImportOfTwoPagesIsNotOnePages()
    {
        LinkGraph graph = LinkResolver.Build(RepositoryIndex.Build(new Dictionary<string, string>
        {
            ["web/App.tsx"] = "import { Routes, Route } from 'react-router-dom';\nimport { One, Two } from './pages';\nexport const App = () => <Routes>\n<Route path=\"one\" element={<One />} />\n<Route path=\"two\" element={<Two />} />\n</Routes>;",
            ["web/pages.ts"] = "export * from './One';\nexport * from './Two';",
            ["web/One.tsx"] = "export const One = () => <p />;",
            ["web/Two.tsx"] = "export const Two = () => <p />;",
        }));

        SliceResult result = Slicer.Slice(graph, [.. new[] { ("web/App.tsx", 2), ("web/One.tsx", 1) }.Select(c => new ChangedFileFacts(c.Item1, FileChangeKind.Modified, new HashSet<int> { c.Item2 }, 1, false, 1))]);

        Assert.Equal("Site-wide and startup", Holding(result, "web/App.tsx").Title);
    }

    [Fact]
    public void AControllerKeepsItsSliceWhenThePageCallsNothingThatChangedInIt()
    {
        SliceResult result = Slice(("web/src/pages/OrdersPage.tsx", [4]), ("api/Controllers/OrdersController.cs", [10]), ("api/Services/OrderReader.cs", [1]));

        Assert.Equal(["OrdersController", "OrdersPage"], result.Slices.Select(s => s.Title));
        Assert.Equal("OrdersController", Holding(result, "api/Services/OrderReader.cs").Title);
    }

    [Fact]
    public void ARouterJoinsThePageWhoseRouteIsAllThatChangedInIt()
    {
        SliceResult one = Slice(("web/src/pages/OrderPage.tsx", [2]), ("web/src/App.tsx", [3, 12]));
        Assert.Equal("maps `/orders/:id` to `OrderPage`", Assert.Single(one.Slices).Files.Single(f => f.Path == "web/src/App.tsx").Why);

        SliceResult several = Slice(("web/src/pages/OrderPage.tsx", [2]), ("web/src/App.tsx", [3, 12, 13]));
        Slice site = Holding(several, "web/src/App.tsx");
        Assert.Equal(("Site-wide and startup", "maps routes to pages: site-wide; changes `/orders/:id`, `/products`"), (site.Title, site.Files[0].Why));
    }

    [Fact]
    public void WhatTheClientCallsForEveryPageBelongsToNone()
    {
        SliceResult result = Slice("web/src/pages/OrdersPage.tsx", "api/Controllers/SessionController.cs");

        Assert.Equal(["OrdersPage", "SessionController"], result.Slices.Select(s => s.Title));
        Assert.All(result.Slices, s => Assert.Equal(SliceKind.Feature, s.Kind));
    }

    [Fact]
    public void WhatEveryRouteShowsIsSiteWide()
    {
        SliceResult result = Slice("web/src/main.tsx", "web/src/Layout.tsx", "web/src/NavBar.tsx", "web/src/pages/OrderPage.tsx");

        Assert.Equal(["OrderPage", "Site-wide and startup"], result.Slices.Select(s => s.Title));
        Assert.Equal(3, result.Slices[1].Files.Count);
    }

    [Fact]
    public void AHookWithNoChangedPageIsReadWithTheEndpointItCalls()
    {
        SliceResult result = Slice("web/src/hooks/useOrders.ts", "web/src/api/shopApi.ts", "api/Controllers/OrdersController.cs");

        // shopApi also calls products, which did not change.
        Slice only = Assert.Single(result.Slices);
        Assert.Equal((SeedKind.ApiController, 3), (only.Seed, only.Files.Count));
    }

    [Fact]
    public void TypeScriptNoChangedPageUsesSaysWhichPageLeadsToIt()
    {
        SliceResult result = Slice("web/src/hooks/useOrders.ts", "web/src/api/shopApi.ts");

        Slice group = Assert.Single(result.Slices);
        Assert.Equal(("useOrders.ts and 1 more", "reached from page `/orders`, unchanged"), (group.Title, group.Caption));
    }

    [Fact]
    public void TheSlicingReportNamesNothingOfIt()
    {
        List<ChangedFileFacts> facts = [.. Repository.Select(f => new ChangedFileFacts(f.Path, FileChangeKind.Modified, EveryLine.ToHashSet(), 5, false, 5))];
        LinkGraph graph = LinkResolver.Build(RepositoryIndex.Build(Repository.Select(f => new KeyValuePair<string, string>(f.Path, f.Text))));

        SlicingReportExport export = SlicingReportWriter.Export(new SlicingReportInput(graph, facts, Slicer.Slice(graph, facts)), [], new Random(7));

        Assert.True(export.Passed, export.Leak?.ToString());
        Assert.Contains("ReactPage", export.Text, StringComparison.Ordinal);
        Assert.DoesNotContain("useOrders", export.Text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("shopApi", export.Text, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void FilesThatCouldNotBeReadAreSaidToBeMissing()
    {
        // Nested deeper than the parser goes.
        LinkGraph graph = LinkResolver.Build(RepositoryIndex.Build(new Dictionary<string, string>
        {
            ["web/deep.ts"] = "const x = " + new string('[', 20_000) + new string(']', 20_000) + ";",
            ["web/fine.ts"] = "export const y = 1;",
        }));

        SliceResult result = Slicer.Slice(graph, [new ChangedFileFacts("web/fine.ts", FileChangeKind.Modified, new HashSet<int> { 1 }, 1, false, 1)]);

        Assert.Equal("1 TypeScript file could not be read, so its links are missing from these slices.", result.Notice);
    }

    [Fact]
    public void WithoutTypeScriptThereIsNothingNewInTheSlices()
    {
        SliceResult result = Slice("api/Controllers/OrdersController.cs", "api/Services/OrderList.cs", "api/Services/OrderReader.cs");

        Assert.Equal((SeedKind.ApiController, 3), (Assert.Single(result.Slices).Seed, result.Slices[0].Files.Count));
        Assert.Null(result.Notice);
    }
}
