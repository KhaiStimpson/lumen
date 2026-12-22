using Lumen.Code.Symbols;

namespace Lumen.Triage.Tests.Symbols;

/// <summary>Definition, hover, outline and usages in TypeScript and React. <c>|</c> in a needle is the caret.</summary>
public sealed class TypeScriptNavigationTests
{
    private const string Page = "web/src/pages/OrdersPage.tsx";
    private const string Row = "web/src/components/OrderRow.tsx";
    private const string Api = "web/src/api/orderApi.ts";
    private const string Types = "web/src/types.ts";
    private const string Controller = "Api/OrdersController.cs";

    private static readonly Dictionary<string, string> Shop = new(StringComparer.Ordinal)
    {
        ["web/package.json"] = """{ "name": "shop" }""",
        ["web/tsconfig.json"] = """{ "compilerOptions": { "baseUrl": ".", "paths": { "@/*": ["src/*"] } } }""",
        [Types] = """
            /** An order as the API sends it. */
            export interface Order {
              id: number;
              total: number;
            }

            export type Status = 'open' | 'closed';

            export enum Channel {
              Web,
              Shop,
            }

            export interface PaidOrder extends Order {
              paidOn: string;
            }
            """,
        [Api] = """
            import type { Order } from '../types';

            const send = async <T,>(path: string): Promise<T> => (await fetch(path)).json();

            /**
             * The orders API.
             */
            export const orderApi = {
              /**
               * Loads orders.
               * @param page - The page, from 1.
               * @returns The orders on it.
               */
              list(page: number): Promise<Order[]> {
                return send(`/api/orders?page=${page}`);
              },
              remove: (id: number) => fetch(`/api/orders/${id}`, { method: 'DELETE' }),
            };

            export class Basket {
              private lines: Order[] = [];

              add(order: Order) {
                this.lines.push(order);
                this.changed();
              }

              changed() {}
            }

            export const basket = new Basket();
            """,
        ["web/src/api/index.ts"] = """
            export * from './orderApi';
            export { orderApi as api } from './orderApi';
            """,
        [Row] = """
            import type { FC } from 'react';
            import type { Order } from '@/types';

            interface OrderRowProps {
              order: Order;
              onRemove?: (id: number) => void;
            }

            const OrderRow: FC<OrderRowProps> = ({ order, onRemove }) => {
              const handleClick = () => onRemove?.(order.id);
              return <button onClick={handleClick}>{order.total}</button>;
            };

            export default OrderRow;
            """,
        [Page] = """
            import { useState } from 'react';
            import { orderApi, basket } from '@/api';
            import * as everything from '../api/orderApi';
            import Row from '../components/OrderRow';
            import { Channel, type Order } from '../types';
            import './orders.css';

            export function OrdersPage() {
              const [orders, setOrders] = useState<Order[]>([]);
              const load = async () => {
                const order = await orderApi.list(1);
                setOrders(order);
                basket.add(order[0]);
                everything.orderApi.remove(1);
                mystery.list(2);
              };
              return (
                <ul data-channel={Channel.Web}>
                  {orders.map(order => <Row key={order.id} order={order} onRemove={load} />)}
                </ul>
              );
            }
            """,
        ["web/src/pages/orders.css"] = "ul { margin: 0; }",
        [Controller] = """
            using Microsoft.AspNetCore.Mvc;

            namespace Contoso.Api;

            [ApiController]
            [Route("api/orders")]
            public class OrdersController : ControllerBase
            {
                [HttpGet]
                public IActionResult List(int page) => Ok();

                [HttpDelete("{id}")]
                public IActionResult Remove(int id) => Ok();

                public void Helper() { }
            }
            """,
    };

    [Theory]
    [InlineData(Page, "|orderApi.list", Api, "export const orderApi = {")]
    [InlineData(Page, "orderApi.|list", Api, "list(page: number): Promise<Order[]> {")]
    [InlineData(Page, "basket.|add", Api, "add(order: Order) {")]
    [InlineData(Page, "everything.orderApi.|remove", Api, "remove: (id: number) => fetch(`/api/orders/${id}`, { method: 'DELETE' }),")]
    [InlineData(Page, "<|Row key", Row, "const OrderRow: FC<OrderRowProps> = ({ order, onRemove }) => {")]
    [InlineData(Page, "import |Row", Row, "const OrderRow: FC<OrderRowProps> = ({ order, onRemove }) => {")]
    [InlineData(Page, "|onRemove={load}", Row, "onRemove?: (id: number) => void;")]
    [InlineData(Page, "Channel.|Web", Types, "Web,")]
    [InlineData(Page, "useState<|Order", Types, "export interface Order {")]
    [InlineData(Page, "order={|order}", Page, "{orders.map(order => <Row key={order.id} order={order} onRemove={load} />)}")]
    [InlineData(Page, "setOrders(|order)", Page, "const order = await orderApi.list(1);")]
    [InlineData(Row, "{order.|total}", Types, "total: number;")]
    [InlineData(Row, "({ |order,", Row, "order: Order;")]
    [InlineData(Row, "onClick={|handleClick}", Row, "const handleClick = () => onRemove?.(order.id);")]
    [InlineData(Api, "this.|changed", Api, "changed() {}")]
    [InlineData(Api, "return |send(", Api, "const send = async <T,>(path: string): Promise<T> => (await fetch(path)).json();")]
    [InlineData("web/src/api/index.ts", "as |api", Api, "export const orderApi = {")]
    [InlineData(Page, "'./|orders.css'", "web/src/pages/orders.css", "ul { margin: 0; }")]
    [InlineData(Page, "'@/|api'", "web/src/api/index.ts", "export * from './orderApi';")]
    [InlineData(Api, "`/api/|orders/${id}`", Controller, "public IActionResult Remove(int id) => Ok();")]
    public async Task ADefinitionIsWhereTheNameIsDeclared(string path, string needle, string expectedPath, string expectedLine)
    {
        DefinitionResult definition = Assert.Single(await DefinitionAsync(Shop, path, needle));

        Assert.Equal((expectedPath, expectedLine), (definition.Place.Path, definition.Place.LineText.Trim()));
        Assert.False(definition.InMetadata);
    }

    [Theory]
    [InlineData("|mystery.list")]
    [InlineData("mystery.|list")]
    [InlineData("|key={order.id}")]
    [InlineData("order.|id}")]
    [InlineData("orders.|map")]
    [InlineData("<|ul data")]
    public async Task WhatIsNotWrittenDownHasNoAnswer(string needle)
    {
        Assert.Empty(await DefinitionAsync(Shop, Page, needle));
        SymbolQueries queries = await QueriesAsync(Shop);
        (int line, int column) = At(Shop[Page], needle);
        Assert.Null(await queries.HoverAsync(Page, line, column));
    }

    [Fact]
    public async Task ANameFromAPackageSaysWhichPackage()
    {
        DefinitionResult definition = Assert.Single(await DefinitionAsync(Shop, Page, "= |useState<"));

        Assert.Equal((true, "react", "useState"), (definition.InMetadata, definition.Assembly, definition.Place.Name));
    }

    [Fact]
    public async Task ReferencesFollowANameThroughIndexFilesAndOtherNames()
    {
        IReadOnlyList<Usage> usages = await UsagesAsync(Shop, Api, "const |orderApi", UsageSearch.References);

        Assert.Equal(
            [
                $"{Api}:8 Definition",
                "web/src/api/index.ts:2 Reference",
                "web/src/api/index.ts:2 Reference",
                $"{Page}:2 Reference",
                $"{Page}:11 Reference",
                $"{Page}:14 Reference",
            ],
            Shown(usages));
    }

    [Theory]
    [InlineData(Api, "|list(page", Page + ":11 Call in OrdersPage.load")]
    [InlineData(Api, "|remove:", Page + ":14 Call in OrdersPage.load")]
    [InlineData(Row, "const |OrderRow", Page + ":19 Render in OrdersPage")]
    public async Task CallersAreTheCallsAndTheElements(string path, string needle, string expected)
    {
        Usage usage = Assert.Single(await UsagesAsync(Shop, path, needle, UsageSearch.Callers));

        Assert.Equal(expected, $"{usage.Place.Path}:{usage.Place.Line} {usage.Kind} in {usage.Enclosing}");
    }

    [Fact]
    public async Task ReferencesOfAPropAreItsAttributesAndWhereItIsTakenOut()
    {
        IReadOnlyList<Usage> usages = await UsagesAsync(Shop, Row, "|onRemove?: ", UsageSearch.References);

        Assert.Equal([$"{Row}:6 Definition", $"{Row}:9 Reference", $"{Page}:19 Reference"], Shown(usages));
    }

    [Fact]
    public async Task AVariablesReferencesStayInItsScope()
    {
        IReadOnlyList<Usage> usages = await UsagesAsync(Shop, Page, "const |order =", UsageSearch.References);

        Assert.Equal([$"{Page}:11 Definition", $"{Page}:12 Reference", $"{Page}:13 Reference"], Shown(usages));
    }

    [Fact]
    public async Task AnInterfaceHasWhatExtendsItAndABase()
    {
        Usage derived = Assert.Single(await UsagesAsync(Shop, Types, "interface |Order {", UsageSearch.Implementations));
        Usage above = Assert.Single(await UsagesAsync(Shop, Types, "interface |PaidOrder", UsageSearch.Bases));

        Assert.Equal(("PaidOrder", UsageKind.Derived), (derived.Place.Name, derived.Kind));
        Assert.Equal(("Order", UsageKind.Base), (above.Place.Name, above.Kind));
    }

    [Fact]
    public async Task AControllerActionsReferencesIncludeTheRequestsForIt()
    {
        Usage usage = Assert.Single(await UsagesAsync(Shop, Controller, "|Remove(int", UsageSearch.References), u => u.Kind == UsageKind.Request);

        Assert.Equal((Api, "remove: (id: number) => fetch(`/api/orders/${id}`, { method: 'DELETE' }),"), (usage.Place.Path, usage.Place.LineText.Trim()));
        Assert.DoesNotContain(await UsagesAsync(Shop, Controller, "|Helper()", UsageSearch.References), u => u.Kind == UsageKind.Request);
    }

    [Fact]
    public async Task AFilesReferencesAreItsImports()
    {
        IReadOnlyList<Usage> usages = await UsagesAsync(Shop, Page, "'../components/|OrderRow'", UsageSearch.References);

        Assert.Equal([$"{Row}:1 Definition", $"{Page}:4 Load"], Shown(usages));
    }

    [Fact]
    public async Task AHoverHasTheSignatureAndTheComment()
    {
        SymbolQueries queries = await QueriesAsync(Shop);
        (int line, int column) = At(Shop[Page], "orderApi.|list");

        HoverResult hover = Assert.IsType<HoverResult>(await queries.HoverAsync(Page, line, column));

        Assert.Equal("orderApi.list(page: number): Promise<Order[]>", hover.Signature);
        Assert.Equal(hover.Signature, string.Concat(hover.SignatureParts.Select(p => p.Text)));
        Assert.Equal(("method", "Loads orders.", "The orders on it."), (hover.KindLabel, hover.Documentation.Summary, hover.Documentation.Returns));
        Assert.Equal(KeyValuePair.Create("page", "The page, from 1."), Assert.Single(hover.Documentation.Parameters));
    }

    [Theory]
    [InlineData(Types, "interface |Order {", "interface Order")]
    [InlineData(Types, "type |Status", "type Status = 'open' | 'closed'")]
    [InlineData(Types, "extends |Order", "interface Order")]
    [InlineData(Row, "|onRemove?:", "OrderRowProps.onRemove?: (id: number) => void")]
    [InlineData(Row, "const |handleClick", "function handleClick()")]
    [InlineData(Page, "|basket.add", "const basket")]
    public async Task ASignatureReadsAsItIsWritten(string path, string needle, string expected)
    {
        SymbolQueries queries = await QueriesAsync(Shop);
        (int line, int column) = At(Shop[path], needle);

        Assert.Equal(expected, (await queries.HoverAsync(path, line, column))?.Signature);
    }

    [Fact]
    public async Task TheOutlineHasTheMembersAndTheFunctionsInside()
    {
        SymbolQueries queries = await QueriesAsync(Shop);

        Assert.Equal(["0 send", "0 orderApi", "1 list", "1 remove", "0 Basket", "1 lines", "1 add", "1 changed", "0 basket"], await OutlineAsync(Api));
        Assert.Equal(["0 OrdersPage", "1 load"], await OutlineAsync(Page));

        async Task<IEnumerable<string>> OutlineAsync(string path) => (await queries.FileAsync(path))!.Outline.Select(o => $"{o.Depth} {o.Name}");
    }

    [Fact]
    public async Task EveryNameThatLeadsSomewhereCanBeFollowed()
    {
        SymbolQueries queries = await QueriesAsync(Shop);

        FileSemantics file = (await queries.FileAsync(Page))!;

        Assert.Contains(file.Navigable, n => n is { Target: NavigationTarget.Metadata, Assembly: "react", Reason: "useState" });
        Assert.Contains(file.Navigable, n => n is { Target: NavigationTarget.Link, Place.Path: "web/src/pages/orders.css" });
        Assert.Contains(file.Navigable, n => n is { Target: NavigationTarget.Source, Place.Name: "list" });
        Assert.DoesNotContain(file.Navigable, n => n.Reason == "mystery");
        Assert.Contains((await queries.FileAsync(Api))!.Navigable, n => n is { Target: NavigationTarget.Link, Place: { Path: Controller, Name: "List" } });
    }

    [Theory]
    [InlineData("export function f(a: string): void;\nexport function f(a: number): void;\nexport function f(a: unknown) { return a; }\n|f(1);", 3)]
    [InlineData("type Size = 1;\nconst Size = 2;\nlet a: |Size;", 1)]
    [InlineData("type Size = 1;\nconst Size = 2;\nlet a = |Size;", 2)]
    [InlineData("const x = 1;\n{\n  const x = 2;\n  |x;\n}", 3)]
    [InlineData("const x = 1;\n{\n  const x = 2;\n}\n|x;", 1)]
    [InlineData("function f() {\n  if (true) {\n    var v = 1;\n  }\n  return |v;\n}", 3)]
    [InlineData("later();\nfunction |later() {}", 2)]
    [InlineData("type Boxed<T> = {\n  [K in keyof T]: |T[K];\n};", 1)]
    [InlineData("class A {\n  constructor(private readonly client: number) {}\n  get() { return this.|client; }\n}", 2)]
    [InlineData("class Base {\n  save() {}\n}\nclass Mine extends Base {\n  save() { super.|save(); }\n}", 2)]
    [InlineData("class Base {\n  save() {}\n}\nclass Mine extends Base {\n  go() { this.|save(); }\n}", 2)]
    [InlineData("interface A {\n  id: number;\n}\ntype B = A & { name: string };\nconst f = (b: B | null) => b?.|id;", 2)]
    [InlineData("interface A {\n  id: number;\n}\nconst a: A = { |id: 1 };", 2)]
    [InlineData("interface A {\n  id: number;\n}\nfunction f({ id: key }: A) { return |key; }", 4)]
    [InlineData("namespace Shop {\n  export const open = 1;\n}\nShop.|open;", 2)]
    [InlineData("try {} catch (error) {\n  |error;\n}", 1)]
    [InlineData("for (const item of []) {\n  |item;\n}", 1)]
    [InlineData("const api = {\n  orders: {\n    list() {},\n  },\n};\napi.orders.|list();", 3)]
    [InlineData("class Base {\n  save() {}\n}\nclass Child extends Base {\n  static save() {}\n}\nnew Child().|save();", 2)]
    [InlineData("class Base {\n  static save() {}\n}\nclass Child extends Base {\n  save() {}\n}\nChild.|save();", 2)]
    [InlineData("class Item {\n  read() {}\n  static read() {}\n}\nItem.|read();", 3)]
    [InlineData("class Item {\n  static read() {}\n  read() {}\n  static make() { this.|read(); }\n}", 2)]
    [InlineData("class Item {\n  static read() {}\n  read() {}\n  go() { this.|read(); }\n}", 3)]
    [InlineData("const Item = class {\n  static read() {}\n  read() {}\n};\nnew Item().|read();", 3)]
    [InlineData("const fallback = 1;\nfunction render(value = |fallback) {\n  var fallback = 2;\n  return value + fallback;\n}", 1)]
    [InlineData("const item = 1;\nfunction collect() {\n  for (var item of [1, 2]) {}\n  return |item;\n}", 3)]
    [InlineData("type Item = number;\ntype Unbox<T> = T extends Array<infer Item>\n  ? Item\n  : |Item;", 1)]
    [InlineData("type Item = number;\ntype Unbox<T> = T extends Array<infer Item>\n  ? |Item\n  : Item;", 2)]
    [InlineData("namespace Shop {\n  export interface Item {}\n  export const Item = 1;\n}\nlet a: Shop.|Item;", 2)]
    [InlineData("interface Item {\n  id: number;\n}\nconst item = {\n  id: 1,\n} as Item;\nitem.|id;", 2)]
    [InlineData("const item = {\n  id: 1,\n} as const;\nitem.|id;", 2)]
    [InlineData("interface Item {\n  id: number;\n}\nconst item = { |id: 1 } as Item;", 2)]
    [InlineData("interface Item {\n  id: number;\n}\nconst item = { |id: 1 } as unknown as Item;", 4)]
    [InlineData("interface Item {\n  id: number;\n}\nconst item = ({ |id: 1 }) as Item;", 2)]
    public async Task ScopesAndMembersFollowTheLanguage(string marked, int expectedLine)
    {

        (int line, int column) = Caret(marked, out string text);


        IReadOnlyList<DefinitionResult> found = await (await QueriesAsync(new Dictionary<string, string> { ["a.ts"] = text })).DefinitionAsync("a.ts", line, column);

        Assert.Equal(expectedLine, Assert.Single(found).Place.Line);
    }

    [Theory]
    [InlineData("const f = (a: { id: 1 } | { id: 2 }) => a.|id;")]
    [InlineData("class A {\n  id = 1;\n  go() { return function () { return this.|id; }; }\n}")]
    [InlineData("type A = B;\ntype B = A;\nlet a: A;\na.|x;")]
    [InlineData("import { gone } from './gone';\n|gone();")]
    [InlineData("interface Item {\n  id: number;\n}\n({ id: 1 } satisfies Item).|id;")]
    [InlineData("interface Factory {\n  make(): void;\n}\ndeclare const Maker: Factory;\nnew Maker().|make();")]
    [InlineData("class Item {\n  static read() {}\n}\nnew Item().|read();")]
    [InlineData("const Item = class { static read() {} } as unknown;\nItem.|read();")]
    public async Task WhatCouldBeSeveralThingsHasNoAnswer(string marked)
    {
        (int line, int column) = Caret(marked, out string text);

        Assert.Empty(await (await QueriesAsync(new Dictionary<string, string> { ["a.ts"] = text })).DefinitionAsync("a.ts", line, column));
    }

    [Fact]
    public async Task ASearchThatCannotBeCompleteSaysSo()
    {
        SymbolQueries queries = await QueriesAsync(Shop);

        Assert.Contains("types aren't worked out", await NoteAsync(Types, "|total: number"), StringComparison.Ordinal);
        Assert.Empty(await NoteAsync(Types, "interface |Order {"));

        async Task<string> NoteAsync(string path, string needle)
        {
            (int line, int column) = At(Shop[path], needle);
            return await queries.NoteOnAsync((await queries.SubjectAtAsync(path, line, column))!);
        }
    }

    [Fact]
    public async Task ATypeOfAModuleIsTheTypeNotTheValueOfItsName()
    {
        Dictionary<string, string> files = new()
        {
            ["model.ts"] = "export const Item = 1;\nexport interface Item {}",
            ["use.ts"] = "import * as Model from './model';\nexport type Wrapped = Model.Item;\nexport const one = Model.Item;",
        };

        Assert.Equal(2, Assert.Single(await DefinitionAsync(files, "use.ts", "Wrapped = Model.|Item")).Place.Line);
        Assert.Equal(1, Assert.Single(await DefinitionAsync(files, "use.ts", "one = Model.|Item")).Place.Line);
    }

    [Fact]
    public async Task ReferencesFollowANameThroughAModuleExportedAsANamespace()
    {
        Dictionary<string, string> files = new()
        {
            ["core.ts"] = "export function work() {}",
            ["bridge.ts"] = "export { work } from './core';\nexport * as again from './index';",
            ["index.ts"] = "export * as tools from './bridge';",
            ["use.ts"] = "import { tools } from './index';\ntools.work();",
        };

        IReadOnlyList<Usage> usages = await UsagesAsync(files, "core.ts", "|work", UsageSearch.References);

        Assert.Equal(["core.ts:1 Definition", "bridge.ts:1 Reference", "use.ts:2 Call"], Shown(usages));
    }

    [Fact]
    public async Task AConstructorsPropertyIsFoundInOtherFiles()
    {
        Dictionary<string, string> files = new()
        {
            ["model.ts"] = "export class Model {\n  constructor(public item: number) {}\n}",
            ["use.ts"] = "import { Model } from './model';\nnew Model(1).item;",
        };

        Assert.Equal(["model.ts:2 Definition", "use.ts:2 Reference"], Shown(await UsagesAsync(files, "model.ts", "|item", UsageSearch.References)));
    }

    [Fact]
    public async Task AVarThatRepeatsAParameterIsThatParameter()
    {
        Dictionary<string, string> files = new() { ["a.ts"] = "function f(value: number) {\n  var value;\n  return value;\n}" };

        Assert.Equal([1, 2], (await DefinitionAsync(files, "a.ts", "return |value")).Select(d => d.Place.Line));
    }

    [Fact]
    public async Task ACallInParenthesesIsACall()
    {
        Dictionary<string, string> files = new() { ["a.ts"] = "function work() {}\n(work)();\n(work!)();\n(work satisfies () => void)();" };

        Assert.Equal(["a.ts:2 Call", "a.ts:3 Call", "a.ts:4 Call"], Shown(await UsagesAsync(files, "a.ts", "|work", UsageSearch.Callers)));
    }

    [Fact]
    public async Task ASearchSurvivesItsFileBeingReadAgain()
    {
        Dictionary<string, string> files = Enumerable.Range(0, 400).ToDictionary(i => $"n{i}.ts", _ => "export const count = 1;");
        files["a.ts"] = "interface Base {}\ninterface Child extends Base {}";
        SymbolQueries queries = await QueriesAsync(files);
        (int line, int column) = At(files["a.ts"], "|Child");
        UsageSubject subject = (await queries.SubjectAtAsync("a.ts", line, column))!;

        foreach (string path in files.Keys.Where(p => p != "a.ts"))
        {
            await queries.FileAsync(path);
        }

        Assert.Equal(1, Assert.Single(await queries.UsagesAsync(subject, UsageSearch.Bases, null)).Place.Line);
    }

    [Theory]
    [InlineData("const url = '/api/orders';\nexport function load() { console.log('/api/|orders'); return fetch(url); }", 0)]
    [InlineData("export function load() { fetch('/api/|orders'); fetch('/api/backorders'); }", 7)]
    [InlineData("export function load() { fetch('/api/orders'); fetch('/api/|backorders'); }", 9)]
    [InlineData("export function load() { return fetch('/api/|orders').then(r => r.json()).catch(() => []); }", 7)]
    [InlineData("function get(label: string, url: string) { return fetch(url); }\nexport function load() { return get('/api/|orders', '/api/orders'); }", 0)]
    [InlineData("function get(label: string, url: string) { return fetch(url); }\nexport function load() { return get('orders', '/api/|orders'); }", 7)]
    [InlineData("const url = '/api/orders';\nfunction get(label: string, url: string) { return fetch(url); }\nexport function load() { return get('|orders', url); }", 0)]
    public async Task AnAddressIsTheOneItsOwnCallRequests(string marked, int expectedLine)
    {
        (int line, int column) = Caret(marked, out string text);
        SymbolQueries queries = await QueriesAsync(new Dictionary<string, string> { [Controller] = TwoLists, ["orders.ts"] = text });

        IReadOnlyList<DefinitionResult> found = await queries.DefinitionAsync("orders.ts", line, column);

        Assert.Equal(expectedLine, found.Count == 0 ? 0 : Assert.Single(found).Place.Line);
    }

    [Fact]
    public async Task ARequestsReferenceIsItsCallNotAnotherTextOnTheLine()
    {
        const string text = "const url = '/api/orders';\nexport function load() { console.log('/api/orders'); return fetch(url); }";
        Dictionary<string, string> files = new() { [Controller] = TwoLists, ["orders.ts"] = text };

        Usage request = Assert.Single(await UsagesAsync(files, Controller, "|List()", UsageSearch.References), u => u.Kind == UsageKind.Request);

        Assert.Equal(Position(text, text.IndexOf("fetch(url)", StringComparison.Ordinal)), (request.Place.Line, request.Place.Column));
    }

    [Fact]
    public async Task HostileFilesAreAnsweredInBoundedWork()
    {
        // Each of these takes for ever, or gigabytes, when every type is followed or every line is copied.
        string doubling = string.Join('\n', Enumerable.Range(0, 60).Select(i => $"interface T{i} extends T{i + 1}, T{i + 1}, T{i + 2} {{}}")) + "\nlet a: T0;\n" + string.Concat(Enumerable.Repeat("a.x;\n", 500));
        string circle = "const a = b.c, b = a.c;\ninterface C extends D {}\ninterface D extends C {}\nlet c: C;\nc.x;";
        string bundle = string.Concat(Enumerable.Range(0, 20_000).Select(i => $"let v{i}=v{i / 2};"));
        string nested = string.Concat(Enumerable.Repeat("function f(){", 200)) + "f();" + new string('}', 200);
        string blocks = string.Concat(Enumerable.Repeat("{}", 100_000));
        string inferred = "type A = B extends " + string.Concat(Enumerable.Repeat("[", 200)) + string.Join(',', Enumerable.Repeat("infer C", 20_000)) + new string(']', 200) + " ? C : C;";
        SymbolQueries queries = await QueriesAsync(new Dictionary<string, string> { ["blocks.ts"] = blocks, ["inferred.ts"] = inferred, ["doubling.ts"] = doubling, ["circle.ts"] = circle, ["bundle.ts"] = bundle, ["nested.ts"] = nested });

        foreach (string path in new[] { "blocks.ts", "inferred.ts", "doubling.ts", "circle.ts", "bundle.ts", "nested.ts" })
        {
            FileSemantics file = (await queries.FileAsync(path))!;
            Assert.All(file.Navigable, n => Assert.InRange(n.Place!.LineText.Length, 0, 400));
        }

        Assert.NotEmpty((await queries.SearchUsagesAsync("nested.ts", 1, 200 * "function f(){".Length, UsageSearch.References, null))!.Value.Usages);
    }

    private const string TwoLists = """
        using Microsoft.AspNetCore.Mvc;

        [Route("api")]
        public class OrdersController : ControllerBase
        {
            [HttpGet("orders")]
            public IActionResult List() => Ok();
            [HttpGet("backorders")]
            public IActionResult Late() => Ok();
        }
        """;

    private static async Task<SymbolQueries> QueriesAsync(IReadOnlyDictionary<string, string> texts)
    {
        CodeFiles files = new("", [.. texts.Keys], (wanted, _) => Task.FromResult<IReadOnlyDictionary<string, string>>(wanted.Where(texts.ContainsKey).ToDictionary(p => p, p => texts[p])));
        return new SymbolQueries(await CodeWorkspace.BuildAsync(files), SymbolChange.None);
    }

    private static async Task<IReadOnlyList<DefinitionResult>> DefinitionAsync(Dictionary<string, string> files, string path, string needle)
    {
        (int line, int column) = At(files[path], needle);
        return await (await QueriesAsync(files)).DefinitionAsync(path, line, column);
    }

    private static async Task<IReadOnlyList<Usage>> UsagesAsync(Dictionary<string, string> files, string path, string needle, UsageSearch search)
    {
        (int line, int column) = At(files[path], needle);
        return (await (await QueriesAsync(files)).SearchUsagesAsync(path, line, column, search, null))!.Value.Usages;
    }

    private static IEnumerable<string> Shown(IReadOnlyList<Usage> usages) =>
        usages.OrderBy(u => u.Kind != UsageKind.Definition).ThenBy(u => u.Place.Path == Page).ThenBy(u => u.Place.Path, StringComparer.Ordinal).ThenBy(u => u.Place.Line).Select(u => $"{u.Place.Path}:{u.Place.Line} {u.Kind}");

    private static (int Line, int Column) At(string text, string needle)
    {
        int at = text.IndexOf(needle.Replace("|", "", StringComparison.Ordinal), StringComparison.Ordinal);
        Assert.True(at >= 0, needle);
        return Position(text, at + needle.IndexOf('|', StringComparison.Ordinal));
    }

    private static (int Line, int Column) Caret(string marked, out string text)
    {
        // The last one: a type may have a bar of its own.
        int at = marked.LastIndexOf('|');
        text = marked.Remove(at, 1);
        return Position(text, at);
    }

    private static (int Line, int Column) Position(string text, int offset) => (text[..offset].Count(c => c == '\n') + 1, offset - (text.LastIndexOf('\n', Math.Max(0, offset - 1)) + 1));
}
