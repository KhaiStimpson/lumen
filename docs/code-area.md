# Code area: Visual Studio-style reading and navigation

Status: in progress on branch `code-area` (December 2026). This is the spec every part of the work reads first.

## Goal

The centre pane shows diffs well but is not a code editor: no zoom, no word-level diff, no hover, no go to
definition, no references, and only changed files can be opened. The goal is a read-only code area that feels like
Visual Studio: load symbols for the checkout, Ctrl+click into things, find references, zoom, and the review-specific
extras a reviewer needs (is this definition part of the change, who else calls this changed method).

## Rules that apply to every part

- **No AI dependencies.** Everything is deterministic static analysis (see `docs/overhaul.md`).
- **Never run code from the repository under review.** No MSBuild evaluation, no `dotnet restore`, no design-time
  build, no language servers that do these. Project files are read as XML only.
- **Read-only on the reviewed clone.** Nothing is written into the checkout.
- **The app and the engine stay separate processes.** `Lumen.App` references `Lumen.Contracts` and `Lumen.Domain`
  only; analysis lives in `Lumen.Roslyn` and is served by `Lumen.Engine` over gRPC
  (`src/Lumen.Contracts/Protos/review_engine.proto`).
- **Best effort, never blocking.** Symbols load after the diff is readable. A file, project or symbol that cannot
  be resolved degrades to today's behaviour with a quiet, written reason. Slow steps report progress in the app's
  status line the way slicing does (the user cannot share logs from work, so the app must say where time goes).
- **Positions.** A code position is `(path, side, line, column)`: `side` is head or base, `line` is 1-based,
  `column` is a 0-based UTF-16 offset into that line of the file's own text. A tab is one column.
- **UI follows the Gauge design system** (use the `gauge-ui` skill): tokens from `Theme/Tokens.axaml`, light and
  dark, WCAG 2.2 AA, colour never the only signal, motion through `IMotionService`, every action has a key.
- **Keys follow Visual Studio** where VS has one: F12, Ctrl+click, Alt+F12, Shift+F12, Ctrl+F12, Ctrl+T, Ctrl+G,
  Alt+Left / Alt+Right, Ctrl+wheel and Ctrl+plus / minus / 0. Existing single-letter review keys keep working.
- **Build hygiene.** `TreatWarningsAsErrors` is on. `dotnet build Lumen.slnx` and the test projects must be green
  before a part is reported done. Tests live beside the existing ones (xunit v3; app tests are Avalonia headless).
  `core.autocrlf=true` on this machine: keep `.gitattributes` in mind for test sources with raw strings.
- **Proof.** Every user-visible feature gets a `--capture-script` step in `src/Lumen.App/DevCapture.cs` so a PNG
  of it can be rendered without a human (`docs/screenshots/code-area/`), and a test.

## What the feasibility test showed

Roslyn compilations built from `.csproj` XML alone (no MSBuild, no restore) on a 411-file, 10-project Razor Pages
repository resolved 98.4% of the names that match a repository type or member (87.3% to source, 11.1% to framework
or package metadata), with one file's symbols bound in 6 ms at the median. Getting there needed all of:

1. transitive project references (MSBuild's default);
2. `<Using Include="…" />` items from the project file and every `Directory.Build.props` above it, plus the SDK's
   implicit usings (`Microsoft.NET.Sdk` and `Microsoft.NET.Sdk.Web` differ);
3. framework reference assemblies from `dotnet/packs/Microsoft.NETCore.App.Ref` and
   `Microsoft.AspNetCore.App.Ref` for the project's target framework;
4. package assemblies found in the user's NuGet cache from `PackageReference` (and `Directory.Packages.props`)
   versions, walking each package's `.nuspec` dependencies, never downloading anything;
5. a framework assembly winning over a package assembly of the same name.

Without (4) only 72.6% resolved to source, so packages matter but their absence must not break anything.

## Parts

### 1. Reading comfort (app only)

Zoom (Ctrl+wheel, Ctrl+plus / minus / 0), remembered in `app.json`, applied to the diff, gutter, split view and
snippets. Word-level highlights inside changed lines of a replaced run. Tabs rendered as real tab stops (today each
tab becomes one space, `DiffDocument.AppendCode`), keeping the column rule above. Word wrap toggle. Go to line
(Ctrl+G). Find with match case, whole word and regex, pre-filled from the selection. Highlight other occurrences of
the selected word. In full-file view: code folding and a sticky header naming the enclosing type and member.

#### Part 1 as built

| Feature | Key | Where |
|---|---|---|
| Zoom, 50%–300% on Visual Studio-like stops (50 60 70 80 90 100 110 125 150 175 200 250 300), remembered in `app.json` (`CodeZoom`), shown for a moment when it changes, settable and resettable in Settings › Appearance | `Ctrl+wheel`, `Ctrl+plus` / `Ctrl+minus` / `Ctrl+0` | `Diff/CodeAreaSettings.cs` publishes `CodeFontSize` and `CodeSnippetFontSize` as application resources; the diff, both split sides, the gutter, the ruler's map, the sticky header and `CodeSnippet` follow them. Cards keep the UI type size. |
| Word-level diff: removed and added lines of a replaced run paired as `Split()` pairs them; changed words get a stronger background and a sign-coloured underline; a pair under 40% unchanged is left whole; whitespace marks only when it is the whole change | none needed (always on) | `Diff/WordDiff.cs`, `DiffDocument.WordChangesAt`, `Diff/WordDiffRenderer.cs`; tokens `Diff.Added.Word` / `Diff.Removed.Word` |
| Tabs drawn to tab stops (width 2/4/8 in Settings, default 4); the document keeps the tab, so a tab is one column for find and positions | Settings | `DiffDocument.Build` no longer replaces tabs |
| Word wrap | `Ctrl+E`, `W`; toolbar **Wrap** | Unified view only. **Split view keeps rows unwrapped** so each removed line stays beside its replacement and the cards' spacers line up; the toggle keeps its state and its tooltip says so. |
| Go to line, head side by default; `b120` / `-120` or the Base toggle for the base side; a line outside the hunks opens the full file first; the line is lit and the caret put on it | `Ctrl+G` | `ViewModels/PullRequestViewModel.Reading.cs`, `DiffEditor.GoToDocumentLineAsync` |
| Find: match case, whole word, regular expressions (invalid pattern written out under the box), pre-filled from the selection | `Ctrl+F`, `Alt+C` / `Alt+W` / `Alt+E`, `F3` / `Shift+F3` | `Diff/TextSearch.cs` |
| Occurrences of the selected word, or of the word at the caret after 250 ms: outlined neutral boxes (not find's amber) and ticks on the ruler | `Ctrl+Shift+Down` / `Ctrl+Shift+Up` | `Diff/OccurrenceHighlighter.cs` |
| Full file: outlining (chevrons, "⋯ N lines") and a sticky header naming the enclosing type and member, each name a button back to it | `Ctrl+M`, `M` / `L` / `O` | `Diff/Outline/` |

Outlining is called *collapse / expand* in the UI and drawn as chevrons; the mechanical-change badges keep the word
*fold* and stay review cards. Outlining only runs in the unified full-file view (split sides must stay paired); the
sticky header also shows on the split view's head side.

Structure comes through `ICodeStructureProvider` (`Diff/Outline/CodeStructure.cs`): fold ranges and enclosing scopes
for a path, side and text. `BraceStructureProvider` reads braces (outside strings and comments), `#region`, comment
runs, `using`/`import` runs and Razor markup by indentation for C#, JS/TS, CSS/SCSS and Razor. Part 2's outline plugs
in by setting `DiffEditor.StructureProvider`. For part 3, `DiffEditor.DocumentPositionAt(point)`, `CaretPosition`,
`ToFilePosition` and `ToDocumentPosition` map between the pointer, the editor and `(side, line, column)`.

Screenshots: `docs/screenshots/code-area/`. The tab screenshot uses a synthetic tab-indented sample (`tabsample`
capture step) because none of the fixtures is indented with tabs; the recorded fixture's full-file view shows blank
lines outside the hunks because the recording only has the diff.

### 2. Symbol service (engine)

A per-session code workspace in `Lumen.Roslyn` built as the feasibility test describes (Roslyn `AdhocWorkspace`,
one project per `.csproj`, lazy compilations, old-style .NET Framework project files handled or skipped with a
reason). It owns the gRPC contract the app uses:

- **File semantics** for a path and side: semantic classification spans, navigable spans, an outline, fold ranges.
- **Definition**, **hover** (signature, doc comment, containing type), **references** (cancellable, with progress),
  **implementations**, **callers**, **symbol search** by name.
- **Member lenses**: for a file's changed members, how many references there are and how many are outside the change.
- Every location says whether it is in this change (and which lines of it are changed), so the app can land on a diff.
- Resolution rates are added to the anonymized slicing report, so numbers can come back from a work repository.

### 3. Navigation (app)

Ctrl+hover underline, Ctrl+click and F12 go to definition. Any file at head opens in the centre, with a banner when
it is not part of the change. Back and forward history. Peek definition (Alt+F12) as an inline card. Hover card with
signature and documentation. A definition changed in this change opens on its diff and says so. Semantic colours
replace TextMate where the engine provides them.

### 4. References and structure (app)

Find all references (Shift+F12) in a results panel grouped by file, each marked in or outside the change. Go to
implementation (Ctrl+F12). Callers. Go to symbol (Ctrl+T) in the command palette. File outline. A lens line above
each changed member: "N references, M outside this change".

### 5. Razor, scripts and styles (engine, shown through parts 3 and 4)

The slicer's links become navigable spans: partials, tag helpers, view components, `asp-page`, page handlers,
script and stylesheet tags, `?handler=` AJAX URLs, `#id` selectors, `@model`, `@inject`. C# inside `.cshtml`
(`@Model.X`, `@code`, expressions) resolves through generated C# with source maps where that can be done without
breaking the rules above. Scripts get in-file and import navigation.

### 6. Base side and polish

Removed lines navigate against a base-side workspace built on demand. C# highlighting comes from semantic
classification on both sides.

## Order of work

1. Parts 1 and 2 in parallel.
2. Part 3 (app), with parts 5 and 6 (engine) in parallel.
3. Part 4.
4. Proof: screenshots of every feature, README and this document updated, pull request.
