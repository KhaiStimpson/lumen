using System.Globalization;
using Lumen.Code.Slicing;

namespace Lumen.Triage.Tests.Slicing;

/// <summary>Requests in TypeScript matched to the C# that answers them, by method and route. Anything unsure is only possible.</summary>
public sealed class ApiRequestTests
{
    private const string Orders = """
        namespace Shop.Api;
        [ApiController]
        [Route("api/[controller]")]
        public class OrdersController : ControllerBase
        {
            [HttpGet] public object List() => 1;
            [HttpGet("{id:int}")] public object Get(int id) => 1;
            [HttpGet("recent")] public object Recent() => 1;
            [HttpPost] public object Create() => 1;
            [HttpDelete("{id:int}")] public object Delete(int id) => 1;
            [HttpGet("/health/{name?}")] public object Health(string name) => 1;
            [HttpGet("files/{name}.json")] public object File(string name) => 1;
            [HttpGet("internal"), NonAction] public object Internal() => 1;
            [HttpPatch("total")] public object Total() => 1;
            [HttpGet("by-key/{key:guid}")] public object ByKey(System.Guid key) => 1;
        }
        """;

    private static List<Link> Links(params (string Path, string Text)[] files) =>
        [.. LinkResolver.Build(RepositoryIndex.Build(files.Select(f => new KeyValuePair<string, string>(f.Path, f.Text)))).All.Where(l => l.Kind == EdgeKind.Endpoint || (l.Kind == EdgeKind.Possible && l.From.StartsWith("web/", StringComparison.Ordinal)))];

    /// <summary>"OrdersController.List", "? OrdersController.List" when it is only possible, "" for no link.</summary>
    private static string Called(params (string Path, string Text)[] files) =>
        string.Join(", ", Links(files).Select(l => (l.Kind == EdgeKind.Possible ? "? " : "") + l.To[(l.To.IndexOf("::", StringComparison.Ordinal) + 2)..]).Distinct().Order(StringComparer.Ordinal));

    [Theory]
    [InlineData("fetch('/api/orders')", "OrdersController.List")]
    [InlineData("fetch(`/api/orders/${id}?full=${full}`)", "OrdersController.Get")]
    [InlineData("fetch('/api/orders?page=' + page)", "OrdersController.List")]
    [InlineData("fetch(`/api/orders${buildQueryString({ page })}`)", "OrdersController.List")]
    [InlineData("fetch(`/api/orders/${searchParams.get('id')}`)", "OrdersController.Get")]
    [InlineData("fetch(`/api/orders${suffix(page)}`)", "? OrdersController.List")]
    [InlineData("fetch('/api/orders/recent')", "OrdersController.Recent")]
    [InlineData("fetch('/api/orders/abc')", "")]
    [InlineData("fetch('/API/Orders/5')", "OrdersController.Get")]
    [InlineData("fetch('/api/orders', { method: 'POST', body })", "OrdersController.Create")]
    [InlineData("fetch('/api/orders/' + id, { method: 'delete' })", "OrdersController.Delete")]
    [InlineData("fetch('/api/orders', { method: 'PUT' })", "")]
    [InlineData("fetch('/api/orders', { method: verb })", "? OrdersController.Create, ? OrdersController.List")]
    [InlineData("fetch('/api/orders/total', { method: verb })", "? OrdersController.Total")]
    [InlineData("fetch('/api/orders/files/a.json')", "OrdersController.File")]
    [InlineData("fetch('/api/orders/files/a.txt')", "")]
    [InlineData("fetch('/api/orders/internal')", "")]
    [InlineData("fetch('https://localhost:5001/api/orders')", "OrdersController.List")]
    [InlineData("fetch('https://api.example.com/api/orders')", "? OrdersController.List")]
    [InlineData("fetch('/health')", "OrdersController.Health")]
    [InlineData("fetch('/health/db')", "OrdersController.Health")]
    [InlineData("fetch('/api/orders/by-key/' + key)", "OrdersController.ByKey")]
    [InlineData("fetch('/api/orders/by-key/7')", "")]
    [InlineData("fetch('/api/customers')", "")]
    [InlineData("fetch(url)", "")]
    [InlineData("axios.get('/api/orders')", "OrdersController.List")]
    [InlineData("axios.post<Order>('/api/orders', order)", "OrdersController.Create")]
    [InlineData("axios({ url: '/api/orders', method: 'post' })", "OrdersController.Create")]
    [InlineData("axios.get<Order[]>('/api/orders').then(r => r.data)", "OrdersController.List")]
    [InlineData("(async () => (await axios.get<Order[]>('/api/orders')).data)()", "OrdersController.List")]
    [InlineData("map.get('/api/orders')", "")]
    public void ARequestGoesToTheActionItsMethodAndRouteSay(string call, string expected) =>
        Assert.Equal(expected, Called(("api/OrdersController.cs", Orders), ("web/orders.ts", $"import axios from 'axios';\nconst map = new Map();\nexport function load(id: number, page: number, full: boolean, verb: string, url: string, key: string) {{ return {call}; }}")));

    /// <summary>A Vite proxy may take its prefix off, or not: which can't be told from here, so it stays a possible link.</summary>
    [Fact]
    public void ARequestWhosePrefixAProxyMayTakeOffIsOnlyPossible() =>
        Assert.Equal("? A.List", Called(("api/Api.cs", "[Route(\"orders\")] public class A : ControllerBase { [HttpGet] public object List() => 1; }"), ("web/orders.ts", "export const load = () => fetch('/api/orders');")));

    [Theory]
    [InlineData("const http = axios.create({ baseURL: '/api' });", "http.get('/orders')", "OrdersController.List")]
    [InlineData("const http = axios.create({ baseURL: import.meta.env.VITE_API || 'https://localhost:5001/api' });", "http.get('orders')", "OrdersController.List")]
    [InlineData("const http = axios.create({ baseURL: import.meta.env.VITE_API });", "http.post('/orders')", "OrdersController.Create")]
    [InlineData("const base = '/api'; const orders = `${base}/orders`;", "fetch(`${orders}/recent`)", "OrdersController.Recent")]
    [InlineData("async function request<T>(path: string, init?: RequestInit) { return (await fetch(`/api${path}`, init)).json() as T; }", "request('/orders', { method: 'POST' })", "OrdersController.Create")]
    [InlineData("async function request<T>(path: string, init?: RequestInit) { return (await fetch(`/api${path}`, init)).json() as T; }", "request<Order[]>('/orders')", "OrdersController.List")]
    [InlineData("const send = (method: string, path: string) => fetch('/api/' + path, { method }); const post = (path: string) => send('POST', path);", "post('orders')", "? OrdersController.Create, OrdersController.Create")]
    [InlineData("class Api { private root = '/api/orders'; one(id: number) { return fetch(`/api/orders/${id}`); } } const api = new Api();", "api.one(3)", "OrdersController.Get")]
    [InlineData("const find = (init?: RequestInit) => fetch('/api/orders', init);", "find({ method: 'POST' })", "? OrdersController.Create, ? OrdersController.List, OrdersController.Create")]
    [InlineData("const find = (init?: RequestInit) => fetch('/api/orders', init);", "find()", "? OrdersController.Create, ? OrdersController.List, OrdersController.List")]
    [InlineData("const cache = { create: () => new Map() }; const values = cache.create();", "values.get('/api/orders')", "")]
    [InlineData("const api = { orders: { list: () => fetch('/api/orders') } };", "api.orders.list()", "OrdersController.List")]
    public void AClientOrWrapperIsFollowedToTheRequestItMakes(string shared, string call, string expected) =>
        Assert.Equal(expected, Called(("api/OrdersController.cs", Orders), ("web/shared.ts", $"import axios from 'axios';\n{shared}\nfunction use() {{ return {call}; }}")));

    [Fact]
    public void AWrapperInAnotherFileIsFollowedAndTheCallerGetsTheLink()
    {
        List<Link> links = Links(
            ("api/OrdersController.cs", Orders),
            ("web/http/index.ts", "export * from './request';"),
            ("web/http/request.ts", "export function request(path: string) { return fetch('/api' + path); }"),
            ("web/orders.ts", "import { request } from './http';\nexport const loadOrders = () => request('/orders');"));

        Link link = Assert.Single(links);
        Assert.Equal(("web/orders.ts::loadOrders", EdgeKind.Endpoint, 2), (link.From, link.Kind, link.Line));
    }

    [Theory]
    [InlineData("app.MapGet(\"/api/orders\", () => 1);", "GET api/orders")]
    [InlineData("var orders = app.MapGroup(\"/api/orders\"); orders.MapGet(\"/\", () => 1);", "GET ")]
    [InlineData("var api = app.MapGroup(\"/api\"); var orders = api.MapGroup(\"orders\").RequireAuthorization(); orders.MapGet(\"\", () => 1);", "GET ")]
    [InlineData("app.MapGroup(\"/api/orders\").MapOrders(); static class Orders { public static void MapOrders(this RouteGroupBuilder group) { group.MapGet(\"/\", () => 1); } }", "GET ")]
    public void AMinimalApiAnswersAtTheRouteOfItsGroups(string code, string expected)
    {
        string called = Called(("api/Program.cs", code), ("web/orders.ts", "export const load = () => fetch('/api/orders');"));

        Assert.StartsWith("GET", called, StringComparison.Ordinal);
        Assert.StartsWith(expected, called, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("new[] { \"GET\", \"POST\" }", "GET api/orders")]
    [InlineData("[HttpMethods.Get]", "GET api/orders")]
    [InlineData("new[] { \"POST\" }", "")]
    public void MapMethodsAnswersOnlyTheMethodsItLists(string methods, string expected) =>
        Assert.Equal(expected, Called(("api/Program.cs", $"app.MapMethods(\"/api/orders\", {methods}, () => 1);"), ("web/orders.ts", "export const load = () => fetch('/api/orders');")));

    [Theory]
    [InlineData("public abstract class Base : ControllerBase { } [Route(\"api/orders\")] public class A : Base { [HttpGet] public object List() => 1; }", "A.List")]
    [InlineData("[Route(\"api/[controller]\")] public abstract class Base : ControllerBase { } public class OrdersController : Base { [HttpGet] public object List() => 1; }", "OrdersController.List")]
    [InlineData("[Route(\"api/orders\")] public class A : ControllerBase { [HttpGet, Route(\"\")] public object List() => 1; }", "A.List")]
    [InlineData("[Route(Routes.Orders)] public class A : ControllerBase { [HttpGet] public object List() => 1; }", "")]
    [InlineData("[Route(\"api/orders\")] public class A : ControllerBase { [HttpGet] public object List() => 1; } [Route(\"api/orders\")] public class B : ControllerBase { [HttpGet] public object List() => 1; }", "? A.List, ? B.List")]
    public void AControllersRouteIsReadWhereverItIsWritten(string code, string expected) =>
        Assert.Equal(expected, Called(("api/Api.cs", $"namespace Shop.Api; {code}"), ("web/orders.ts", "export const load = () => fetch('/api/orders');")));

    [Theory]
    [InlineData("<Route path=\"/orders\" element={<Orders />} />")]
    [InlineData("<Route path=\"/orders\" element={<RequireAuth><Orders /></RequireAuth>} />")]
    [InlineData("<Route path=\"/\"><Route path=\"orders\" Component={Orders} /></Route>")]
    [InlineData("<Route path=\"/orders\"><Route index element={<Suspense fallback={<Spinner />}><Orders /></Suspense>} /></Route>")]
    public void ARouteElementNamesItsPage(string route) => Assert.Equal("Orders /orders", PagesOf($"export const App = () => <Routes>{route}</Routes>;", "import { Orders } from './Orders';"));

    [Theory]
    [InlineData("[{ path: '/orders', element: <Orders /> }]", "import { Orders } from './Orders';", "Orders /orders")]
    [InlineData("[{ path: '/', element: <Shell />, children: [{ path: 'orders', Component: Orders }] }]", "import { Orders } from './Orders';", "Orders /orders")]
    [InlineData("[{ path: '/orders', element: <Orders /> }]", "const Orders = lazy(() => import('./Orders'));", "Orders /orders")]
    [InlineData("[{ path: '/orders', lazy: () => import('./Orders') }]", "", "Orders /orders")]
    [InlineData("[{ path: '/orders', label: 'Orders' }]", "import { Orders } from './Orders';", "")]
    [InlineData("[]", "import { Orders } from './Orders';\nconst menu = [{ path: '/orders', Component: Orders }];", "")]
    [InlineData("list", "import { Orders } from './Orders';\nconst list = [{ path: '/orders', Component: Orders }];", "Orders /orders")]
    [InlineData("[]", "import { Route as Shown } from 'react-router';\nimport { Orders } from './Orders';\nconst more = <Shown path='/orders' element={<Orders />} />;", "Orders /orders")]
    public void ARouteObjectNamesItsPage(string routes, string import, string expected) => Assert.Equal(expected, PagesOf($"export const router = createBrowserRouter({routes});", import));

    private static string PagesOf(string router, string import)
    {
        RepositoryIndex index = RepositoryIndex.Build(new Dictionary<string, string>
        {
            ["web/App.tsx"] = $"import {{ Route, Routes, createBrowserRouter }} from 'react-router-dom';\nimport {{ RequireAuth, Shell, Spinner }} from './Shell';\nimport {{ Suspense, lazy }} from 'react';\n{import}\n{router}",
            ["web/Orders.tsx"] = "export function Orders() { return <p />; }\nexport default Orders;",
            ["web/Shell.tsx"] = "export const Shell = () => <p />;\nexport const RequireAuth = Shell;\nexport const Spinner = Shell;",
        });
        return string.Join("; ", index.Modules.Pages.Where(p => p.Key == "web/Orders.tsx").Select(p => $"{p.Value.Title} {string.Join(',', p.Value.Routes.Select(r => r.Route.Path))}"));
    }

    [Fact]
    public async Task WrappersConstantsAndRoutesMadeToRunForeverAreCutShort()
    {
        // Constants that each hold two of the next, wrappers that call each other, and one long chain of wrappers.
        string constants = string.Join('\n', Enumerable.Range(0, 60).Select(i => string.Create(CultureInfo.InvariantCulture, $"const c{i} = `${{c{i + 1}}}/${{c{i + 1}}}`;"))) + "\nconst c60 = '/api';";
        string wrappers = string.Join('\n', Enumerable.Range(0, 2_000).Select(i => string.Create(CultureInfo.InvariantCulture, $"const w{i} = (p: string) => {{ w{i + 1}(p); w{i + 1}(p + '/x'); }};"))) + "\nconst w2000 = (p: string) => { fetch(p); w0(p); };";
        string routes = "import { Routes, Route } from 'react-router-dom';\nexport const r = <Routes>" + string.Concat(Enumerable.Repeat("<Route path=\"a\">", 60)) + string.Concat(Enumerable.Repeat("<Route path=\"b\" element={<Page />} />", 2_000)) + string.Concat(Enumerable.Repeat("</Route>", 60)) + "</Routes>;";

        LinkGraph graph = await Task.Run(() => LinkResolver.Build(RepositoryIndex.Build(new Dictionary<string, string>
        {
            ["api/OrdersController.cs"] = Orders,
            ["web/constants.ts"] = constants + "\nexport const a = () => fetch(c0);",
            ["web/wrappers.ts"] = wrappers + "\nexport const b = () => w0('/api/orders');",
            ["web/routes.tsx"] = routes,
        }))).WaitAsync(TimeSpan.FromMinutes(1));

        Assert.Equal(3, graph.Index.TypeScript.Count);
    }
}
