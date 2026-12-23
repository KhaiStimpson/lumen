# AGENTS.md

How to work in this repository. Read [README.md](README.md) first: it says what the product does and is the user
documentation.

## What this is

Sagaro Review (the code, solution and executable are still called Lumen) is a Windows-first desktop pull-request
review tool: an Avalonia app, plus a local review engine that the app starts as a separate process and talks to over
gRPC on a named pipe. The analysis is static and runs on the user's machine; there are no AI services.

## Projects

| Project | Role | References |
|---|---|---|
| `Lumen.Domain` | Review targets, pull requests, diffs, folds; the diff parser; ports | nothing |
| `Lumen.Contracts` | `review_engine.proto` and the pipe channel | packages only |
| `Lumen.Triage` | Fold pipeline seams, the mechanical file classifier | Domain |
| `Lumen.ParseWorker` | The process that runs tree-sitter (native code) on TypeScript and JSX, for `Lumen.Code` | packages only |
| `Lumen.Code` | Mechanical proofs, folds, link resolver, slicer, red flags, symbols | Domain, Triage, ParseWorker |
| `Lumen.GitHub` | REST and GraphQL client, `gh` token source | Domain |
| `Lumen.Repository` | git CLI: clones, fetch, diff, files read from git objects | Domain |
| `Lumen.Storage` | SQLite: visits, folds, reviewed marks, cache | Domain |
| `Lumen.Engine` | The engine process and its gRPC service: the composition root | all of the above |
| `Lumen.App` | The Avalonia desktop client | Contracts, Domain |

- References point inwards, towards Domain. Domain references nothing.
- The app never references the engine, Roslyn or any engine-side assembly. It builds `Lumen.Engine` for build order
  only (`ReferenceOutputAssembly="false"`) and copies it next to itself as `engine\`; everything else goes over gRPC.
- Tests live in `tests/<Project>.Tests`. `tests/Shared` is compiled into several test projects.

In the app, `ViewModels/` holds what is on screen and `Views/` draws it. `PullRequestViewModel` is one class in several
files, one per concern (`.Navigation.cs`, `.Comments.cs`, ...). `Services/IReviewSource.cs` is the app's only way to the
engine: `EngineReviewSource` when it runs, `FixtureReviewSource` for tests and captures.

## What not to break

People's machines keep a database, a cache and settings from earlier versions.

- Slice and fold ids, content fingerprints and cache keys are stored. `StoredIdentityTests` pins them: a changed value
  there loses reviewed marks.
- Raise `TriageRunner.ClassifierVersion` when a classifier's answer changes, or old answers keep coming from the cache.
- Schema migrations are only added, never edited.
- `Lumen.exe` and the engine keep accepting their arguments (`LaunchOptionsTests`, `EngineOptionsTests`).

## Build, test, format

```bash
dotnet build Lumen.slnx                 # must end with 0 warnings: warnings are errors
dotnet test Lumen.slnx                  # all six test projects
dotnet test tests/Lumen.Engine.Tests    # one project
dotnet format Lumen.slnx --verify-no-changes --no-restore   # what CI runs
pwsh ./scripts/gauge-check.ps1          # the Gauge check: kit drift, contrast, literal colours, tokens, old names
```

- The UI follows the Gauge design kit, vendored in `tools/gauge/kit/`. Colours, radii, fonts and motion come from the
  generated `Gauge.*` resources and `GaugeMotion` (`python tools/gauge/generate_tokens.py`); no literal colours, and
  no token the kit doesn't define. README.md "Gauge" says how to update the kit.

- `Lumen.App.Tests` drive the real app headless with Avalonia and take about five minutes; run the project you
  changed first, and the whole suite before you call the work done.
- Opt-in suites that touch the network or a local clone are listed in README.md under Tests.
- Settings are central: `Directory.Build.props` (framework, nullable, analyzers, warnings as errors),
  `Directory.Packages.props` (every package version, once; a `PackageReference` has no `Version`), `global.json`
  (the SDK), `.editorconfig` (style and analyzer severities), `.config/dotnet-tools.json` (the Sagaro Rules CLI).

## Code style

`.editorconfig` encodes these. A rule at `suggestion` there is one the code does not follow everywhere yet: follow
it in new and changed code anyway.

- File-scoped namespaces. Braces always. No `this.`.
- Explicit types, not `var` (only where it cannot be avoided, such as anonymous types). Target-typed `new()` is fine.
- Primary constructors for dependency injection. Records for DTOs. Collection expressions (`[]`, `[..items]`).
- Guard clauses and early returns rather than nesting.
- Names: types and members `PascalCase`; private fields `_camelCase`; constants and static readonly fields
  `PascalCase`; locals and parameters `camelCase`; interfaces `IName`.
- Async methods end in `Async` (async void event handlers excepted); a `CancellationToken` parameter comes last.
- One public type per file. A closed family of small records may share a file.
- Comments: name things well and comment only the why that the code cannot say. XML doc comments are not required.
  No commented-out code. A TODO names an issue: `// TODO(#14): ...`.
- Expected failures are gRPC status codes (`RpcException`), not a Result type. No try/catch for control flow.
- Logging uses source-generated `[LoggerMessage]` methods.
- Time comes from an injected `TimeProvider`. `DateTime.Now`, `DateTime.UtcNow`, `DateTimeOffset.Now`,
  `Thread.Sleep` and friends fail the build (Sagaro Rules, below).

## Sagaro Rules

The `Sagaro.Rules` analyzer runs the `Sagaro.Rules.Essentials` pack in every build, and warnings are errors. Test
folders and generated code are left out.

| Rule | Reports |
|---|---|
| SR5000 | Reading the system clock: inject a `TimeProvider` |
| SR5010 | `Thread.Sleep` |
| SR5011 | Blocking on a task: `.Result`, `.Wait()`, `.GetAwaiter().GetResult()` |
| SR5020 | `new HttpClient()` |
| SR5030 | `Console.Write` and `Console.WriteLine`, in `Lumen.App` only (`src/Lumen.App/.sagaro/rules/SR5030-on.yaml`) |

- Fix a finding rather than suppress it. Where the rule is wrong or the call is deliberate, suppress that line only and
  say why: `#pragma warning disable SR5011 // Never blocks: the task has completed successfully.`, then `restore`.
- The CLI is a local tool, pinned to the packages' version. Restore the solution first:

```bash
dotnet tool restore
dotnet sagaro-rules list Lumen.slnx     # every rule, and whether it runs
dotnet sagaro-rules check Lumen.slnx    # findings without a build; also lists those a #pragma suppresses
```

## Tests

- xUnit with its `Assert`. No assertion libraries.
- Test names are sentences in PascalCase that say the behaviour: `MigrationIsIdempotentAcrossReopens`. Not
  `Given_When_Then`, not `Method_State_Result`.
- Fixtures are synthetic: Contoso, acme and similar invented names, under `tests/fixtures/`. Never a real company,
  product, person or repository name in a fixture, a test or a recorded payload.
- The symbol tests resolve the fixtures' packages from the NuGet global packages folder and never restore. `tests/Lumen.FixturePackages`
  exists only to put those packages there: `dotnet restore Lumen.slnx` on a clean machine is enough. Keep its versions in step
  with the fixtures' project files.
- `tests/fixtures/` holds sample repositories and recorded payloads, read as data. They are not part of the
  solution, their project files stay as they are, and they are kept byte for byte (see `.gitattributes` and
  `.editorconfig`).

## Product rules

- **Never run MSBuild, `dotnet build` or a restore on a repository under review.** Roslyn compilations are built from
  the `.csproj` XML alone, because a pull request's build logic would execute on the reviewer's machine. Nothing in a
  pull request is checked out, built or run; files are read from git objects.
- Nothing in a pull request may choose a path or a program that the engine then uses.
- Pull-request text is parsed only through the gates that bound it: `CSharpSource` for C#, `TypeScriptSource` for
  TypeScript, TSX and JSX. Never call Roslyn's parser directly on it, and never run tree-sitter in the engine: some
  files make it hang, take gigabytes or abort, and only ending its process stops that.

## Screenshots

The app can render itself to PNGs and exit, which is how UI work is shown:

```bash
dotnet run --project src/Lumen.App -- --fixture tests/fixtures/contoso-shop-42 --capture <out> \
  --capture-script "dark,size:1280x1500,open,nocapture,slice"
```

- `--capture-script` steps are in `src/Lumen.App/DevCapture*.cs`. `scripts/fixture-repo.sh` turns the Razor Pages
  fixture into a throwaway git repository for `--local-repo`; `scripts/capture-code-area.sh` renders the code area's
  set.
- Proof screenshots go under `docs/screenshots/`, which git ignores. Only the README's images in
  `docs/screenshots/readme/` are committed.

## The repository is public

- No `docs/*.md` design notes, plans or mockups in the repository (design mockups live in the git-ignored
  `docs/design/`). User documentation lives in README.md.
- No private repository names, company names or people's names anywhere: code, tests, fixtures, commits, pull
  requests.

## Done means

- `dotnet build Lumen.slnx` with 0 warnings and 0 errors.
- `dotnet test Lumen.slnx` green.
- `dotnet format` clean, as CI runs it.
- `scripts/gauge-check.ps1` passes.
- UI changes come with screenshot proof (dark and light where it matters), rendered as above.
- README.md updated when what a user sees or does changes.

## Git

- Conventional Commits: `feat(inbox): ...`, `fix(engine): ...`, `refactor: ...`, `test: ...`, `build(standards): ...`,
  `ci: ...`, `docs: ...`, `chore: ...`.
- Branch from `main`; pull requests are squash merged. Rebase on `main` to catch up; don't merge `main` in.
- Changing a standard means editing this file and the config that enforces it (`.editorconfig`,
  `Directory.Build.props`, `.sagaro/rules/`, CI) in the same pull request.
