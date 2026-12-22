using Lumen.Code.TypeScript;
using Lumen.Code.TypeScript.Modules;

namespace Lumen.Triage.Tests;

/// <summary>Which file an import names, and where the name it brings in is declared, from the text of the commit alone.</summary>
public sealed class ModuleTests
{
    [Fact]
    public void EveryWayToNameAModuleIsRead()
    {
        ModuleFile file = Read("""
            import React, { useState as state, type FC } from 'react';
            import * as api from "./api";
            import type { Order } from './types';
            import { type Line } from './lines';
            import './orders.css';
            import legacy = require('./legacy');
            const Page = lazy(() => import(/* chunk */ './OrdersPage'));
            const old = require(`./old`);
            const built = import('./locales/' + name);
            const holed = import(`./locales/${name}`);
            declare module 'other' { import { X } from './not-this-file'; }
            """);

        Assert.Equal(
            [
                "react: default=React useState=state FC=FC",
                "./api: *=api",
                "./types (types): Order=Order",
                "./lines (types): Line=Line",
                "./orders.css:",
                "./legacy: *=legacy",
                "./OrdersPage:",
                "./old:",
            ],
            file.Imports.Select(i => $"{i.Specifier}{(i.IsTypeOnly ? " (types)" : "")}:{string.Concat(i.Names.Select(n => $" {n.Name}={n.Local}"))}"));
    }

    [Fact]
    public void ASpecifierKnowsItsPlace()
    {
        const string text = "import { a } from './a';";

        ModuleImport import = Assert.Single(Read(text).Imports);

        Assert.Equal(text.IndexOf("./a", StringComparison.Ordinal), import.Start);
    }

    [Fact]
    public void EveryWayToExportANameIsRead()
    {
        ModuleFile file = Read("""
            export const a = 1, { b, c: d, ...rest } = x, [e = 2] = y;
            export function f() {}
            export async function* g() {}
            export abstract class H {}
            export interface I {}
            export type J = string;
            export enum K { One }
            export declare const l: number;
            export { m, n as o, p as 'q-r' };
            export { s as t } from './s';
            export { default } from './Button';
            export * from './all';
            export * as ns from './ns';
            export type { U } from './u';
            export default function V() {}
            """);

        Assert.Equal(
            [
                "a<a", "b<b", "d<d", "rest<rest", "e<e", "f<f", "g<g", "H<H", "I<I", "J<J", "K<K", "l<l", "m<m", "o<n", "q-r<p",
                "t<s@./s", "default<default@./Button", "*<*@./all", "ns<*@./ns", "U<U@./u", "default<V",
            ],
            file.Exports.Select(e => $"{e.Name}<{e.Source}{(e.Specifier is null ? "" : "@" + e.Specifier)}"));
    }

    [Theory]
    [InlineData("export default OrdersPage;", "OrdersPage")]
    [InlineData("export default class Page {}", "Page")]
    [InlineData("export default memo(Page);", null)]
    [InlineData("export default () => null;", null)]
    public void ADefaultExportKnowsItsNameWhenItHasOne(string text, string? name)
    {
        ModuleExport export = Assert.Single(Read(text).Exports);

        Assert.Equal(("default", name), (export.Name, export.Source));
    }

    [Theory]
    [InlineData("./OrderRow", "web/src/orders/OrderRow.tsx")]
    [InlineData("./OrderRow.js", "web/src/orders/OrderRow.tsx")]
    [InlineData("./orders.css", "web/src/orders/orders.css")]
    [InlineData("./icon.svg?react", "web/src/orders/icon.svg")]
    [InlineData("./use.orders", "web/src/orders/use.orders.ts")]
    [InlineData(".", "web/src/orders/index.ts")]
    [InlineData("../orders", "web/src/orders/index.ts")]
    [InlineData("../api", "web/src/api.ts")]
    [InlineData("../api/", "web/src/api/index.ts")]
    [InlineData("./Missing", null)]
    [InlineData("../../../../outside", null)]
    [InlineData("react", null)]
    [InlineData("@contoso/ui", null)]
    [InlineData("", null)]
    [InlineData("?raw", null)]
    public void ASpecifierNamesAFileOfTheCommitOrNone(string specifier, string? expected)
    {
        ModuleResolver resolver = Resolver([
            "web/src/orders/OrderRow.tsx", "web/src/orders/orders.css", "web/src/orders/icon.svg", "web/src/orders/use.orders.ts",
            "web/src/orders/index.ts", "web/src/api.ts", "web/src/api/index.ts"]);

        Assert.Equal(expected, resolver.Resolve("web/src/orders/OrdersPage.tsx", specifier));
    }

    [Fact]
    public void PathsComeFromTheNearestTsConfigWithCommentsAndTrailingCommas()
    {
        ModuleResolver resolver = Resolver(["web/src/ui/Button.tsx", "web/src/special.ts", "web/gen/client.ts", "src/ui/Button.tsx"], new()
        {
            ["tsconfig.json"] = """{ "compilerOptions": { "paths": { "@/*": ["./src/*"] } } }""",
            ["web/tsconfig.json"] = """
                {
                  // Vite needs the same alias.
                  "compilerOptions": { "paths": { "@/*": ["./missing/*", "./src/*"], "@/exact": ["./src/special"], "@/gen/*": ["./gen/*"], }, },
                }
                """,
        });

        Assert.Equal("web/src/ui/Button.tsx", resolver.Resolve("web/src/App.tsx", "@/ui/Button"));
        Assert.Equal("web/src/special.ts", resolver.Resolve("web/src/App.tsx", "@/exact"));
        Assert.Equal("web/gen/client.ts", resolver.Resolve("web/src/App.tsx", "@/gen/client"));
        Assert.Equal("src/ui/Button.tsx", resolver.Resolve("tools/check.ts", "@/ui/Button"));
    }

    [Fact]
    public void AnExtendedConfigKeepsItsOwnFolder()
    {
        ModuleResolver resolver = Resolver(["shared/lib/dates.ts", "web/app/routes.ts"], new()
        {
            ["base.json"] = "{}",
            ["tsconfig.base.json"] = """{ "compilerOptions": { "paths": { "#lib/*": ["shared/lib/*"], "#app/*": ["${configDir}/app/*"] } } }""",
            ["web/tsconfig.json"] = """{ "extends": ["@contoso/tsconfig/base.json", "../tsconfig.base"] }""",
        });

        Assert.Equal("shared/lib/dates.ts", resolver.Resolve("web/src/App.tsx", "#lib/dates"));
        Assert.Equal("web/app/routes.ts", resolver.Resolve("web/src/App.tsx", "#app/routes"));
    }

    [Fact]
    public void AConfigThatOnlyListsProjectsLeavesThePathsToThem()
    {
        ModuleResolver resolver = Resolver(["web/src/ui/Button.tsx"], new()
        {
            ["web/tsconfig.json"] = """{ "files": [], "references": [{ "path": "./tsconfig.node.json" }, { "path": "./tsconfig.app.json" }] }""",
            ["web/tsconfig.node.json"] = "{}",
            ["web/tsconfig.app.json"] = """{ "compilerOptions": { "paths": { "@/*": ["./src/*"] } } }""",
        });

        Assert.Equal("web/src/ui/Button.tsx", resolver.Resolve("web/src/App.tsx", "@/ui/Button"));
    }

    [Theory]
    [InlineData("{ '@': path.resolve(__dirname, './src') }")]
    [InlineData("{ '@': path.join(import.meta.dirname, 'src') }")]
    [InlineData("{ '@': resolve('src') }")]
    [InlineData("{ '@': fileURLToPath(new URL('./src', import.meta.url)) }")]
    [InlineData("{ '@': new URL('./src', import.meta.url).pathname }")]
    [InlineData("{ '@': `${__dirname}/src` }")]
    [InlineData("{ '@/': '/src/' }")]
    [InlineData("[{ find: '@', replacement: path.resolve(__dirname, 'src') }]")]
    public void ViteAliasesAreReadHoweverTheyAreUsuallyWritten(string alias)
    {
        foreach (string name in new[] { "vite.config.ts", "vite.config.js" })
        {
            ModuleResolver resolver = Resolver(["web/src/ui/Button.tsx"], new()
            {
                ["web/" + name] = $"export default defineConfig(({{ mode }}) => ({{ plugins: [react()], resolve: {{ alias: {alias} }} }}));",
            });

            Assert.Equal("web/src/ui/Button.tsx", resolver.Resolve("web/src/App.tsx", "@/ui/Button"));
            Assert.Null(resolver.Resolve("web/src/App.tsx", "@contoso/ui/Button"));
        }
    }

    [Theory]
    [InlineData("{ '@': process.env.SRC }")]
    [InlineData("{ '@': path.resolve(root, 'src') }")]
    [InlineData("{ '@': path.resolve(__dirname, '../../../src') }")]
    [InlineData("{ '@': 'C:/src' }")]
    [InlineData("{ ...shared }")]
    [InlineData("aliases")]
    public void AViteAliasThatOnlyRunningTheConfigWouldTellIsLeftOut(string alias)
    {
        ModuleResolver resolver = Resolver(["web/src/ui/Button.tsx", "src/ui/Button.tsx"], new() { ["web/vite.config.ts"] = $"export default {{ resolve: {{ alias: {alias} }} }};" });

        Assert.Null(resolver.Resolve("web/src/App.tsx", "@/ui/Button"));
    }

    [Fact]
    public void ARootedSpecifierStartsAtVitesRootThenItsPublicFolder()
    {
        ModuleResolver resolver = Resolver(["web/src/main.tsx", "web/public/logo.svg"], new() { ["web/vite.config.ts"] = "export default {};" });

        Assert.Equal("web/src/main.tsx", resolver.Resolve("web/index.html", "/src/main.tsx"));
        Assert.Equal("web/public/logo.svg", resolver.Resolve("web/src/App.tsx", "/logo.svg"));
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("[]")]
    [InlineData("""{ "extends": "./tsconfig.json", "references": [{ "path": "." }, 3], "compilerOptions": { "paths": { "*": "x", "@/*": [1] }, "baseUrl": 4 } }""")]
    [InlineData("""{ "compilerOptions": { "baseUrl": ["src"], "paths": { "@/*": "./src/*" } }, "include": "src" }""")]
    [InlineData("""{ "compilerOptions": { "baseUrl": "/etc", "paths": { "@/*": ["/etc/*", "../../*", "C:/*"], "a*b*c": ["src/*"] } } }""")]
    public void AConfigThatMakesNoSenseResolvesNothingAndFailsNothing(string text)
    {
        ModuleResolver resolver = Resolver(["src/a.ts"], new() { ["tsconfig.json"] = text });

        Assert.Null(resolver.Resolve("src/App.tsx", "@/a"));
        Assert.Equal("src/a.ts", resolver.Resolve("src/App.tsx", "./a"));
    }

    [Fact]
    public void ConfigsThatExtendEachOtherManyTimesOverAreReadOnce()
    {
        string many = string.Join(',', Enumerable.Repeat("\"./tsconfig.json\", \"./tsconfig.b.json\"", 20));
        string text = $$"""{ "extends": [{{many}}], "references": [{{string.Join(',', Enumerable.Repeat("""{ "path": "./tsconfig.b.json" }""", 5_000))}}] }""";
        ModuleResolver resolver = Resolver(["src/a.ts"], new() { ["tsconfig.json"] = text, ["tsconfig.b.json"] = text });

        Assert.Null(resolver.Resolve("src/App.tsx", "@/a"));
    }

    [Theory]
    [InlineData("""{ "extends": "\ud800" }""")]
    [InlineData("""{ "compilerOptions": { "paths": { "\ud800*": ["./src/*"] } } }""")]
    [InlineData("""{ "compilerOptions": { "paths": { "@/*": ["\ud800"] } } }""")]
    public void AConfigWithTextThatIsNotUnicodeIsNotRead(string text)
    {
        Assert.Null(Resolver(["src/a.ts"], new() { ["tsconfig.json"] = text }).Resolve("src/App.tsx", "@/a"));
    }

    [Fact]
    public void ATargetTakesTheMatchedPartOnlyOnce()
    {
        string stars = new('*', 400_000);
        ModuleResolver resolver = Resolver(["src/a.ts"], new() { ["tsconfig.json"] = $$"""{ "compilerOptions": { "paths": { "@/*": ["{{stars}}", "./src/*"] } } }""" });

        Assert.Null(resolver.Resolve("src/App.tsx", "@/" + new string('b', 100_000)));
        Assert.Equal("src/a.ts", resolver.Resolve("src/App.tsx", "@/a"));
    }

    [Theory]
    [InlineData("./a.js", "a.ts", "a.ts", "a.js", "a.js.ts")]
    [InlineData("./a.js", "a.js", "a.js", "a.d.ts")]
    [InlineData("./a.mjs", "a.mjs", "a.mjs", "a.d.mts")]
    [InlineData("./a.mjs", "a.d.mts", "a.d.mts")]
    [InlineData("./a", "a.js", "a.js", "a.d.ts")]
    public void TheSourceComesBeforeItsOutputAndCodeBeforeItsTypes(string specifier, string expected, params string[] files)
    {
        Assert.Equal(expected, Resolver(files).Resolve("main.ts", specifier));
    }

    [Fact]
    public void AFileTakesTheAliasesOfTheProjectThatIncludesIt()
    {
        ModuleResolver resolver = Resolver(["src/a.ts", "tools/a.ts", "both/a.ts"], new()
        {
            ["tsconfig.json"] = """{ "files": [], "references": [{ "path": "./tsconfig.tools.json" }, { "path": "./tsconfig.app.json" }] }""",
            ["tsconfig.tools.json"] = """{ "include": ["tools/**/*.ts", "both"], "compilerOptions": { "paths": { "@/*": ["./tools/*"] } } }""",
            ["tsconfig.app.json"] = """{ "include": ["src", "both"], "compilerOptions": { "paths": { "@/*": ["./src/*"] } } }""",
        });

        Assert.Equal("src/a.ts", resolver.Resolve("src/main.ts", "@/a"));
        Assert.Equal("tools/a.ts", resolver.Resolve("tools/main.ts", "@/a"));
        Assert.Null(resolver.Resolve("both/main.ts", "@/a"));
    }

    [Fact]
    public void InheritedPathsStartAtTheBaseUrlOfTheConfigThatInheritsThem()
    {
        ModuleResolver resolver = Resolver(["shared/a.ts", "web/src/shared/a.ts"], new()
        {
            ["tsconfig.base.json"] = """{ "compilerOptions": { "paths": { "@/*": ["./shared/*"] } } }""",
            ["web/tsconfig.json"] = """{ "extends": "../tsconfig.base", "compilerOptions": { "baseUrl": "src" } }""",
        });

        Assert.Equal("web/src/shared/a.ts", resolver.Resolve("web/main.ts", "@/a"));
        Assert.Equal("web/src/shared/a.ts", resolver.Resolve("web/main.ts", "shared/a"));
    }

    [Fact]
    public void AnEmptyMapOfPathsClearsAnInheritedOne()
    {
        ModuleResolver resolver = Resolver(["src/a.ts"], new()
        {
            ["tsconfig.json"] = """{ "extends": ["./tsconfig.base", "./tsconfig.clear"] }""",
            ["tsconfig.base.json"] = """{ "compilerOptions": { "paths": { "@/*": ["./src/*"] } } }""",
            ["tsconfig.clear.json"] = """{ "compilerOptions": { "paths": {} } }""",
        });

        Assert.Null(resolver.Resolve("main.ts", "@/a"));
    }

    [Theory]
    [InlineData("tsconfig.app.json", true)]
    [InlineData("web/vite.config.mts", true)]
    [InlineData("configs/tsconfig/base.json", true)]
    [InlineData("packages/typescript-config/react.json", true)]
    [InlineData("package.json", true)]
    [InlineData("package-lock.json", false)]
    [InlineData("src/tsconfig.ts", false)]
    public void SharedConfigsAreFoundByTheirFolder(string path, bool expected)
    {
        Assert.Equal(expected, ModuleResolver.IsConfig(path));
    }

    [Fact]
    public void AHugeConfigIsNotRead()
    {
        string text = """{ "compilerOptions": { "paths": { "@/*": ["./src/*"] } } }""" + new string(' ', 1_000_000);

        Assert.Null(Resolver(["src/a.ts"], new() { ["tsconfig.json"] = text }).Resolve("main.ts", "@/a"));
    }

    [Theory]
    [InlineData("const old = { resolve: { alias: { '@': '/old' } } }; export default { resolve: { alias: { '@': '/src' } } };", "src/a.ts")]
    [InlineData("const config = defineConfig({ resolve: { alias: { '@': '/src' } } }); export default config;", "src/a.ts")]
    [InlineData("const config: UserConfig = { resolve: { alias: { '@': '/src' } } }; export default defineConfig(config);", "src/a.ts")]
    [InlineData("export default defineConfig(async () => { const port = 1; return { resolve: { alias: { '@': '/src' } } }; });", "src/a.ts")]
    [InlineData("export default { resolve: { alias: { '@': '/src' } } } satisfies UserConfig;", "src/a.ts")]
    [InlineData("export default mergeConfig(base, defineConfig({ resolve: { alias: { '@': '/src' } } }));", "src/a.ts")]
    [InlineData("module.exports = { resolve: { alias: { '@': '/src' } } };", "src/a.ts")]
    [InlineData("export default defineConfig(({ mode }) => { if (mode) { return { resolve: { alias: { '@': '/old' } } }; } return { resolve: { alias: { '@': '/src' } } }; });", null)]
    [InlineData("export default { plugins: [{ resolve: { alias: { '@': '/old' } } }] };", null)]
    [InlineData("const a = b; const b = a; export default a;", null)]
    [InlineData("export default { resolve: { alias: { '@': '/src' } } }; const = ;", null)]
    public void OnlyTheConfigThatIsExportedCounts(string config, string? expected)
    {
        ModuleResolver resolver = Resolver(["src/a.ts", "old/a.ts"], new() { ["vite.config.ts"] = config });

        Assert.Equal(expected, resolver.Resolve("main.ts", "@/a"));
    }

    [Fact]
    public void AViteAliasComesBeforeEverythingElse()
    {
        ModuleResolver resolver = Resolver(["a.ts", "src/a.ts", "other/b.ts"], new()
        {
            ["vite.config.ts"] = "export default { resolve: { alias: { './a': '/src/a.ts', '@': '/src' } } };",
            ["tsconfig.json"] = """{ "compilerOptions": { "paths": { "@/*": ["./other/*"] } } }""",
        });

        Assert.Equal("src/a.ts", resolver.Resolve("main.ts", "./a"));
        Assert.Null(resolver.Resolve("main.ts", "@/b"));
    }

    [Fact]
    public void AnImportWrittenAsATypeIsOneOfTypes()
    {
        ModuleFile file = Read("""
            let a: import('./a').T | null = null;
            let b: typeof import('./b');
            let c = x as import('./c').T<string>;
            type D = import('./d').A.B;
            let e: Promise<import('./e').T>;
            const f = await import('./f');
            const g = (await import('./g')).run<string>();
            import('./h').then(m => m.run());
            const i = import('./i') as Promise<X>;
            """);

        Assert.Equal(["./a", "./b", "./c", "./d", "./e"], file.Imports.Where(i => i.IsTypeOnly).Select(i => i.Specifier));
        Assert.Equal(["./f", "./g", "./h", "./i"], file.Imports.Where(i => !i.IsTypeOnly).Select(i => i.Specifier));
    }

    [Fact]
    public void ANameThatIsAmbiguousFurtherDownStaysNobodys()
    {
        ModuleGraph graph = Graph(new()
        {
            ["index.ts"] = "export * from './ambiguous'; export * from './third';",
            ["renamed.ts"] = "export { x as y } from './ambiguous';",
            ["ambiguous.ts"] = "export * from './first'; export * from './second';",
            ["first.ts"] = "export const x = 1;",
            ["second.ts"] = "export const x = 2;",
            ["third.ts"] = "export const x = 3;",
        });

        Assert.Null(graph.Origin("index.ts", "x"));
        Assert.Null(graph.Origin("renamed.ts", "y"));
    }

    [Theory]
    [InlineData("""{ "name": "@acme/ui", "exports": { ".": "./src/main.ts", "./*": "./src/*.tsx" } }""", "@acme/ui", "packages/ui/src/main.ts")]
    [InlineData("""{ "name": "@acme/ui", "exports": { ".": "./src/main.ts", "./*": "./src/*.tsx" } }""", "@acme/ui/Button", "packages/ui/src/Button.tsx")]
    [InlineData("""{ "name": "@acme/ui", "exports": { ".": "./src/main.ts" } }""", "@acme/ui/Button", null)]
    [InlineData("""{ "name": "@acme/ui", "exports": { "types": "./dist/main.d.ts", "import": "./dist/main.js" } }""", "@acme/ui", "packages/ui/src/main.ts")]
    [InlineData("""{ "name": "@acme/ui", "main": "dist/main.js" }""", "@acme/ui", "packages/ui/src/main.ts")]
    [InlineData("""{ "name": "@acme/ui", "types": "./dist/main.d.ts" }""", "@acme/ui", "packages/ui/src/main.ts")]
    [InlineData("""{ "name": "@acme/ui" }""", "@acme/ui", "packages/ui/src/index.ts")]
    [InlineData("""{ "name": "@acme/ui" }""", "@acme/ui/src/Button", "packages/ui/src/Button.tsx")]
    [InlineData("""{ "name": "@acme/ui" }""", "@acme/other", null)]
    [InlineData("""{ "name": "@acme/ui", "exports": "../../../../etc/hosts" }""", "@acme/ui/x", null)]
    [InlineData("""{ "name": "@acme/ui", "exports": { ".": "\ud800" } }""", "@acme/ui", null)]
    [InlineData("""{ "name": 3 }""", "@acme/ui", null)]
    [InlineData("not json", "@acme/ui", null)]
    public void ThePackagesOfTheRepositoryAreFoundByName(string package, string specifier, string? expected)
    {
        ModuleResolver resolver = Resolver(["packages/ui/src/main.ts", "packages/ui/src/index.ts", "packages/ui/src/Button.tsx"], new() { ["packages/ui/package.json"] = package });

        Assert.Equal(expected, resolver.Resolve("apps/web/src/App.tsx", specifier));
    }

    [Fact]
    public void ANameTwoPackagesHaveIsNeither()
    {
        ModuleResolver resolver = Resolver(["a/index.ts", "b/index.ts"], new() { ["a/package.json"] = """{ "name": "same" }""", ["b/package.json"] = """{ "name": "same" }""" });

        Assert.Null(resolver.Resolve("App.tsx", "same"));
    }

    [Fact]
    public void ANameIsTracedThroughIndexFilesToWhereItIsDeclared()
    {
        ModuleGraph graph = Graph(new()
        {
            ["src/index.ts"] = "export * from './orders'; export { default as Button } from './Button'; export * as dates from './dates';",
            ["src/orders/index.ts"] = "import { OrderRow as Row } from './OrderRow'; export { Row }; export * from './OrderList';",
            ["src/orders/OrderRow.tsx"] = "export const OrderRow = () => null;",
            ["src/orders/OrderList.tsx"] = "export function OrderList() {} export default OrderList;",
            ["src/Button.tsx"] = "const Button = () => null; export default Button;",
            ["src/dates.ts"] = "export const today = 1;",
        });

        Assert.Equal(new ModuleOrigin("src/orders/OrderRow.tsx", "OrderRow"), graph.Origin("src/index.ts", "Row"));
        Assert.Equal(new ModuleOrigin("src/orders/OrderList.tsx", "OrderList"), graph.Origin("src/index.ts", "OrderList"));
        Assert.Equal(new ModuleOrigin("src/Button.tsx", "Button"), graph.Origin("src/index.ts", "Button"));
        Assert.Equal(new ModuleOrigin("src/dates.ts", "*"), graph.Origin("src/index.ts", "dates"));
        Assert.Null(graph.Origin("src/index.ts", "default"));
        Assert.Null(graph.Origin("src/index.ts", "Missing"));
    }

    [Fact]
    public void ANameTwoModulesPassOnBelongsToNeitherUnlessItIsTheSameOne()
    {
        ModuleGraph graph = Graph(new()
        {
            ["src/index.ts"] = "export * from './a'; export * from './b';",
            ["src/a.ts"] = "export const clash = 1; export * from './shared';",
            ["src/b.ts"] = "export const clash = 2; export * from './shared';",
            ["src/shared.ts"] = "export const shared = 1;",
        });

        Assert.Null(graph.Origin("src/index.ts", "clash"));
        Assert.Equal(new ModuleOrigin("src/shared.ts", "shared"), graph.Origin("src/index.ts", "shared"));
    }

    [Fact]
    public void CirclesAndEndlessChainsOfExportsEnd()
    {
        Dictionary<string, string> files = Enumerable.Range(0, 5_000).ToDictionary(i => $"src/m{i}.ts", i => $"export * from './m{i + 1}';");
        files["src/a.ts"] = "export * from './b'; export { x } from './b';";
        files["src/b.ts"] = "export * from './a'; export { x } from './a';";
        ModuleGraph graph = Graph(files);

        Assert.Null(graph.Origin("src/a.ts", "x"));
        Assert.Null(graph.Origin("src/a.ts", "y"));
        Assert.Null(graph.Origin("src/m0.ts", "y"));
    }

    [Fact]
    public void AnIndexOfManyModulesFindsTheLastOne()
    {
        Dictionary<string, string> files = Enumerable.Range(0, 300).ToDictionary(i => $"src/m{i}.ts", i => $"export const v{i} = {i};");
        files["src/index.ts"] = string.Concat(Enumerable.Range(0, 300).Select(i => $"export * from './m{i}';\n"));

        Assert.Equal(new ModuleOrigin("src/m299.ts", "v299"), Graph(files).Origin("src/index.ts", "v299"));
    }

    private static ModuleFile Read(string text)
    {
        TypeScriptTree? tree = TypeScriptSource.Parse("a.ts", text, TestContext.Current.CancellationToken);
        Assert.NotNull(tree);
        return ModuleReader.Read(tree);
    }

    private static ModuleResolver Resolver(string[] paths, Dictionary<string, string>? configs = null) =>
        new(paths.Concat(configs?.Keys ?? Enumerable.Empty<string>()).ToHashSet(StringComparer.Ordinal), configs ?? []);

    private static ModuleGraph Graph(Dictionary<string, string> files) =>
        new(files.ToDictionary(f => f.Key, f => Read(f.Value)).GetValueOrDefault, Resolver([.. files.Keys]));
}
