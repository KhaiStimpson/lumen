using Lumen.Domain;
using Lumen.Triage.Tests.Support;

namespace Lumen.Triage.Tests.Triage;

/// <summary>What of a TypeScript change folds, and the look-alikes that must stay open. <c>⏎</c> is a line break.</summary>
public sealed class TypeScriptFoldTests
{
    [Theory]
    [InlineData("function f() {⏎return a;⏎}", "function f() {⏎  return a;⏎}")]
    [InlineData("send(a, b);", "send(⏎  a,⏎  b,⏎);")]
    [InlineData("const a = { b: 1, c: 2 };", "const a = {⏎  b: 1,⏎  c: 2,⏎};")]
    [InlineData("const a = 'x';", "const a = \"x\"")]
    [InlineData("interface A { b: string, c: number }", "interface A {⏎  b: string;⏎  c: number;⏎}")]
    [InlineData("const a = b ? c : d;", "const a = b⏎  ? c⏎  : d;")]
    [InlineData("load().then(a).catch(b);", "load()⏎  .then(a)⏎  .catch(b);")]
    [InlineData("const a = <p className='x' id='y'>Hi</p>;", "const a = (⏎  <p className=\"x\" id=\"y\">Hi</p>⏎);", false)]
    [InlineData("const a = <p className='x' id='y'>Hi</p>;", "const a = <p⏎  className=\"x\"⏎  id=\"y\"⏎>⏎  Hi⏎</p>;")]
    [InlineData("const a = <p>⏎<b>x</b>⏎</p>;", "const a = <p>⏎    <b>x</b>⏎</p>;")]
    [InlineData("const a = <p>one two⏎three</p>;", "const a = <p>⏎  one two three⏎</p>;")]
    public void AFormattersWorkFolds(string before, string after, bool folds = true) => Check(folds ? ChangeClass.Formatting : ChangeClass.BehaviourChange, folds, before, after);

    [Theory]
    [InlineData("function f() {⏎  return a;⏎}", "function f() {⏎  return⏎  a;⏎}")]
    [InlineData("const f = async (a) => a;", "const f = async⏎(a) => a;")]
    [InlineData("a⏎++b", "a++⏎b")]
    [InlineData("const a = b;⏎(c || d).e();", "const a = b⏎(c || d).e();")]
    [InlineData("const a = `x⏎y`;", "const a = `x⏎  y`;")]
    [InlineData("const a = 'x y';", "const a = 'x  y';")]
    [InlineData("const a = 'it\\'s';", "const a = 'it\\\\s';")]
    [InlineData("save();", "save(,);")]
    [InlineData("const a = [1,,];", "const a = [1,];")]
    [InlineData("const a = <p>a <b>x</b></p>;", "const a = <p>a<b>x</b></p>;")]
    [InlineData("const a = <p>a <b>x</b></p>;", "const a = <p>a⏎  <b>x</b></p>;")]
    [InlineData("const a = <p>a b</p>;", "const a = <p>a  b</p>;")]
    [InlineData("const a = /a b/;", "const a = /a  b/;")]
    [InlineData("const a = b as C;", "const a = b⏎as C;")]
    [InlineData("while (a);⏎b();", "while (a)⏎b();")]
    [InlineData("// @ts-ignore⏎send(a, b);", "// @ts-ignore⏎send(⏎  a,⏎  b,⏎);")]
    [InlineData("const a = 1;", "const a = 1; }")]
    public void WhatMayMeanSomethingElseStaysOpen(string before, string after) => Check(ChangeClass.BehaviourChange, false, before, after);

    [Theory]
    [InlineData("// one⏎a();", "// two⏎a();", ChangeClass.CommentsOnly)]
    [InlineData("a();", "/** What it does. */⏎a();", ChangeClass.CommentsOnly)]
    [InlineData("const a = <p>⏎  <b />⏎</p>;", "const a = <p>⏎  {/* The mark. */}⏎  <b />⏎</p>;", ChangeClass.CommentsOnly)]
    [InlineData("a();", "// eslint-disable-next-line no-console⏎a();", ChangeClass.BehaviourChange)]
    [InlineData("// @ts-expect-error⏎a();", "a();", ChangeClass.BehaviourChange)]
    [InlineData("import('./a');", "import(/* webpackChunkName: 'a' */ './a');", ChangeClass.BehaviourChange)]
    [InlineData("const a = '// one';", "const a = '// two';", ChangeClass.BehaviourChange)]
    [InlineData("const a = <p>// one</p>;", "const a = <p>// two</p>;", ChangeClass.BehaviourChange)]
    [InlineData("function f() { return a }", "function f() { return /*⏎*/ a }", ChangeClass.BehaviourChange)]
    [InlineData("const a = <p>a b</p>;", "const a = <p>a {/* c */}b</p>;", ChangeClass.BehaviourChange)]
    public void OnlyACommentForPeopleFolds(string before, string after, ChangeClass expected) => Check(expected, expected == ChangeClass.CommentsOnly, before, after);

    [Theory]
    [InlineData("import { b, a } from './x';", "import { a, b } from './x';", true)]
    [InlineData("import { b as c, a } from './x';", "import {⏎  a,⏎  b as c,⏎} from './x';", true)]
    [InlineData("import type { A } from './a';⏎import type { B } from './b';", "import type { B } from './b';⏎import type { A } from './a';", true)]
    [InlineData("import { a } from './a';⏎import type { B } from './b';", "import type { B } from './b';⏎import { a } from './a';", true)]
    [InlineData("import { a } from './a';⏎import { b } from './b';", "import { b } from './b';⏎import { a } from './a';", false)]
    [InlineData("import './a.css';⏎import './b.css';", "import './b.css';⏎import './a.css';", false)]
    [InlineData("import { a } from './a';", "import { a } from './a';⏎import { b } from './b';", false)]
    [InlineData("import { a, b } from './a';", "import { a } from './a';", false)]
    [InlineData("import { a } from './a';", "import { a } from './b';", false)]
    [InlineData("import { a as b, b as a } from './a';", "import { a, b } from './a';", false)]
    [InlineData("import { a } from './a';⏎export * from './b';", "export * from './b';⏎import { a } from './a';", false)]
    public void OnlyTheOrderOfImportedNamesFolds(string before, string after, bool folds) => Check(ChangeClass.ImportsOnly, folds, before + "⏎run();", after + "⏎run();");

    [Theory]
    [InlineData("export function f(a: number) {⏎  return a + 1;⏎}", "export function f(b: number) {⏎  return b + 1;⏎}", true)]
    [InlineData("const row = 1;⏎export const all = [row];", "const line = 1;⏎export const all = [line];", true)]
    [InlineData("interface P { a: number }⏎export const f = (p: P) => p.a;", "interface Q { a: number }⏎export const f = (p: Q) => p.a;", true)]
    [InlineData("import a from './a';⏎a();", "import b from './a';⏎b();", true)]
    [InlineData("/** @param a - One. */⏎export function f(a: number) { return a; }", "/** @param b - One. */⏎export function f(b: number) { return b; }", true)]
    [InlineData("export const a = 1;", "export const b = 1;", false)]
    [InlineData("const a = 1;⏎export { a };", "const b = 1;⏎export { b };", false)]
    [InlineData("const a = 1;⏎use(a);", "const b = 1;⏎use(b);", false)]
    [InlineData("import { a } from './a';⏎a();", "import { b } from './a';⏎b();", false)]
    [InlineData("export const f = (x) => x.a;", "export const f = (x) => x.b;", false)]
    [InlineData("export const f = ({ a }) => a;", "export const f = ({ b }) => b;", false)]
    [InlineData("export const f = (a) => ({ a });", "export const f = (b) => ({ b });", false)]
    [InlineData("export const f = (a) => g(a);", "export const f = (b) => g(a);", false)]
    [InlineData("export const f = (a) => b + a;", "export const f = (b) => b + b;", false)]
    [InlineData("export const f = () => alert(1);", "export const f = () => confirm(1);", false)]
    [InlineData("export const f = (a, b) => a - b;", "export const f = (b, a) => b - a;", false)]
    [InlineData("export const f = (Row) => <Row />;", "export const f = (row) => <row />;", false)]
    [InlineData("export class A { a = 1; }", "export class A { b = 1; }", false)]
    [InlineData("class A {}⏎export const f = () => new A();", "class B {}⏎export const f = () => new B();", false)]
    [InlineData("export const f = (a) => eval('a') + a;", "export const f = (b) => eval('a') + b;", false)]
    [InlineData("export const f = (React) => <p>{React}</p>;", "export const f = (R) => <p>{R}</p>;", false)]
    public void OnlyANameNobodyElseSeesIsAPureRename(string before, string after, bool folds) => Check(folds ? ChangeClass.Rename : ChangeClass.BehaviourChange, folds, before, after);

    [Fact]
    public void ARenameThatMissesAUseStaysOpen()
    {
        string between = string.Concat(Enumerable.Range(0, 10).Select(i => $"step{i}();\n"));

        // Two hunks: the name in the second now means the other declaration.
        IReadOnlyList<HunkTriage> hunks = TriageHarness.Run(new TestFile("web/a.tsx",
            "import b from './b';\nexport function f(a) {\n" + between + "  return () => a;\n}\n",
            "import b from './b';\nexport function f(c) {\n" + between + "  return () => b;\n}\n")).Hunks;

        Assert.All(hunks, h => Assert.Equal(FoldKind.Open, h.Fold));
    }

    private const string Helper = "function total(rows) {\n  return rows.length + limit;\n}\n";

    [Fact]
    public void AFunctionThatMovesInItsFileFolds()
    {
        string other = "export function page(a) {\n  return a.b.c.d;\n}\nexport function last(a) {\n  return a.e.f.g;\n}\n";

        IReadOnlyList<HunkTriage> hunks = TriageHarness.Run(new TestFile("web/a.ts", Helper + other, other + Helper)).Hunks;

        Assert.All(hunks, h => Assert.Equal((ChangeClass.Move, FoldKind.Mechanical), (h.Class, h.Fold)));
        Assert.NotEmpty(hunks);
    }

    [Theory]
    [InlineData("const total = (rows) => rows.length;\n")]
    [InlineData("class Total {\n  rows = 1;\n}\n")]
    [InlineData("// @ts-ignore\nfunction total(rows) {\n  return rows.length;\n}\n")]
    public void WhatRunsWhereItStandsOrIsMarkedForAToolStaysOpenWhenItMoves(string moved)
    {
        string other = "export function page(a) {\n  return a.b.c.d;\n}\nexport function last(a) {\n  return a.e.f.g;\n}\n";

        Assert.All(TriageHarness.Run(new TestFile("web/a.ts", moved + other, other + moved)).Hunks, h => Assert.Equal(FoldKind.Open, h.Fold));
    }

    [Theory]
    [InlineData("import { limit } from '../limits';\n", "import { limit } from '../../limits';\n", FoldKind.Mechanical)]
    [InlineData("import { limit } from '../limits';\n", "import { limit } from '../limits';\n", FoldKind.Open)]
    [InlineData("import { limit } from '../limits';\n", "import { max as limit } from '../../limits';\n", FoldKind.Open)]
    [InlineData("const limit = 1;\n", "const limit = 1;\n", FoldKind.Open)]
    public void AFunctionThatMovesToAnotherFileFoldsWhenItsNamesMeanTheSame(string source, string target, FoldKind expected)
    {
        const string rest = "export const kept = 1;\n";

        TriageResult result = TriageHarness.Run(
            new TestFile("web/src/pages/a.ts", source + rest + Helper, source + rest),
            new TestFile("web/src/pages/deep/b.ts", target + rest, target + rest + Helper));

        Assert.All(result.Hunks, h => Assert.Equal((ChangeClass.Move, expected), (h.Class, h.Fold)));
        Assert.Equal(2, Assert.Single(result.Groups).Members.Count);
    }

    [Fact]
    public void AMovedFunctionsEditedLineStaysOpen()
    {
        string other = "export function page(a) {\n  return a.b.c.d;\n}\nexport function last(a) {\n  return a.e.f.g;\n}\n";
        const string body = "function total(rows) {\n  const a = rows.a;\n  const b = rows.b;\n  const c = rows.c;\n  return a + b + c;\n}\n";

        IReadOnlyList<HunkTriage> hunks = TriageHarness.Run(new TestFile("web/a.ts", body + other, other + body.Replace("a + b + c", "a - b + c", StringComparison.Ordinal))).Hunks;

        Assert.Contains(hunks, h => h is { Class: ChangeClass.BehaviourChange, Fold: FoldKind.Open, NewStart: { } from } && from == h.NewEnd);
        Assert.Contains(hunks, h => h is { Class: ChangeClass.Move, Fold: FoldKind.Mechanical });
    }

    [Fact]
    public void ALargeRewriteIsJudgedInBoundedWork()
    {
        // Every one of these can move, has comments above it, and is in a class or an import with thousands more.
        string functions = string.Concat(Enumerable.Range(0, 8_000).Select(i => $"// c\nfunction f{i}() {{ return g; }}\n"));
        string names = "import { " + string.Join(", ", Enumerable.Range(0, 20_000).Select(i => $"n{i}")) + " } from './a';\n";

        TriageHarness.Run(new TestFile("web/new.ts", null, functions), new TestFile("web/old.ts", functions, null));
        Assert.NotEmpty(TriageHarness.Run(new TestFile("web/names.ts", names, names.Replace("n0, n1,", "n1, n0,", StringComparison.Ordinal))).Hunks);
    }

    private static void Check(ChangeClass expected, bool folds, string before, string after)
    {
        HunkTriage hunk = TriageHarness.Single(Lines(before), Lines(after), "web/a.tsx");

        Assert.Equal((expected, folds ? FoldKind.Mechanical : FoldKind.Open), (hunk.Class, hunk.Fold));

        static string Lines(string text) => text.Replace('⏎', '\n') + "\n";
    }
}
