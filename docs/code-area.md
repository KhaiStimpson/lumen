# Code area: Visual Studio-style reading and navigation

Status: all six parts built on branch `code-area` (December 2026); proof (screenshots, pull request) is the last step.
This is the spec every part of the work reads first.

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
  of it can be rendered without a human (into `docs/screenshots/code-area/`, which git ignores), and a test.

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

Screenshots: `docs/screenshots/code-area/` (local only, ignored by git). The tab screenshot uses a synthetic tab-indented sample (`tabsample`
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

#### Part 3 as built

| Feature | Key | Where |
|---|---|---|
| Symbols for the shown file, head and base (the base side is built on the first request since part 6; when it can't be, it answers `SIDE_NOT_AVAILABLE` and removed rows keep TextMate), cached per file and side, fetched beside the diff and cancelled when the file changes; the status line shows the `symbols` progress stage, `SymbolsReady` (notes and skipped projects in its tooltip) and why the shown file has none | none | `ViewModels/PullRequestViewModel.Symbols.cs` |
| Semantic colours: READY classifications repaint their rows (removed rows from the base side, the rest from head); rows or files without them keep TextMate; arriving colours only recolour (no re-layout). Tokens `Code.Syntax.*` are Visual Studio's palettes, each adjusted until 4.5:1 on the pane, added, removed, focus and word-mark backgrounds | none | `Diff/Symbols/SemanticColorizer.cs`, `Diff/Symbols/CodeSymbols.cs`, `Theme/Tokens.axaml` |
| Go to definition: Ctrl over a navigable name draws it as an accent underlined link with the hand cursor; Ctrl+click or F12 at the caret goes there. Several definitions open a picker; a framework or package symbol says which assembly it is in; `NAVIGATION_KIND_LINK` spans ask `GetDefinition` too (part 4: it lists every target, so a view component's class and view open the picker), fall back to the span's own target, and show their `reason` as the note | `F12`, `Ctrl+click` | `Diff/DiffEditor.Symbols.cs`, `ViewModels/PullRequestViewModel.Navigation.cs` |
| Where it opens: a file in the change is selected the normal way (slice and reading order follow; the full file opens when the line is outside the hunks) with a quiet note when `on_changed_line`; anything else opens as a read-only source view (one line-number column, no comment affordances) where zoom, find, go to line, wrap, occurrences, collapse, the sticky header, symbols and navigation all work: at head with a "Not part of this change" banner, or, for a base-side location, from the merge-base's text with the pill "Base · not part of this change" and the banner "The base side · read-only, as the file was at the merge-base, before this change". The name gets the caret and its line is lit while it springs into view | none | same, `Views/PullRequestView.Navigation.cs` |
| Back and forward over jumps (definitions, peek's Open, go to line, another file), restoring the exact scroll, caret and full-file choice; toolbar arrows name the destination | `Alt+Left` / `Alt+Right`, mouse back / forward | `ViewModels/NavigationHistory.cs` |
| Peek definition: an inline card under the line (hosted like review cards, unified and split) with a small read-only editor, real line numbers, semantic colours and the change marked; header names the symbol, `path:line` and "Changed in this change" | `Alt+F12`; `Enter` opens, `Esc` closes | `Views/PeekCardView.axaml` |
| Quick info after the pointer rests 450 ms on a name: signature in the code's colours (the engine's classified `signature_parts` since part 4; the word-based guess only when a reply has none), a markup link's reason and the first lines of its target, kind, summary, parameters, returns, remarks, containing type and namespace or assembly, and whether this change declares it. Not hit-testable, so it never covers the gutter's "+" or a card's buttons; goes on scroll, `Esc` or the pointer leaving | `Ctrl+K`, `Ctrl+I` (Ctrl+K opens the palette, Ctrl+I then turns it into quick info) | `Views/HoverCardView.axaml` |
| Structure from the engine: outline names and spans, folds for regions, comments and usings; brace reader otherwise | `Ctrl+M`, … | `Diff/Symbols/SymbolStructureProvider.cs` (the editor's default `StructureProvider`) |
| Code menu: Go to definition, Peek definition, Quick info, Copy, Go to line, then part 4's commands (Find all references, Go to implementation, Find callers, Go to base) under a rule | right-click, `Shift+F10`, `Menu` | `CodeMenuExtensions` |

The hover card, code menu and picker are drawn in the window (a canvas over the code), not as popups, so they never
outlive the view and they show in captures. Capture mode now starts from default preferences in a throwaway
`app.json` under `%TEMP%\lumen-capture\…`, so screenshots never change the user's settings (part 4: the run deletes
its folder when the app exits, and sweeps folders older than an hour that a killed run left behind).

**For part 4** (see the note at the top of `ViewModels/PullRequestViewModel.Navigation.cs`):
`PullRequestViewModel.NavigateToAsync(SymbolLocation, note)` is the one way to go somewhere (history, changed file or
source view, full file when needed, changed-line note, reveal); `CurrentSymbolRequest(preferPointer)` and
`SymbolRequestAt(path, FilePosition)` give the `SymbolAtRequest` for the caret, the last pointer position or any
position; `CodeMenuExtensions.Add(new CodeMenuExtension(title, shortcut, run))` adds Find all references / Go to
implementation / Callers to the code menu; `MainWindow.OnNavigationKeyAsync` is where their keys go;
`GetFileSymbolsAsync(path, side, ct)` is the cached per-file answer (its outline is the file outline's source).

Screenshots (real engine on `scripts/fixture-repo.sh`, dark and light at 1280): `semantic-colours`,
`semantic-colours-diff`, `go-to-definition` (the Ctrl link), `definition-changed-in-change`,
`source-view-not-in-change`, `definition-picker`, `back-forward`, `peek-definition`, `peek-definition-split`, `hover`,
`context-menu`, `symbols-loading`. Capture steps are in `src/Lumen.App/DevCaptureNavigation.cs`.

### 4. References and structure (app)

Find all references (Shift+F12) in a results panel grouped by file, each marked in or outside the change. Go to
implementation (Ctrl+F12). Callers. Go to symbol (Ctrl+T) in the command palette. File outline. A lens line above
each changed member: "N references, M outside this change".

#### Part 4 as built

| Feature | Key | Where |
|---|---|---|
| Find all references: a results panel docked under the code (Visual Studio's Find All References window), resizable by its splitter, at most two thirds of the code area, its height kept while closed. Header: the heading, the symbol's signature, "N references, M outside this change" (definitions aren't counted). Results grouped by file: definitions' files first, then changed files, then the rest; each file says "in this change" / "outside this change" in a pill, not only a colour. Each row: line number, the line with the name bold on a tint, the member around it (or the markup link's reason) and the kind in words (definition, reference, call, implementation, override, derived type, base, renders, posts to / calls / links to, model of, used as tag helper, selects, loads, used in markup). Filter all / in this change / outside, each with its count. It streams while the engine searches ("Searching… searched X of Y files", a Cancel that keeps what was found, a line saying the list is provisional); the final list replaces the streamed one. A new search replaces the old one and cancels it | `Shift+F12`; in the panel arrows, `PageUp` / `PageDown`, `Home` / `End`, `Enter`; `Esc` closes | `ViewModels/ReferencesViewModel.cs`, `ViewModels/PullRequestViewModel.References.cs`, `Views/ReferencesView.axaml`, `Views/PullRequestView.References.cs` |
| Opening a result: `NavigateToAsync` with a note saying what it is ("Reference of Order in OrderRepository.GetByIdAsync(int, CancellationToken).", or the markup reason); the panel stays open and keeps the keyboard. F8 / Shift+F8 step to the next / previous result from anywhere, wrapping. Each result opened adds one place to back / forward; opening the one you are on again adds none | `F8`, `Shift+F8` | same |
| Go to implementation, callers, bases: the search runs to the end; one answer goes straight there (a framework base says which assembly it is in), several open the same panel headed Implementations / Callers / Bases, none says so | `Ctrl+F12`; `Ctrl+K`, `Ctrl+T` (Visual Studio's call hierarchy chord); `Alt+Home` (Visual Studio's go to base) | same; keys in `Views/MainWindow.References.cs` |
| All four in the code menu under a rule, with their keys, and in the command palette | right-click, `Shift+F10`, `Menu` | `CodeMenuExtensions` |
| Go to symbol: the command palette's `@` mode (Ctrl+T types the `@`), debounced 150 ms and cancelled as the query changes; each result shows its kind, name, container and `path:line`, with "changed in this change" / "in a changed file" as a pill; `Enter` goes there with history. The palette's hint says how to switch between files, actions (`>`), pull requests (`#`) and symbols (`@`); a second line says "Searching…", "No symbols match" or the engine's reason | `Ctrl+T` | `ViewModels/CommandPaletteViewModel.cs`, `PullRequestViewModel.SearchSymbolsAsync` |
| File outline: Visual Studio's navigation bar, as a drop-down from a button at the start of the file header's option row (and in the source view's header). The button names where the reader is ("InvoiceService › GetInvoicesForPeriodAsync": the caret when it is on screen, else the top line, following the scroll); the list shows every type and member from `FileSymbols.outline` indented by depth, with its kind, "changed" and "you are here" written out; typing filters (a substring of the name or signature, or its capitals: `GIFP`); arrows and `Enter` go. Views (sections, code blocks, forms), scripts (functions, classes, namespaces) and stylesheets (rules, at-rules, mixins) have outlines too | `Ctrl+F2` (Visual Studio's "move to navigation bar"); `Esc` closes | `ViewModels/PullRequestViewModel.Outline.cs`, `Views/OutlineView.axaml` |
| Member lenses: a quiet line above each changed C# type or member in a changed file's diff, lined up with its code: "N references, M outside this change" ("0 references" when there are none, in the same quiet tone). A member whose declaration the diff doesn't show gets its lens above the first of its lines it does show, naming it ("GetInvoicesForPeriodAsync · …"). Click it, or `Alt+2` with the caret in the member, to open the references panel. A setting turns them off (Settings › Appearance › Member lenses, or the palette) | click, `Alt+2` (Visual Studio's CodeLens references key) | `ViewModels/PullRequestViewModel.Lenses.cs`, `Views/LensView.axaml` |

**Where things live, and why.** The results panel docks under the code inside the centre column, so it never takes
the right pane's place (which holds the review tray for pull requests) and the code above it keeps its full width; Esc
closes it (after find or go to line, which close first), and so does its ×. The outline is a drop-down from the file
header rather than a section of the right pane: the right pane is closed by default below 1400 px, and the button's
label already says where the reader is.

**Lens rendering.** A lens is a one-line card row (`CardAnchor.Before`, a `lens:` card id) that `DiffDocument.Build`
puts above its line; in the split view it stays on the head side, above its added line, with a spacer opposite. Its
row is *reserved* as soon as the file's head outline arrives (with the semantic colours, normally before reading
starts, and at once on a revisit, from the cache); the counts from `GetMemberLenses` then only change the row's text.
When rows come or go the document is rebuilt and the editor keeps the line at the top of the view where it was on
screen. That needed a fix: re-rendering a file read the top line through the *new* document's rows while the lines on
screen were still the old document's, so anything inserted above the top moved the code by a line (arriving review
cards too); the anchor is now read through the document being replaced, and corrected once more after new rows are
measured. Lenses work in the changes view, the full file (collapsing included), split view and at any zoom (their
indentation follows the font). Views, scripts and stylesheets get no lens rows (the engine counts C# members only).

**Integration fixes (parts 3, 5 and 6 together).**
- Hover signatures are classified by the engine (`SymbolHover.signature_parts`: Roslyn display parts mapped to
  classification names, extension methods as such) and drawn in the code's colours; a link's reason and the first
  lines of its target show in the card.
- Views, scripts and stylesheets were checked against the real engine: TextMate stays on markup with the view's C#
  laid over it on both diff backgrounds; Ctrl+click / F12 on a partial, tag helper, `asp-page-handler`, `<script src>`,
  `?handler=` URL, `#id` selector and `@Model.X` go to the right place, and Find all references on a page handler lists
  the form that posts to it and the script that calls it.
- `GetDefinition` resolves link spans (every target); the app now asks it for links instead of taking the span's first
  target.
- The base side: removed lines colour, hover, find references (base locations) and go to definition; a base location
  outside the change opens as a base source view that says it is the base. The status line's loading dot no longer
  stays on after "Base symbols ready…".
- Peek in split view: cards no longer have a 320 px minimum width, so the peek fits the narrow side at 1280.
- The lens setting's segmented control used a negated two-way binding that flipped the setting back when it changed
  elsewhere; it is one way plus a command now.

Screenshots (real engine on `scripts/fixture-repo.sh`, dark and light at 1280 × 800, rendered by
`scripts/capture-code-area.sh`): `find-references`, `find-references-streaming`, `find-references-outside-filter`,
`go-to-implementation`, `callers`, `go-to-symbol`, `file-outline`, `member-lenses`, `razor-links`, `razor-csharp`,
`hover-link`, `script-navigation`, `style-links`, `handler-usages-from-markup`, `base-side-navigation`,
`base-side-hover`, `base-side-references`, `peek-definition-split`, and `dark-1920-find-references-right-pane`. Parts 1
and 3's sets were re-rendered in the same run with the real engine (the file header now carries the outline button,
and the full-file shots no longer show the recorded fixture's blank lines). Capture steps are in
`src/Lumen.App/DevCaptureReferences.cs`; a `shot:name` step saves a picture under that name, and a script with any
`shot:` steps saves only at them. The command palette is a popup, so a capture draws it into the picture (kept inside
the window's edge).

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

## Contract

Built in part 2 (symbol service); parts 5 and 6 (engine) added views, scripts, stylesheets and the base side behind
the same messages. Parts 3 and 4 build on this section alone. The source of truth is
`src/Lumen.Contracts/Protos/review_engine.proto` (section "code area: symbols"); the app reaches it through
`IReviewSource` (`src/Lumen.App/Services/IReviewSource.cs`).

### Positions and sides

- A position is `(path, side, line, column)`: `path` is repository-relative with `/`; `side` is `CodeSide`
  (`CODE_SIDE_HEAD` = 0, `CODE_SIDE_BASE` = 1); `line` is 1-based; `column` is a 0-based UTF-16 offset into that
  line of the file's own text (a tab is one column). The text is exactly what `GetSourceFile` returns for that side.
- Both sides have symbols. Every request carries `side`: head (the head commit, or the working tree for a local
  review) or base (the merge-base). The base workspace is built on the first base request, never at session start
  (see "Lifecycle"); after that base answers exactly like head. A location a base query returns is on the base side
  (`SymbolLocation.side` is BASE, its path and line are the merge-base's), so the app opens it from the base text.
- A request names the review by `pull_request` (the `PullRequestRef` from the snapshot, synthetic `local/…` for a
  local branch), like every other per-review call. An unknown review is gRPC `NOT_FOUND`, as elsewhere; everything
  else is a status in the reply, never an error.

### Statuses

Every reply has `SymbolStatus status` and `string status_message` (words, for the status line or a quiet note):

| Status | Meaning |
| --- | --- |
| `SYMBOL_STATUS_NOT_AVAILABLE` (0) | No answer: the source can't give symbols (fixtures), the workspace couldn't be built (message says why), the review's diff is still loading, or the file isn't in that side's code ("… isn't in the head's code" / "… isn't in the base's code": build output, too large, vendored, not on that side). The zero value, so an unset reply means "none". |
| `SYMBOL_STATUS_READY` (1) | The answer is in the reply. |
| `SYMBOL_STATUS_UNSUPPORTED_FILE` (2) | Not a file the service reads: "No symbols for this kind of file." It reads C# (`.cs`), Razor (`.cshtml`), WebForms (`.aspx`, `.ascx`, `.master`), scripts (`.js`, `.mjs`) and stylesheets (`.css`, `.scss`, `.sass`, `.less`). |
| `SYMBOL_STATUS_NO_SYMBOL` (3) | A file it reads, but nothing at that position (whitespace, keyword, comment, plain markup): "Nothing to go to here." (FindUsages never answers this for a view, script or stylesheet: see the file-level subject below.) |
| `SYMBOL_STATUS_SIDE_NOT_AVAILABLE` (4) | The base side couldn't be built; the message says why (the checkout can't list the merge-base, or the build failed). |

A call made while the workspace is still being built waits for it; cancel the call to stop waiting.

### `SymbolLocation`

Every location in every reply: `path`, `side`, `line`, `column`, `length` (of the name there, on that line),
`line_text` (the whole line, capped at 400 characters), `symbol_name` (display name: `GetInvoices(DateOnly, DateOnly)`,
`InvoiceService`, `count`), `symbol_kind` (`CodeSymbolKind`: class, struct, interface, enum, record, record struct,
delegate, method, constructor, destructor, property, indexer, field, constant, event, enum member, local, parameter,
type parameter, operator, local function, label, range variable, namespace, unknown; and for markup `FILE` (25, a file
a link goes to), `ELEMENT` (26, a view's element id or a tag), `STYLE_RULE` (27, a rule, class, variable or mixin),
`SECTION` (28, a Razor `@section`)), `container` (containing type `Shop.Web.Services.InvoiceService`; the namespace
for a type; the member for a local or parameter; empty for markup), `in_change` (the file is part of this change: on
base, its old path) and `on_changed_line` (head: that line was added or changed; base: that line was removed or
changed). A framework or package symbol has an empty `path` and `line` 0 but keeps its name, kind and container.
A location inside a view's C# is the view's own (`.cshtml` path, line and column); the projection a view's C# is read
through is never a location.

### RPCs and `IReviewSource` methods

| RPC | `IReviewSource` | Request → reply |
| --- | --- | --- |
| `GetFileSymbols` | `GetFileSymbolsAsync(FileSymbolsRequest, ct)` | `{pull_request, path, side}` → `FileSymbols` |
| `GetDefinition` | `GetDefinitionAsync(SymbolAtRequest, ct)` | `{pull_request, path, side, line, column}` → `SymbolDefinitions` |
| `GetHover` | `GetHoverAsync(SymbolAtRequest, ct)` | same → `SymbolHover` |
| `FindUsages` (server streaming) | `FindUsagesAsync(FindUsagesRequest, ct)` → `IAsyncEnumerable<UsagesUpdate>` | `{pull_request, path, side, line, column, search}` → stream of `UsagesUpdate` |
| `SearchSymbols` | `SearchSymbolsAsync(SearchSymbolsRequest, ct)` | `{pull_request, query, side, limit}` → `SymbolSearchResults` |
| `GetMemberLenses` | `GetMemberLensesAsync(MemberLensesRequest, ct)` | `{pull_request, path, side}` → `MemberLenses` |

`IReviewSource` gives each a default that answers `NOT_AVAILABLE` with `IReviewSource.NoSymbolsMessage`
("This source has no symbols."), so fixture sources and test doubles keep compiling and the editor degrades quietly.
`EngineReviewSource` calls the engine.

**`FileSymbols`** — `path`, `side`, `project` (the project the file was read in, e.g. `Shop.Web`, or
`(files outside any project)`; for a view, script or stylesheet the project whose folder holds it), and the fields
below. What a view, script or stylesheet returns is described after them.

- `classifications`: `ClassifiedSpan {line, column, length, classification, modifiers}` for every token, in order,
  one run per line (a verbatim string or block comment is split per line). `classification` is a Roslyn
  `ClassificationTypeNames` value: `keyword`, `keyword - control`, `operator`, `punctuation`, `string`,
  `string - verbatim`, `string - escape character`, `number`, `comment`, `excluded code`, `identifier`,
  `class name`, `record class name`, `struct name`, `record struct name`, `interface name`, `enum name`,
  `delegate name`, `type parameter name`, `namespace name`, `method name`, `extension method name`,
  `property name`, `field name`, `constant name`, `enum member name`, `event name`, `local name`,
  `parameter name`, `label name`, `preprocessor keyword`, `preprocessor text`, `xml doc comment - …` (delimiter,
  name, attribute name, attribute value, text…), `regex - …`, `json - …`. `modifiers` holds additive
  classifications on the same run (`static symbol`, `reassigned variable`). Whitespace is never sent.
- `navigable`: `NavigableSpan {line, column, length, kind, target, reason, assembly, symbol_kind}` for each name that
  goes somewhere. `kind` is `NAVIGATION_KIND_SOURCE` (declared in the repository; `target` is its first declaration,
  a full `SymbolLocation`, so Ctrl+click needs no second call), `NAVIGATION_KIND_METADATA` (framework or package;
  `target` unset, `assembly` like `Microsoft.Extensions.Logging.Abstractions 10.0.0.0`) or `NAVIGATION_KIND_LINK`
  (not a symbol: a partial, tag helper, script, `asp-page`…; `target` is the linked place (the first one when there
  are several: GetDefinition lists them all), `reason` says why in words). For symbols `reason` is the display name.
  Locals and parameters are navigable to their declaration; namespaces are not. A C# file also carries LINK spans for
  its literal `RedirectToPage("/X")`, `Url.Page("/X", "Handler")`, `Partial("_X")` and `ViewComponent("X")` (once the
  side's markup has been read, which starts in the background when the workspace is ready).
- `outline`: `OutlineItem {name, kind, line, column, length, end_line, depth, detail, changed}` for types and members
  in source order (`depth` 0 for a top-level type, 1 for its members…; namespaces are not items). `line/column/length`
  point at the name; `end_line` is the declaration's last line; `detail` is the display (`LoadRowsAsync(InvoiceExportRequest, CancellationToken)`);
  `changed` is true when any line of the declaration was added or changed. Use it for the sticky header and Ctrl+F12-style lists.
- `folds`: `FoldRange {start_line, end_line, kind, label}`, `kind` `CODE_FOLD_KIND_BLOCK` (namespace, type, member
  and accessor bodies; starts on the name's line), `REGION` (`#region` … `#endregion`, label = region name), `COMMENT`
  (doc comments and block comments over several lines), `USINGS` (a run of using directives). Sorted by start line,
  outer first.

**`SymbolDefinitions`** — `definitions`: `SymbolDefinition {location, in_metadata, assembly}`. Several when the
symbol has several parts (partial types, partial methods) or overload resolution was ambiguous (each candidate). In
`new Foo(…)` on `Foo`, a constructor the repository declares is the definition; otherwise the type. A metadata
symbol gives one definition with `in_metadata`, an empty location path and the assembly. On a markup link: every
target (a view component's class and view, a bundle's inputs, the rules styling a class, each page a partial's form
can post to). On a declaration (an element id, a rule's class, a script name): the declaration itself.

**`SymbolHover`** — `signature` (C# display form as Visual Studio's quick info writes it: types with namespace,
`class Shop.Web.Services.InvoiceService`; members with containing type, return type, parameter names and defaults;
`(+N other candidates)` appended when ambiguous), `kind`, `kind_label` (`class`, `method`, `extension method`,
`local variable`, `parameter`, `constant`…), the doc comment as plain text — `summary`, `parameters` and
`type_parameters` (`HoverParameter {name, text}`), `returns` (`<returns>`, or `<value>` for a property), `remarks`
— with `<inheritdoc/>` followed to the overridden or implemented member, `<see cref>` written as the name and
paragraphs or list items separated by newlines; `containing_type`, `namespace`, `assembly` and `in_metadata` for
framework or package symbols (documentation comes from the XML beside the reference assembly when present), and
`definitions` (where it is declared in the repository). On a markup link `link_reason` (16) is the link's reason
and `preview` (17) the first lines of its target; when the link goes to C# (a handler, a tag helper class) the rest
is that symbol's hover (signature, documentation), otherwise `signature` is the target's name and `kind_label`
"link". On a script or stylesheet name `signature` is "function render", "(parameter) lines", ".line-total in
site.css"… with `kind_label` "function", "variable", "parameter", "element", "style", and `preview` its first lines.
Members only a view's projection declares (`Model`, `Html`, `ViewData`, `Url`) hover as themselves without a
containing type and navigate to their type (`Model` to the `@model` class). `signature_parts` (18, added in part 4) is
`signature` in runs, `SignaturePart {text, classification}`, concatenating to it exactly: Roslyn's display parts with
`classification` a `ClassificationTypeNames` value as in `ClassifiedSpan` (`keyword`, `class name`, `method name`,
`extension method name`, `parameter name`, `punctuation`…; empty for spaces and appended words such as
`(+1 other candidate)`). A script or markup declaration's runs are its kind word as `keyword` and its name; a link to a
file is the file name. Empty when the engine can't split the signature; the app then colours it by its words.

**`FindUsages`** — `search` is `USAGE_SEARCH_REFERENCES` (0), `IMPLEMENTATIONS` (interface → implementations and
derived interfaces; abstract, virtual or override member → overrides; class → derived classes; a concrete member with
nothing below it → itself, as Visual Studio does), `CALLERS` (call sites; `enclosing` is the caller) or `BASES` (the
reverse of implementations: base classes, interfaces, overridden and implemented members). The stream:

1. A header: `status`, and when READY `symbol` (the searched symbol's signature) and `symbol_kind`. Any other status
   comes alone with `done = true`.
2. Progress messages: `usages` (new `SymbolUsage`s since the last message), `searched_documents` of
   `total_documents`. References stream as Roslyn finds them; the other searches send one batch.
3. A last message with `done = true` and `final_usages`: the complete, de-duplicated list (definitions first, then by
   path, line, column) with `enclosing` filled in. It replaces what was streamed; show streamed usages only as
   "searching…".

`SymbolUsage {location, kind, enclosing, in_metadata, assembly}`; `kind` is `USAGE_KIND_REFERENCE`, `DEFINITION`,
`IMPLEMENTATION`, `OVERRIDE`, `DERIVED`, `BASE` or `CALL`; `enclosing` is the member the usage sits in
(`OrderService.SaveAsync(Order)`, `top-level statements`, the declaring type for a base list). Group by
`location.path` and mark `location.in_change` for the results panel.

Markup usages (part 5) have kinds the UI can label, and `enclosing` is the link's reason in words:

| Kind | Label | Example (`enclosing`) |
| --- | --- | --- |
| `USAGE_KIND_RENDER` (7) | rendered by | "`Edit.cshtml` renders partial `_OrderLines` (…)", a view component, a layout, a master page, a user control |
| `USAGE_KIND_REQUEST` (8) | requested by | "`Edit.cshtml` posts to handler `Save` on page `Orders/Edit`", "`orders-edit.js` calls `?handler=Save`", `asp-page` / `RedirectToPage` links to a page |
| `USAGE_KIND_VIEW_MODEL` (9) | view model of | "Edit.cshtml (@model)", "(@inject)", a WebForms page's `Inherits` |
| `USAGE_KIND_TAG_HELPER` (10) | used as tag helper by | "`<currency-input>` is tag helper `CurrencyInputTagHelper`" |
| `USAGE_KIND_SELECTOR` (11) | selected by | "`orders-edit.js` selects `#order-total`, declared in `Edit.cshtml`", a stylesheet's `#id`, a script's class selector |
| `USAGE_KIND_LOAD` (12) | loaded by | "`Edit.cshtml` loads `orders-edit.js`", a script or stylesheet import |
| `USAGE_KIND_MARKUP` (13) | used in markup by | a `class="…"` attribute using a rule's class, a WebForms code-behind |

A reference in a view's C# (`@Model.Order.Number`, `asp-for="Input.Email"`, `@foreach`) is a plain `REFERENCE` with
`enclosing` the view's file name ("Edit.cshtml"); the type in `@model` / `@inject` is `VIEW_MODEL`.

What a usage search is about (the header's `symbol` and `symbol_kind`):

- on C# (in a `.cs` file or a view's C#): the symbol, and its usages include the markup that reaches it — a handler
  lists the forms and AJAX calls that post to it, a page model or model class the views typed with it, a tag helper
  class the elements that use it, a view component class who invokes it;
- on a markup link: its target (the C# symbol when it goes to C#, so a form's `asp-page-handler` finds the handler's
  usages);
- on a declaration: an element id lists the scripts and stylesheets that select it, a rule's class the markup and
  scripts using it (the rules are its definitions), a script name its references (a function exported through a
  namespace, `Shop.OrderLines = { render: render }`, includes the other scripts' calls), a Sass variable or mixin its
  uses;
- anywhere else in a view, script or stylesheet: the file itself (`symbol_kind` FILE) — a partial lists who renders
  it, a script who loads or imports it, a page who links to it, a layout the views using it.

IMPLEMENTATIONS, CALLERS and BASES on a markup subject give its definitions only.

*Why streaming:* progress belongs to one request (session events are replayed to every subscriber and kept for the
session's life), results can be shown while the search runs, and closing the stream cancels the search.
*Cancellation:* cancel the `CancellationToken` passed to `FindUsagesAsync` (or stop enumerating): the gRPC call is
cancelled and the engine stops the search; the client sees `RpcException(StatusCode.Cancelled)`. Unary calls cancel the
same way.

**`SymbolSearchResults`** — `results`: `SymbolLocation`s of types and members whose name matches `query` (camel humps:
`GIFP` finds `GetInvoicesForPeriodAsync`; case-insensitive substrings too), best first (exact, then prefix, then
contains, then other matches; shorter names first), at most `limit` (default 100, at most 500). Accessors and
compiler-generated members are left out. This is the Ctrl+T list.

**`MemberLenses`** — `lenses`: `MemberLens {name, kind, line, column, length, detail, references, outside_change}` for
each type or member of the file with a changed line (`OutlineItem.changed`). `references` counts reference sites in
source (definitions and implicit uses excluded), counting references in views' C# at the view's place and the markup
links that reach it (forms and AJAX calls to a handler, elements using a tag helper, views typed with a model);
`outside_change` counts those in files not part of the change. The lens reads "`references` references,
`outside_change` outside this change". A view, script or stylesheet answers READY with no lenses (its usages come
through FindUsages). Lenses wait for the side's markup to be read.

#### Views, scripts and stylesheets (part 5)

`GetFileSymbols` on a view, WebForms page, script or stylesheet answers READY with:

- `navigable` LINK spans, each on the exact token (a partial's name, a tag helper element's or attribute's name, the
  `asp-page` / `asp-page-handler` value, the URL in an AJAX call, a `src` / `href`, a selector's `#id` or `.class`,
  an import's path, a Sass variable), with its reason. They cover everything the slicer's link resolver resolves, by
  its own rules (`LinkResolver.Navigator`): partials (`<partial name>`, `Html.Partial`/`RenderPartial[Async]`), tag
  helpers by element and by attribute to the tag helper class, view components (`<vc:x>`, `Component.InvokeAsync`)
  to the class and its views, `asp-page` / `Url.Page` / `RedirectToPage` to the page, `asp-page-handler` and
  `Url.Page(page, "Handler")` to the handler on the element's `asp-page` or this page (on a partial: each page that
  renders it and has the handler, as the slicer finds its hosts), `?handler=` and page URLs in scripts and inline
  scripts to the handler on the pages loading the script, `<script src>` / `<link href>` / `asp-src-include` /
  `asp-href-include` to the file or a glob's files (a bundle or compiled stylesheet to its sources), `Layout = "…"`,
  `#id` in scripts and stylesheets to the element declaring the id (preferring the views that load the script, at
  most three), `class="…"` to the rules styling each class and a rule's class to the markup using it (at most 20),
  WebForms `CodeBehind` / `CodeFile`, `Inherits` (to the class), `MasterPageFile`, `<%@ Register Src>` and the
  `<prefix:Name>` elements it registers, `asp:ScriptReference`, script `import` / `export … from` / `import()` /
  `require`, stylesheet `@use` / `@forward` / `@import`, Sass and Less variables, mixins and functions (this file,
  then what it imports, then the one definition anywhere), dotted script namespaces (`Shop.OrderLines.render`) and
  jQuery plugins to the script defining them. A target that is ambiguous beyond those limits, or built at run time
  (`asp-page="@Model.HandlerPage"` without hosts, `'/Orders/' + id`), gives no link rather than a guess.
- `navigable` SOURCE spans for script names (declarations and references with JavaScript's scoping: hoisted `var`
  and functions, block-scoped `let` / `const` / classes, parameters, catch bindings, named function expressions;
  imports go to the exporting module's declaration) and, in views, for the C# (SOURCE or METADATA as in a `.cs`).
- `classifications` for a view's C# only (Roslyn's, at the view's positions); none for markup, scripts or styles.
- `outline`: a view's sections, `@functions` / `@code` blocks with their members, and forms ("form → Save");
  a script's functions, classes and methods, function-valued variables and namespace objects (`Shop.OrderLines`)
  with their members; a stylesheet's rules (by selector), at-rule blocks and Sass mixins and functions. `changed` as
  for C#.
- `folds`: a view's code blocks, sections, control-flow blocks, multi-line elements and comments; a script's
  function and class bodies, object and array literals and block comments; a stylesheet's rule and at-rule blocks
  and comments.

**C# inside Razor.** Each view is read as C# through a projection Kelpie Review writes itself (`RazorSyntax`,
`RazorProjection` in `Lumen.Roslyn/Symbols/Web`): a class per view with the base class and `Model` type from
`@model` and the `_ViewImports` chain, `@inject` properties, `@using`s, `@functions` members, and a render method
holding every code block, control-flow statement, implicit and explicit expression and C#-valued tag helper attribute
in document order (`asp-for` and other `ModelExpression` properties become lambdas over the model; `asp-items`, a
partial's `model`, and the repository's own tag helper properties of other types are expressions). Every span copied
from a view is source-mapped back to it; the projection is added to the view's project as a generated document, so
references, usages, hover and classification work as for C#, and anything the projection writes itself is never a
location. ASP.NET Core views and pages and MVC 5 views (`System.Web.Mvc`) are projected; a project referencing
neither gets links only. The SDK's Razor compiler was not used: its tag helper discovery and generated C# document are
internal to `Microsoft.CodeAnalysis.Razor.Compiler.dll`, change between SDK releases and are bound to that SDK's
Roslyn, so driving it would break silently on another machine. Projections are written in the background after the
workspace is built and never slow down a `.cs` file's answers.

### Lifecycle and progress

- The engine starts the head workspace right after it publishes the snapshot (`PullRequestSessionManager`), beside
  triage and slicing; it never delays the diff. Local branches (including the working tree with uncommitted changes)
  and pull requests are read the same way, through the checkout (`IPullRequestCheckout.ListHeadFilesAsync` and
  `ReadHeadFilesAsync`); nothing is written to the clone and no repository code runs.
- Progress comes as `PullRequestEvent.Progress` with `stage = "symbols"` (`SymbolLoader.Stage`): "Loading symbols:
  listing files…", "Loading symbols: reading N C# files and M project files…", "Loading symbols: finding references
  for N+ projects (files read in X s)…", then "Symbols ready: N files in M projects, K packages found[, J missing]
  (X s)." (or why they aren't).
- Once the head's C# workspace is built, its views, scripts and stylesheets are read in the background (links,
  projections, script and stylesheet names); C# answers never wait for it, markup answers and usage searches do.
- Then one `PullRequestEvent.SymbolsReady {status, message, projects, files, packages_found, packages_missing,
  duration_ms, skipped_projects, notes}`: `status` READY or NOT_AVAILABLE; `skipped_projects` are `"path: reason"`
  (e.g. invalid XML); `notes` are `"project: note"` fallbacks (a framework pack that isn't installed and what stood in,
  packages missing from the NuGet cache, files under no project). It may arrive before or after `AnalysisComplete`.
  Symbol calls made before it simply wait.
- A failure never fails the review: `SymbolsReady.status` is NOT_AVAILABLE and every symbol call answers
  NOT_AVAILABLE with the same reason.
- **The base side** is built on the first request with `side = CODE_SIDE_BASE` (a call made while it builds waits for
  it): the merge-base's files are listed (`IPullRequestCheckout.ListBaseFilesAsync`, `git ls-tree -r`) and read in
  one `git cat-file --batch` (`ReadBaseFilesAsync`), for local branches and pull requests alike, never touching the
  working tree. Metadata references are shared with the head (they are cached process-wide) and parsing is lazy, so
  files unchanged since the base cost nothing until asked about. Progress comes under the same `symbols` stage:
  "Loading base symbols: listing the merge-base's files…", "Loading base symbols: reading N C# files and M project
  files…", then "Base symbols ready: N files in M projects (X s)." or "Base symbols aren't available: why." No
  `SymbolsReady` is sent for the base (that event stays the head's). A checkout that can't list its merge-base (the
  port's default) answers SIDE_NOT_AVAILABLE with the reason.

### How the workspace reads a repository

One Roslyn project per `.csproj`, read as XML (`ProjectFileReader`): properties from every `Directory.Build.props`
above the project (outermost first), `Directory.Packages.props`, files the project imports from the repository, the
project, then `Directory.Build.targets`; simple conditions are evaluated for a Debug build of the chosen framework
(the newest .NET of several), anything else counts as true. Transitive project references; implicit usings for the
SDK (plain, Web, Worker, Razor, BlazorWebAssembly, Windows Forms) when `ImplicitUsings` is on; `<Using>` items
(static, alias, remove); `InternalsVisibleTo` items; `DefineConstants` plus the SDK's framework symbols; `LangVersion`
and `Nullable`. Framework reference packs (`dotnet/packs/*.Ref`) for the target framework, else the nearest newer,
else the newest, with a note; ASP.NET Core and Windows Desktop packs from the SDK and `FrameworkReference`s, flowing
through project references. Packages from `PackageReference` (version, `VersionOverride`, central versions,
`Update` items), walked through each `.nuspec`'s dependency group for the framework, resolved only in the NuGet
global packages folder (`NUGET_PACKAGES` or `~/.nuget/packages`): the exact version, else the lowest that satisfies,
else the newest present (counted as "other version"); `ref/` before `lib/`; NuGet's framework compatibility order;
a framework assembly always wins over a package assembly of the same name. Old-style projects use their
`<Compile Include>` list, `<Reference>` items (framework assemblies by name, a hint path on disk, the package in the
NuGet cache) and `packages.config`, against the .NET Framework reference assemblies (Program Files, else the
`Microsoft.NETFramework.ReferenceAssemblies.*` package; else .NET stands in, with a note). `.cs` files under no
project folder go into a fallback project (newest .NET plus ASP.NET Core, Web implicit usings); files a project's
folder holds but the project leaves out (`Compile Remove`, an old-style project's unlisted files) are not compiled.
`bin/`, `obj/`, `node_modules/`, `packages/` and files over about 2 MB are left out. Compilations are lazy: asking
about one file binds that file (plus the declarations Roslyn needs). Views, WebForms pages, scripts, stylesheets and
`bundleconfig.json` / `compilerconfig.json` are read in the same pass (the slicer's indexed kinds: never `wwwroot/lib`
or minified files; a `/lib/` script is vendored and gets links only).

Measured: the razor-pages-app fixture (67 files, 2 projects) resolves 100% of repository-named identifiers and every
one of its 5,960 identifiers; andrew-crm (411 files, 10 projects) resolves 99.99% of 19,771 repository-named
identifiers (88.9% to source, 11.1% to metadata; 2 unresolved) and all but 62 of 162,012 identifiers, with the
workspace built in 0.6 s warm (6.6 s on a cold disk cache), a file's symbols bound in 14 ms at the median, a
definition in 4 ms and the references of a widely used class (254) in 0.6 s.

Parts 5 and 6, measured on andrew-crm (a branch against `main`, read through git like the engine): the base workspace
(267 C# files) builds in 0.3 s, its files read in 0.1 s through one `git cat-file --batch`; the markup side (52 views,
all projected; 28 scripts, all parsed; 13 stylesheets) is ready 0.9 s after the head workspace (1.4 s cold) and 0.3 s
after the base's; a view's file symbols take 6 ms at the median (31 ms p95, 73 ms max). Of 4,696 identifiers in its
views' C#, 85.7% resolve to source, 14.3% to metadata and none are unresolved; of 2,681 markup links 97.7% resolved,
6 were ambiguous and 55 unresolved (46 of them stylesheet classes no view uses literally, 7 handler posts from a
partial whose page is chosen at run time). The fixture resolves every partial, handler, tag helper, view component,
layout, id selector and namespace link, and every identifier in its 21 views' C#.

### Symbol answers in app tests and in capture mode

- **App tests:** `tests/Lumen.App.Tests/SymbolReviewSource.cs` wraps any `IReviewSource` (usually a
  `FixtureReviewSource`) and answers the six symbol calls with the engine's own handlers
  (`Lumen.Engine.Symbols.SymbolRequests`) over a real workspace built from a directory; every other call goes to the
  inner source. `SymbolReviewSource.FixtureHead` is `tests/fixtures/razor-pages-app/head`, the code the
  `razor-pages-app-pr` and `razor-pages-app-local` fixtures review:

  ```csharp
  await using var source = await SymbolReviewSource.CreateAsync(
      new FixtureReviewSource(Path.Combine(AppContext.BaseDirectory, "fixtures", "razor-pages-app-pr")),
      SymbolReviewSource.FixtureHead,
      changedLines: new Dictionary<string, IEnumerable<int>> { ["src/Shop.Web/Services/InvoiceService.cs"] = [28] });
  ```

  Without `changedLines` nothing counts as in the change. Views, scripts and stylesheets are ready when it returns.
  Pass `baseDirectory: SymbolReviewSource.FixtureBase` (and `removedLines`) to answer the base side too; without it
  base calls answer SIDE_NOT_AVAILABLE; with it, base text for source views comes from that directory.
  `CreateForFixtureAsync(dir, withBase: true)` does that for a recorded fixture, `NavigationSession.OpenAsync(file,
  withBase, width)` opens the real window on it, and `UsagesOverride` replaces the FindUsages stream (to hold a search
  open). The test project references `Lumen.Engine` and `Lumen.Roslyn` for this; the
  app never does.
- **Capture mode with the real engine:** `--local-repo <path>` opens a local clone on start through the real engine:
  `<path>` is its current branch and working tree against the default base, `<path>@branch` a branch, and
  `<path>@branch..base` a branch against a named base. `scripts/fixture-repo.sh [dir]` materialises
  `tests/fixtures/razor-pages-app` as a throwaway git repository (base on `main`, head on `feature/ai-change`) and
  prints its path:

  ```bash
  repo=$(scripts/fixture-repo.sh)
  dotnet run --project src/Lumen.App -- --local-repo "$repo@feature/ai-change..main" \
    --capture docs/screenshots/code-area --capture-script "files,…"
  ```

  Engine tests use `tests/Shared/FixtureRepository.cs` (the same repository, built per test).
- **Engine tests:** `tests/Lumen.Engine.Tests/EngineSymbolsTests.cs` shows every RPC over the named pipe, including
  waiting for both `AnalysisComplete` and `SymbolsReady`.

### Resolution figures in the anonymized report

`GetSlicingReport` adds a `symbols` section: `status` (`Ready`, `NotAvailable`, `NotLoaded`), build, read and survey
times, files and files bound, packages found and missing, per-file bind median, p95 and max, and identifiers resolved
to source, metadata or nowhere for all identifiers and for repository-named ones; `projectList` gives each project as a
stand-in (`P1`…) with kind (`Plain`, `Web`, `Razor`, `Worker`, `BlazorWebAssembly`, `Legacy`, `Fallback`), framework
family and version, files, references, packages found / missing / other version, note classes (`FrameworkStandIn`,
`PackMissing`, `NoProject`, `Other`) and its own resolution and bind time; `skipped` gives skipped projects as stand-ins
with a reason class (`InvalidXml`, `Unreadable`, `Other`). The survey binds every file only when the report is
exported, within one minute (`sampled` says when the budget ran out); a workspace still loading is `NotLoaded`.
`markup` gives the views, scripts and stylesheets: `status`, `buildMs`, `surveyMs`, views and views projected,
scripts and scripts parsed, stylesheets, `unreadable` (files whose navigation failed), `links` — per link kind
(`Partial`, `ViewComponent`, `TagHelper`, `PageLink`, `Handler`, `Ajax`, `Script`, `Bundle`, `Layout`, `IdSelector`,
`ClassSelector`, `Class`, `ClassUse`, `Import`, `StyleImport`, `StyleName`, `Global`, `CodeBehind`, `Inherits`,
`MasterPage`, `Control`, `Model`, `Inject`) how many resolved, were ambiguous (several candidates beyond the limits)
or unresolved — and `razorIdentifiers`, the identifiers in views' C# by where they resolved. The report's leak check
covers the section like the rest.

### Known gaps

- Source generators don't run (nothing from packages or the repository is executed), so generated members
  (CommunityToolkit.Mvvm properties, Aspire's `Projects.*`, Razor's generated view classes) don't resolve; partial
  declarations written by hand still do.
- Strong-named `InternalsVisibleTo("X, PublicKey=…")` doesn't grant access (the workspace's compilations aren't signed).
- Parsed trees aren't reused across heads, or between a review's head and base: each workspace parses its own files
  (lazily, so unchanged files cost nothing until asked about); metadata references are shared process-wide.
- Markup links are only what the slicer's resolver resolves: a partial posting to `asp-page="@Model.Page"` links to
  a handler only when the slicer finds the pages hosting the partial; URLs built at run time, `asp-route-*` values,
  `asp-area` (an area page linked from outside its area without it stays unresolved), data attributes read by
  scripts and ids or classes written by scripts don't link.
- Razor: no `@helper` (MVC 5), Blazor components or `.razor` files; a `@<p>…</p>` template is read as `null` (its
  markup's C# isn't); tag helper attributes of the repository's own tag helpers are typed from syntax (a property's
  declared type), framework ones from a fixed list (`asp-for`, `asp-items`, `asp-all-route-data`, a partial's
  `model` / `for`). WebForms `<% %>` code blocks are not read as C# (WebForms pages get links, ids and inline
  scripts).
- Scripts: no type inference (a method call on an object goes nowhere unless it is a namespace member or a jQuery
  plugin the repository defines); TypeScript isn't read; a script that doesn't parse (even tolerantly) has links but
  no names. `/lib/` folders are vendored: their files are link targets without navigation of their own.
- Stylesheets: Less mixin calls (`.mixin();`) and Sass placeholders (`%x`, `@extend`) don't link.
- MSBuild property functions (`$([MSBuild]::…)`), item functions and conditions beyond simple comparisons aren't
  evaluated (conditions count as true).
- App (part 4): lens rows for a file appear once, when its outline first arrives; the code below a lens inside the view
  moves down by a row at that moment (the top line stays put). The results panel shows the engine's final list as it
  is (no paging); Callers lists direct call sites, not a hierarchy. The outline has no namespaces (the engine's outline
  has none). Go to symbol searches the head side only.
