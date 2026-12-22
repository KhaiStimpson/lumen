using Lumen.Code.Flags;
using Lumen.Domain;
using Lumen.Triage.Tests.Support;

namespace Lumen.Triage.Tests.Flags;

/// <summary>The red flags of TypeScript and React, each with the near-misses that must stay quiet.</summary>
public sealed class TypeScriptFlagTests
{
    private const string Page = "src/pages/OrderPage.tsx";
    private const string PageTest = "src/pages/OrderPage.test.tsx";

    private static IReadOnlyList<RedFlag> Changed(string path, string? before, string? after)
    {
        PullRequestSnapshot snapshot = TestDiffs.Snapshot(TriageHarness.Diff(path, before, after));
        Dictionary<string, string> Text(string? text) => text is null ? [] : new() { [path] = text };
        return RedFlags.Detect(snapshot, new TriageSources(Text(before), Text(after)), new ReviewSettings());
    }

    private static string[] Added(string path, string code, FlagKind kind) =>
        [.. Changed(path, "export {};\n", "export {};\n" + code + "\n").Where(f => f.Kind == kind).Select(f => f.Message)];

    // Raw output

    [Theory]
    [InlineData("export const Note = (p: P) => <div dangerouslySetInnerHTML={{ __html: p.note }} />;")]
    [InlineData("export const Note = (p: P) => <div dangerouslySetInnerHTML={p.note} />;")]
    [InlineData("export const Note = (p: P) => <div dangerouslySetInnerHTML={{ __html: `<b>${p.note}</b>` }} />;")]
    [InlineData("export const Note = (p: P) => createElement('div', { dangerouslySetInnerHTML: { __html: p.note } });")]
    [InlineData("export const Note = (p: P) => createElement('div', { 'dangerouslySetInnerHTML': { __html: p.note } });")]
    [InlineData("export const Note = (p: P) => createElement('div', { dangerouslySetInnerHTML });")]
    public void MarkupWrittenAsItIsIsFlagged(string code) => Assert.Single(Added(Page, code, FlagKind.RawOutput));

    [Theory]
    [InlineData("export const Note = () => <div dangerouslySetInnerHTML={{ __html: '<b>Paid</b>' }} />;")]
    [InlineData("export const Note = () => <div dangerouslySetInnerHTML={{ __html: `<b>Paid</b>` }} />;")]
    [InlineData("type Props = { dangerouslySetInnerHTML?: { __html: string } };")]
    [InlineData("// dangerouslySetInnerHTML={{ __html: note }}")]
    [InlineData("export const Help = () => <p>dangerouslySetInnerHTML is off</p>;")]
    public void FixedMarkupAndMentionsOfItAreNot(string code) => Assert.Empty(Added(Page, code, FlagKind.RawOutput));

    [Fact]
    public void MarkupThatLosesItsSanitizerIsFlaggedOnTheLineThatChanged()
    {
        const string before = "export function Note({ note }: P) {\n  return (\n    <div\n      dangerouslySetInnerHTML={{\n        __html: clean(note),\n      }}\n    />\n  );\n}\n";
        RedFlag flag = Assert.Single(Changed(Page, before, before.Replace("clean(note)", "note", StringComparison.Ordinal)));
        Assert.Equal((FlagKind.RawOutput, DiffSide.Right, 5, "Note"), (flag.Kind, flag.Side, flag.Line, flag.Member));
    }

    [Fact]
    public void WhatWasThereAndOnlyMovedInItsFunctionIsNotNew()
    {
        const string before = """
            export function Note({ note }: P) {
              // @ts-ignore the types are behind
              load(note).catch(() => {});
              const x: any = note;
              try { save(x); } catch { }
              return <div dangerouslySetInnerHTML={{ __html: note }} />;
            }

            """;
        const string after = """
            export function Note({ note }: P) {
              if (note) {
                // @ts-ignore the types are behind
                load(note).catch(() => {});
                const x: any = note;
                try {
                  save(x);
                } catch {
                }
              }
              return (
                <section>
                  <div dangerouslySetInnerHTML={{__html: note}} />
                </section>
              );
            }

            """;
        Assert.Empty(Changed(Page, before, after));
    }

    [Fact]
    public void ASecondOneOfTheSameIsNew()
    {
        const string before = "export function A({ note }: P) {\n  return <p dangerouslySetInnerHTML={{ __html: note }} />;\n}\n";
        RedFlag flag = Assert.Single(Changed(Page, before, before + before.Replace("A(", "B(", StringComparison.Ordinal)));
        Assert.Equal((5, "B"), (flag.Line, flag.Member));
    }

    [Fact]
    public void ANoteInsideTheMarkupIsNoChangeToIt()
    {
        const string before = "export const A = () => (\n  <p\n    dangerouslySetInnerHTML={{\n      // Summary\n      __html: order.text,\n    }}\n  />\n);\n";
        Assert.Empty(Changed(Page, before, before.Replace("Summary", "The summary", StringComparison.Ordinal)));
    }

    // Type checking and lint rules

    [Theory]
    [InlineData("export const total = (rows: any) => rows.length;")]
    [InlineData("export const total = (rows: Row[]) => (rows as any).length;")]
    [InlineData("export const rows = new Map<string, any>();")]
    [InlineData("// @ts-ignore\nload(1);")]
    [InlineData("// @ts-expect-error the types are behind\nload(1);")]
    [InlineData("/* @ts-ignore */\nload(1);")]
    [InlineData("// @ts-nocheck")]
    [InlineData("export const A = () => <p>{/* @ts-ignore */}{load(1)}</p>;")]
    [InlineData("// eslint-disable-next-line react-hooks/exhaustive-deps\nload(1);")]
    [InlineData("/* eslint-disable */")]
    [InlineData("/* eslint no-console: \"off\" */")]
    [InlineData("load(1); // eslint-disable-line no-console")]
    [InlineData("// biome-ignore lint/suspicious/noExplicitAny: later\nload(1);")]
    public void ChecksTurnedOffAreFlagged(string code) => Assert.Single(Added(Page, code, FlagKind.WarningsSilenced));

    [Theory]
    [InlineData("export const total = (rows: unknown) => rows;")]
    [InlineData("export const any = 1; export const many = any;")]
    [InlineData("// any row will do, see @ts-ignore in the handbook")]
    [InlineData("export const help = '// @ts-ignore and any';")]
    [InlineData("// biome-ignore format: a table\nload(1);")]
    [InlineData("/* eslint-enable no-console */")]
    [InlineData("/* eslint no-console: \"error\" */")]
    public void NearMissesOfChecksAreNot(string code) => Assert.Empty(Added(Page, code, FlagKind.WarningsSilenced));

    [Fact]
    public void AnAnyThatWasOnAnEditedLineIsNotNewButOneMoreIs()
    {
        const string before = "export function total(rows: any) {\n  return rows.length;\n}\n";
        Assert.Empty(Changed(Page, before, before.Replace("rows: any", "rows: any, tax: number", StringComparison.Ordinal)));
        Assert.Single(Changed(Page, before, before.Replace("rows: any", "rows: any, tax: any", StringComparison.Ordinal)));
    }

    [Fact]
    public void AnyInATestIsNotFlagged() => Assert.Empty(Added(PageTest, "const row = {} as any;", FlagKind.WarningsSilenced));

    [Theory]
    [InlineData("eslint.config.js", "    'no-console': 'off',", true)]
    [InlineData(".eslintrc.json", "    \"no-console\": [\"off\"],", true)]
    [InlineData(".eslintrc.json", "    \"no-console\": 0,", true)]
    [InlineData("eslint.config.js", "    max: 0,", false)]
    [InlineData("biome.json", "    \"noExplicitAny\": \"off\",", true)]
    [InlineData("eslint.config.js", "    'no-console': 'error',", false)]
    [InlineData("src/lights.json", "    \"lamp\": \"off\",", false)]
    public void ARuleTurnedOffInALintConfigIsFlagged(string path, string line, bool flagged) =>
        Assert.Equal(flagged, Added(path, line, FlagKind.WarningsSilenced).Length == 1);

    [Fact]
    public void ARuleTurnedOffNextToOneThatWasIsNew()
    {
        const string before = "{ 'a/x': 'off', 'a/y': 'warn' }\n";
        Assert.Single(Changed("eslint.config.js", before, before.Replace("warn", "off", StringComparison.Ordinal)));
        Assert.Empty(Changed("eslint.config.js", before, before.Replace("warn", "error", StringComparison.Ordinal)));
    }

    [Fact]
    public void ADirectiveCopiedToANewLineIsNew()
    {
        const string before = "// @ts-ignore\nload(1);\nstart();\n";
        RedFlag flag = Assert.Single(Changed(Page, before, "// @ts-ignore\nload(2);\nstart();\n// @ts-ignore\nload(1);\n"));
        Assert.Equal(4, flag.Line);
    }

    [Fact]
    public void AWiderDirectiveIsNew()
    {
        const string before = "// eslint-disable-next-line no-console\nload(1);\n";
        Assert.Single(Changed(Page, before, before.Replace("-next-line no-console", "", StringComparison.Ordinal)));
        Assert.Empty(Changed(Page, before, before.Replace("load(1)", "load(2)", StringComparison.Ordinal)));
    }

    [Fact]
    public void OneMoreAnyFarIntoALongLineIsNew()
    {
        string before = $"export type T = ['{new string('a', 1200)}', any];\n";
        Assert.Single(Changed(Page, before, before.Replace("any]", "any, any]", StringComparison.Ordinal)));
    }

    [Fact]
    public void CodeTakenOutOfACommentIsNewAtTheChangeAboveIt()
    {
        const string before = "start();\n/*\nconst row: any = read();\n*/\nstop();\n";
        RedFlag flag = Assert.Single(Changed(Page, before, before.Replace("/*\n", "", StringComparison.Ordinal).Replace("*/\n", "", StringComparison.Ordinal)));
        Assert.Equal((DiffSide.Left, 2), (flag.Side, flag.Line));
    }

    [Fact]
    public void AnAnyAddedAboveAnEditedOneIsTheNewOne()
    {
        RedFlag flag = Assert.Single(Changed(Page, "const old: any = load();\n", "const added: any = read();\nconst old: any = reload();\n"));
        Assert.Equal(1, flag.Line);
    }

    [Fact]
    public void ARuleWhoseCommentMarksAreTakenAwayIsNew() =>
        Assert.Single(Changed("eslint.config.js", "// 'no-alert': 'off',\n", "'no-alert': 'off',\n"));

    // Swallowed errors

    [Fact]
    public void HandlingOneErrorDoesNotHideDroppingAnother()
    {
        RedFlag flag = Assert.Single(Changed(Page, "load().catch(report);\nsave().catch(() => {});\n", "load().catch(() => {});\nsave().catch(report);\n"));
        Assert.Equal(1, flag.Line);
    }

    [Fact]
    public void EditingWhatADroppedErrorIsAboutIsNotNew()
    {
        const string before = "try { load(1); } catch { }\nsave(1).catch(() => {});\n";
        Assert.Empty(Changed(Page, before, before.Replace("(1)", "(2)", StringComparison.Ordinal)));
        Assert.Single(Changed(Page, before, before.Replace("(1)", "(2)", StringComparison.Ordinal) + "send().catch(() => {});\n"));
    }

    [Theory]
    [InlineData("try { save(); } catch { }")]
    [InlineData("try { save(); } catch (e) { /* later */ }")]
    [InlineData("export const f = () => { try { return load(); } catch (e) { return null; } };")]
    [InlineData("export const f = () => { try { return load(); } catch { return []; } };")]
    [InlineData("save().catch(() => {});")]
    [InlineData("save().catch(() => undefined);")]
    [InlineData("save()?.catch(function () { });")]
    [InlineData("save().then(show, () => {});")]
    [InlineData("save().catch(noop);")]
    [InlineData("save().catch((() => {}));")]
    [InlineData("save().catch(() => ``);")]
    [InlineData("try { save(); } catch { {} }")]
    [InlineData("save().catch(_.noop);")]
    public void DroppedErrorsAreFlagged(string code) => Assert.Single(Added(Page, code, FlagKind.SwallowedErrors));

    [Theory]
    [InlineData("try { save(); } catch (e) { console.error(e); }")]
    [InlineData("try { save(); } catch { setFailed(true); }")]
    [InlineData("try { save(); } catch (e) { throw new Error('No', { cause: e }); }")]
    [InlineData("export const f = () => { try { return load(); } catch (e) { return { error: e }; } };")]
    [InlineData("export const f = () => { try { return load(); } catch { return 'Could not load'; } };")]
    [InlineData("export const f = () => { try { return load(); } catch { return <Failed />; } };")]
    [InlineData("let ok = true; try { save(); } catch { ok = false; }")]
    [InlineData("save().catch(report);")]
    [InlineData("export const f = () => { try { return load(); } catch { return 503; } };")]
    [InlineData("save().catch(() => setFailed(true));")]
    [InlineData("save().then(() => {});")]
    [InlineData("save().finally(() => {});")]
    public void HandledErrorsAreNot(string code) => Assert.Empty(Added(Page, code, FlagKind.SwallowedErrors));

    [Fact]
    public void ACatchThatLosesItsHandlingIsFlaggedOnTheRemovedLine()
    {
        const string before = "export function send() {\n  try {\n    save();\n  } catch (e) {\n    report(e);\n  }\n}\n";
        RedFlag flag = Assert.Single(Changed(Page, before, before.Replace("    report(e);\n", "", StringComparison.Ordinal)));
        Assert.Equal((FlagKind.SwallowedErrors, DiffSide.Left, 5, "send"), (flag.Kind, flag.Side, flag.Line, flag.Member));
        Assert.Equal("report(e);", flag.NormalisedLine);
    }

    [Fact]
    public void ADroppedErrorNextToAChangeIsNotNew()
    {
        const string before = "export function send() {\n  try {\n    save();\n  } catch { }\n  done();\n}\n";
        Assert.Empty(Changed(Page, before, before.Replace("done()", "done(1)", StringComparison.Ordinal)));
    }

    // Weakened tests

    [Theory]
    [InlineData("it.only('saves', () => {});", "Only this runs: `it.only`.")]
    [InlineData("describe.only('orders', () => {});", "Only this runs: `describe.only`.")]
    [InlineData("fit('saves', () => {});", "Only this runs: `fit`.")]
    [InlineData("it.only.each([1, 2])('saves %i', () => {});", "Only this runs: `it.only`.")]
    [InlineData("test.skip('saves', () => {});", "Test skipped: `test.skip`.")]
    [InlineData("test.describe.skip('orders', () => {});", "Test skipped: `describe.skip`.")]
    [InlineData("runner.it.only('saves', () => {});", "Only this runs: `it.only`.")]
    [InlineData("it('saves', { 'skip': true }, () => {});", "Test skipped: `it { 'skip': true }`.")]
    [InlineData("it.skipIf(slow)('saves', () => {});", "Test skipped: `it.skipIf`.")]
    [InlineData("xit('saves', () => {});", "Test skipped: `xit`.")]
    [InlineData("runner.xit('saves', () => {});", "Test skipped: `xit`.")]
    [InlineData("it.skip.each`a\n${1}`('saves', () => {});", "Test skipped: `it.skip`.")]
    [InlineData("it('saves', { skip: true }, () => {});", "Test skipped: `it { skip: true }`.")]
    public void SkippedAndFocusedTestsAreFlagged(string code, string message) => Assert.Equal([message], Added(PageTest, code, FlagKind.WeakenedTests));

    [Theory]
    [InlineData("it('saves', () => {});")]
    [InlineData("it.each([1])('saves %i', () => {});")]
    [InlineData("it('saves', { skip: false }, () => {});")]
    [InlineData("test.skip(false, 'unsupported');")]
    [InlineData("chart.fit('width');")]
    [InlineData("it('runs', () => { rows.skip(2); chart.only('x'); });")]
    [InlineData("// it.only('saves', () => {});")]
    [InlineData("it('explains it.only', () => {});")]
    public void OrdinaryTestsAreNot(string code) => Assert.Empty(Added(PageTest, code, FlagKind.WeakenedTests));

    [Fact]
    public void SkipOutsideTestsIsNotFlagged() => Assert.Empty(Added(Page, "test.skip('x', () => {});", FlagKind.WeakenedTests));

    [Fact]
    public void EditingASkippedTestIsNotSkippingIt()
    {
        const string before = "it.skip('saves', () => {\n  expect(1).toBe(1);\n});\n";
        Assert.Empty(Changed(PageTest, before, before.Replace("toBe(1)", "toBe(2)", StringComparison.Ordinal)));
    }

    [Fact]
    public void ASkipIsShownWhereItWasTurnedOn()
    {
        const string before = "it(\n  'loads',\n  {\n    skip: false,\n  },\n  check,\n);\nit.skipIf(\n  false,\n)('saves', check);\n";
        string after = before.Replace("'loads'", "'loads all'", StringComparison.Ordinal).Replace("false", "true", StringComparison.Ordinal);
        Assert.Equal([4, 9], Changed(PageTest, before, after).Select(f => f.Line));
    }

    // Secrets

    [Theory]
    [InlineData("VITE_STRIPE_SECRET", true)]
    [InlineData("VITE_CLIENT_SECRET", true)]
    [InlineData("VITE_DB_PASSWORD", true)]
    [InlineData("VITE_API_KEY", true)]
    [InlineData("VITE_OPENAI_API_KEY", true)]
    [InlineData("VITE_GITHUB_TOKEN", true)]
    [InlineData("VITE_SUPABASE_SERVICE_ROLE_KEY", true)]
    [InlineData("VITE_FIREBASE_PRIVATE_KEY", true)]
    [InlineData("VITE_API_URL", false)]
    [InlineData("VITE_FIREBASE_API_KEY", false)]
    [InlineData("VITE_SUPABASE_ANON_KEY", false)]
    [InlineData("VITE_STRIPE_PUBLISHABLE_KEY", false)]
    [InlineData("VITE_PASSWORD_RESET_URL", false)]
    [InlineData("VITE_ENABLE_PASSWORD_LOGIN", false)]
    [InlineData("VITE_TOKENIZER", false)]
    [InlineData("API_SECRET", false)]
    public void AViteVariableNamedLikeASecretIsFlagged(string name, bool flagged)
    {
        int expected = flagged ? 1 : 0;
        Assert.Equal(expected, Added(Page, $"export const x = import.meta.env.{name};", FlagKind.SecretExposed).Length);
        Assert.Equal(expected, Added(Page, $"export const x = import.meta.env['{name}'];", FlagKind.SecretExposed).Length);
        Assert.Equal(expected, Added(Page, $"const {{ {name} }} = import.meta.env;", FlagKind.SecretExposed).Length);
        Assert.Equal(expected, Added("web/.env.production", $"{name}=abc", FlagKind.SecretExposed).Length);
        Assert.Equal(expected, Added(".github/workflows/web.yml", $"          {name}: ${{{{ secrets.X }}}}", FlagKind.SecretExposed).Length);
    }

    [Fact]
    public void ASecretsValueIsNeitherShownNorKept()
    {
        RedFlag flag = Assert.Single(Changed(".env", "VITE_API_URL=/api\n", "VITE_API_URL=/api\nVITE_API_SECRET=hunter2\n"));
        Assert.DoesNotContain("hunter2", flag.ToString(), StringComparison.Ordinal);
        Assert.Empty(Changed(".env", "VITE_API_SECRET=hunter2\n", "VITE_API_SECRET=hunter3\n"));
        Assert.Empty(Changed(".env", "A=1\n", "A=1\n# VITE_API_SECRET=\n"));
    }

    [Fact]
    public void OnlyTheVariablesNameIsKept()
    {
        RedFlag code = Assert.Single(Changed(Page, "export {};\n", "export {};\nconst key = import.meta.env.VITE_API_SECRET ?? 'hunter2';\n"));
        Assert.Equal("VITE_API_SECRET", code.NormalisedLine);
        Assert.Empty(Changed(".env", "A=1\n", "A=1\nVITE_API_URL=VITE_HUNTER_SECRET\n"));
        Assert.Empty(Changed(".env", "A=1\n", "A=1\nTITLE=\"See VITE_HUNTER_SECRET: hunter2\"\n"));
        RedFlag named = Assert.Single(Changed(Page, "class A {\n}\n", "class A {\n  [import.meta.env.VITE_API_SECRET ?? 'hunter2']() {}\n}\n"));
        Assert.DoesNotContain("hunter2", named.ToString(), StringComparison.Ordinal);
        Assert.Single(Changed(".env", "TITLE='VITE_API_SECRET'\n", "VITE_API_SECRET=hunter2\n"));
        Assert.Empty(Added(Page, "export const help = 'VITE_API_SECRET';", FlagKind.SecretExposed));
    }

    [Theory]
    [InlineData("ARG VITE_API_SECRET")]
    [InlineData("ENV VITE_API_SECRET hunter2")]
    [InlineData("RUN VITE_API_SECRET=hunter2 npm run build")]
    public void ADockerfileThatSetsOneIsFlagged(string line) => Assert.Single(Added("web/Dockerfile", line, FlagKind.SecretExposed));

    // Files

    [Theory]
    [InlineData("src/a.ts")]
    [InlineData("src/a.mts")]
    [InlineData("src/a.tsx")]
    [InlineData("src/a.jsx")]
    public void EveryKindOfFileIsRead(string path) => Assert.Single(Added(path, "save().catch(() => {});", FlagKind.SwallowedErrors));

    [Fact]
    public void ANewFileIsAllNewAndADeletedOneHasNone()
    {
        const string code = "export const f = (x: any) => x;\n";
        Assert.Single(Changed(Page, null, code));
        Assert.Empty(Changed(Page, code, null));
    }

    [Fact]
    public void AFileWithASyntaxErrorIsStillRead() => Assert.Single(Added(Page, "save().catch(() => {});\nconst = ;", FlagKind.SwallowedErrors));

    // Each took minutes when the patterns were given all of it.
    [Fact]
    public void LongCommentsAndNamesAreReadInBoundedTime()
    {
        Assert.Empty(Changed("src/a.ts", null, "/* eslint x:" + new string(' ', 400_000) + "y */\n"));
        Assert.Empty(Changed(".env", null, "VITE_" + string.Concat(Enumerable.Repeat("A_", 200_000)) + "=1\n"));
        Assert.Empty(Changed(".eslintrc.json", null, new string('a', 400_000) + "\n"));
    }

    [Fact]
    public void ALineFullOfThemIsOneFlagReadInBoundedTime()
    {
        string code = "export type T = [" + string.Concat(Enumerable.Repeat("any,", 60_000)) + "];";
        Assert.Single(Added("src/a.ts", code, FlagKind.WarningsSilenced));
    }
}
