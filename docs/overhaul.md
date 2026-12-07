# Kelpie Review overhaul — design and plan

Status: draft, revised after review · Written: 2026-11-27 · Replaces: `docs/review-triage-plan.md` (Phases 5–7),
the AI parts of `docs/plan-v2.md`, and the Map (`docs/map.md`). Mockups: `docs/design/overhaul/mockups.html`.

## Why

Kelpie Review was built to make large AI-generated pull requests manageable. It doesn't do that yet:

- The AI parts (JEV, the fast-model walkthrough, investigation agents) can't be used at work, so the app has to
  stand on its deterministic analysis alone.
- The triage tiers (Critical / Worth a look / Skim / Skip) failed on every count:
  - The ranking wasn't trusted, so everything got read anyway.
  - The plan pane was one more thing to manage.
  - Hunks were the wrong unit.
  - Even after mechanical removal, too much was left. On andrew-crm#58, 3,228 of 3,887 lines were new code, and
    all of it landed in Skim.
- Peer patterns answer "what is unusual", not "what needs judgement".

What worked: the **review client** (inbox, threads, comments, pending review, submit), **mechanical detection**
(0 false positives across a 123-commit sweep), and **Roslyn code links** (what uses what).

Research (four surveys, 2026-11-27) agrees with this:

- Reviewers miss far more past a few hundred lines.
- File order alone changes what gets caught.
- Splitting a changeset into cohesive parts helps reviewers.
- The best non-AI tools hide noise they can *prove* is noise, track what you've seen per revision, and flag
  risky paths by rule.

## The core

> Shrink a big pull request to what you actually have to read, and present it as **feature slices**, inline in
> the diff.

No rankings, no scores, no separate plan pane. The diff itself gets shorter and is grouped the way the code is
built.

**Trust rule:** anything that might change behaviour or security stays visible. Folding is only ever for code
that is proven mechanical, or that matches a short, explicit list of boilerplate shapes. A false fold is the
worst bug this effort can ship, because it brings back the distrust that killed the tiers.

### Inputs

- **GitHub pull requests**: the existing review client.
- **Local branches**: a clone path plus a base ref, for reviewing an agent's output before there's a PR. The
  head is either a branch or **the working tree, including uncommitted changes**. Same slicing, marks and flags;
  no posting.
  - **Read-only on your clone.** Committed content is read with `git show`. Uncommitted changes are snapshotted
    into a tree object through a private index (`GIT_INDEX_FILE` pointing at a file under `%LOCALAPPDATA%\Lumen`),
    so the snapshot has a hash like any commit. The tool never checks out, stashes, or writes to your working
    tree or index.
  - Storage keys on a **review target** (a PR, or clone path + base + head kind) instead of a PR number.
  - "Since my last look" uses a snapshot hash stored locally.

### Feature slices

A **slice** is the code behind one entry point. Its nodes are files and members.

**Entry points (seeds):**

- Razor pages: the main case at work.
- WebForms pages and controls.
- API controllers and minimal-API routes.
- Hosted services, middleware and filters.
- As a last resort, a changed test class with no other seed, together with the code it tests.

**What a Razor Pages slice holds:** the page is `Pages/**/X.cshtml` plus its `X.cshtml.cs` `PageModel`, and its
handlers (`OnGet`, `OnPostSave`…) are member nodes. Growing from there, the slice takes:

- partials and view components, plus the small JS files that belong to those partials and tag helpers (see
  jQuery below);
- the scripts the page loads (`<script src>`, `asp-src-include`, `@section Scripts`);
- the services the `PageModel` injects, whether as a class or through an interface:
  - an interface with exactly one implementation in the repo is followed to that implementation;
  - with more than one, each implementation is a "possible link" the reviewer can open, and is never merged in;
- from those services, on to repositories, the `DbContext` and entities;
- the `[BindProperty]` and input models, and the tests that touch any of these.

Pages link to each other through `asp-page`, `RedirectToPage` and `Url.Page`. Those links are shown, but they
don't merge slices.

**WebForms:** `.aspx`/`.ascx` + code-behind, the controls it registers, its scripts, and the services the
code-behind uses.

**jQuery (generic, best effort).** The JS setup at work is custom, so linking stays generic:

- A per-page script joins that page's slice.
- Small scripts for partials and tag helpers join wherever their partial or tag helper is used. A script used
  widely goes to Shared.
- Scripts loaded by `_Layout` (site-wide) never join a page slice.
- Links count as membership only when they're unambiguous: a literal URL or `Url.Page(...)` that resolves to a
  handler (`$.post('?handler=Save')` → `EditModel.OnPostSaveAsync`, matched with the page's `@page` route
  template), or an `#id` selector declared in exactly one view.
- Anything looser (`data-url` attributes, concatenated URLs, class selectors) shows as a **possible link** and
  never moves code into a slice.

**How slices are built:**

1. **A new link resolver.** The existing `CodeLinkFinder` matches bare type names and drops any name declared in
   more than two files, which breaks on Razor Pages, where every page has an `EditModel` or `IndexModel`.
   - The resolver qualifies names by namespace, `using`s and folder, and works at member level.
   - It reads from a repo-wide index (an extended `RepositoryTypeIndex`), not just the changed files.
   - New parsers: a `.cshtml` reader (directives, tag helpers, `<partial>`, `<script>`, `asp-*`, `@section`) and
     a JS reader (AJAX calls, `#id` selectors, `$(document).on`). Neither exists today.
2. **Seed and grow.** Seed one slice per changed entry point, then grow along the edges, with a depth cap.
3. **One home per file** (slicer/4). Every changed file is in exactly one slice. See "Grouping" below for where
   a file goes when more than one slice reaches it, or none does.
4. **Deleted.** Every deleted file goes to one **Deleted** slice ("removed in this change"), whatever it was, a
   deleted test included, so the removals are confirmed in one place (a deleted file has no head lines to link
   from). Renames aren't deletions.
5. **Large slices** are split into sub-sections by handler (`OnGet` / `OnPostSave`) or, for a controller, by
   action. A file one handler reaches goes under it; one several reach stays with the page. A split that would
   put everything under one heading is not made.
6. **Reading order** inside a slice is by dependency: entities and input models → data → services →
   `PageModel`/code-behind → `.cshtml` → styles → JS → tests.

Every edge carries its reason in words ("page loads `orders-edit.js`", "`EditModel` injects `IOrderService` →
`OrderService`"), so a slice can always explain why a file is in it.

**Grouping** (slicer/4; measured in Phase 8):

- **Shared groups.** A file two or more slices reach is read once, in a shared group. Growth stops at shared
  code, so what only shared code reaches is shared with it, and a file one slice reaches itself and another only
  through shared code is shared too. Shared files are grouped by what uses what: a shared file no other shared
  file names is the top of a group and brings what only it reaches; groups the same slices use are one group. A
  group is named after its leading file ("OrderService and 5 more"), says who uses it ("used by Orders / Edit and
  Orders / Details", or "used by 5 slices"), and each slice lists the groups it uses.
- **Groups for code with no changed entry point.** Changed code no changed page or endpoint reaches is grown the
  same way, from the files nothing else in the change names (one changed file naming another, never through
  unchanged code). Such a group is named after its top file and says what reaches it: "reached from page
  `Contacts/Merge`, unchanged", "used by 3 unchanged files", or "nothing outside this change uses it". What
  several such groups use is a shared group between them.
- **Unlinked** is what is left: a single file with nothing beside it. "Used outside this change" says which
  unchanged page reaches it; "Nothing uses it" is now only said when nothing does, changed or not. A class
  nothing names (a mapping profile, a validator) whose own links all point into one slice is read there.
- **Pages that changed only themselves** (their own view and page model, at most 150 lines to read) are read
  together, one slice per folder: "Contacts · 6 pages". What only those pages share is read with them.
- **Supporting groups** for what is not linked code, each saying what it is: *Site-wide and startup* (layouts,
  `_ViewStart`, `_ViewImports`, `Program.cs`, and what a layout brings to every page: the scripts and styles it
  loads, the modules those import, the Sass a loaded stylesheet is built from, the partials and view components
  it renders), *Styles*, *Other tests*, *Build and config*, *Infrastructure and pipelines*, *Docs*, *Other files*.
  A layout or the composition root never joins a page slice. `Program.cs` says which slice each registration it
  changed belongs with.
- **Tests** join the one slice of what they test: the class their name says, else the pages they request
  (`client.GetAsync("/Orders/Edit/5")`), else the most specific type they construct, else what they use. A test
  helper follows the tests that use it. A test spread over several slices is shared between them, not copied
  into each; a test of code that did not change goes to *Other tests* and says what it tests.

**Fallback:** if no changed file is code the slicer reads (C#, Razor, scripts, styles, WebForms), or slicing
fails or runs past its time budget, the review opens as today's file list with the mechanical folds. Slices
appear when they're ready. A change with code but no changed entry point is grouped, not dropped to the list.

### Collapsing

Collapsed code is still in the diff, folded behind one line that gives the reason. A key or click opens it, and
the opened fold always shows every line. There are two kinds, labelled differently:

- **Mechanical · Proven (✓).** The existing classifiers: rename, move, formatting, imports, comments, ripple,
  generated (including `.designer.cs`), lockfiles, migrations (destructive operations stay expanded). New in
  this effort: vendored front-end code (`*.min.js`, `*.min.css`, `wwwroot/lib/**`, `libman.json`). The safety
  invariant is unchanged: any doubt means not mechanical.
  - Folding is an explicit `Fold` property, not `Tier == Skip`. Proven-but-worth-seeing changes (ripple call
    sites, cross-type moves) stay open, as `DiffFolds` does today.
- **Boilerplate · Not verified.** New code that matches one of a short list of shapes. Only these fold:
  - DI registrations: `services.Add{Scoped|Transient|Singleton}<…>()` calls with no lambda body. The summary
    names each lifetime, e.g. "3 registrations: 2 scoped, 1 singleton".
  - DTO and view-model classes made only of auto-properties with no initialiser, `{ get; set; }` or `init`, and
    validation or display attributes. The summary lists every attribute.
  - Mapping: blocks of plain `a.X = b.X` assignments, or AutoMapper `CreateMap<A,B>()` with no `ForMember`,
    `Ignore` or `ReverseMap`.
  - Test arrange blocks made only of object construction and assignments, with no mock `Setup`/`Returns`.

  **Never folded, whatever the shape:**
  - Bindable properties, new or changed: anything on a `[BindProperty]` model, a handler parameter model, or an
    entity.
  - Property initialisers.
  - Computed or expression-bodied getters.
  - Non-validation attributes (`[BindProperty(SupportsGet = true)]`, `[JsonIgnore]`, `[Column]`, `[Authorize]`…).
  - Razor markup, including `asp-for` fields and hidden inputs.
  - Any region that contains a flag.
  - Edits to existing boilerplate: these fold only if the change is purely added or removed members that would
    themselves fold.

### Tracking

- **Marks at file and member grain.** A mark records a fingerprint of the *normalised changed lines* of one file
  (or one member in a large file), ignoring line numbers and surrounding context.
  - A slice counts as reviewed when all its members are marked.
  - Slices merging or splitting, or a file moving into Shared, need no special handling.
  - When a push changes one file, only that file's mark clears.
- **"Mark reviewed" says what's still open.** If a slice has open flags or summarised folds nobody has opened,
  the button says so ("3 flags, 2 folds not opened"), and a second press confirms.
- **GitHub "Viewed" sync.** On a PR, once every slice a file belongs to is reviewed, the file's Viewed box is
  ticked on GitHub. If a push clears the mark, GitHub clears Viewed on its own when the file changes.
- **Since my last look** compares each file's patch against its own merge-base: `merge-base..old` against
  `merge-base'..new`. A rebase onto a newer `main` therefore doesn't flood the view.
  - If the old head no longer exists, it falls back to comparing file contents and says so (the app already
    shows "History was rewritten…").
  - Only slices with changed members are listed, each reduced to the range diff.

### Red flags

Deterministic facts, each shown inline on the line and counted on its slice. They have no tier and no score,
and they never reorder anything.

A flag's identity is (kind, member, normalised line). That identity lets "since my last look" show a flag as
**Fixed** or **New**.

| Flag | Detection |
|---|---|
| Weakened tests | test method deleted; `[Fact(Skip=…)]`, `[Ignore]`, `[Skip]` added; asserts removed with no replacement; an assert made vacuous (`Assert.True(true)`, expected value replaced with the actual); `.only`/`xit` in JS tests |
| Antiforgery off | `[IgnoreAntiforgeryToken]` added; `asp-antiforgery="false"`; `IgnoreAntiforgeryTokenAttribute` added in `Program.cs` conventions; a jQuery POST that sends neither a serialised form nor a `RequestVerificationToken` header |
| Authorisation loosened | `AuthorizeFolder`/`AuthorizePage` removed, `AllowAnonymousTo*` added, `FallbackPolicy` changed (`Program.cs`); `[Authorize]` removed from a `PageModel` or controller; `[AllowAnonymous]` added |
| Over-posting | a new property becomes bindable (on a `[BindProperty]` model or an entity bound directly) |
| Guard or validation removed | data-annotation attribute removed; `ModelState.IsValid` check removed; a null or argument guard removed with no `ThrowIfNull`, `?.` or `??` replacing it on the same expression |
| Raw output | `@Html.Raw`, `new HtmlString(`, and jQuery `.html(`, `.append(` or `$(…)` built by concatenation |
| Raw SQL | `FromSqlRaw`/`ExecuteSqlRaw` with interpolation or concatenation |
| Query safety | `IgnoreQueryFilters()` added |
| Swallowed errors | an empty `catch`, or a `catch` that neither logs nor rethrows; an empty jQuery `.fail(…)` |
| Warnings silenced | `#pragma warning disable`, `[SuppressMessage]`, analyser severity lowered in `.editorconfig` |
| Dependencies and build | NuGet package added or upgraded; new `<script src>` to a CDN; `.csproj`/`Directory.Build.*` changes other than package versions; pipeline YAML |
| Security config | CORS, cookie, HTTPS/HSTS or authentication options changed in `Program.cs` or `appsettings*.json` (`appsettings` edits elsewhere are not flagged) |

Flag text says only what its detector found. Cross-references like "Notes are typed in by users" appear only
when a detector produces them.

### Anonymized slicing report

The slicer has to be tuned on work changes whose code, names and logs may never leave work. So the review screen can
export a report of the *shape* of the repository, the change and the slicer's result, which you read in full and can
then hand to someone (or an assistant) who never sees the code.

- **Where:** the command palette's "Export anonymized slicing report…", for a pull request or a local branch. The
  engine builds the report (`GetSlicingReport`), checks it, and the app shows all of it in a card. Only **Save…**
  writes it, to a file you pick. Nothing goes over the network.
- **What it holds** (one indented JSON file, a few plain summary lines at the top):
  - the outcome (sliced, or the fallback's class: no entry point, over budget, failed) and each step's time and
    file count (index, links, slicing; whether the slices came from the cache);
  - the change: files, changed / open / folded lines by change kind, extension, role and folder depth, and the
    changed files the index doesn't read;
  - the repository's conventions as counts: files by extension; pages, page models, areas, partials, layouts, view
    components, tag helpers; how scripts are loaded (a tag in a page, a partial, another view, the layout,
    `asp-src-include`, after `@section Scripts`, written by C#); class, interface, wrapped and external injection,
    and interfaces by number of implementations; ids by how many views declare them;
  - links by `EdgeKind`, possible links by the class of their reason, links among changed files by kind;
  - diagnostics: open lines by group (feature, Shared, Group, Unlinked used / unused, Supporting, Deleted,
    Mechanical only) and the share outside feature slices; leftover files by extension and role; one-file,
    oversize (over 15 files) and test-seeded slices; files in more than one slice and the lines repeated; links
    among leftovers and from leftovers to feature slices by kind, with the connected groups; "nothing uses it"
    files a changed file links to; files per handler section kind;
  - every slice (kind, seed kind, sections; which supporting group it is, or pages read together; its caption as
    a class; the shared groups it uses and, for a shared group, how many slices use it) and its files (stand-in, extension, role, test or not, change kind,
    changed / open / folded lines, why it is there as an edge kind, section, changed-member count, outside callers,
    the other slices holding it), and the links among changed files, stand-in → stand-in with their kind.
- **What it keeps and drops.** Files become `F1`…, slices `S1`…, handler sections `H1`…, folder segments `d1`…
  (the same segment gets the same stand-in, and a `.Tests` suffix is kept), anything else `V1`…. Numbers are handed
  out in a random order per report; no hashes, which a dictionary could reverse for short names. Kept as they are:
  extensions, roles, kinds, and an allowlist in `ReportAllowlist.cs` of framework folder names (`Pages`, `Areas`,
  `Shared`, `wwwroot`, `Services`…), file names (`_Layout`, `_ViewStart`, `_ViewImports`, `Program`, `Index`…) and
  handler verbs. The slicer's reasons are reduced to their edge kind or a fixed class and never copied. Slice and
  file fields a later slicer adds come through as numbers, kinds and stand-ins.
- **Leak check, on every export.** The report is refused, and the card says which JSON field and word were at fault
  (on screen only), if (1) any name-like token of the index or the change (types, members, namespaces, file and
  folder names, ids, routes, script and view references, slice titles) or of the target (owner, repository,
  branches, title, author, commit messages, clone path) appears outside the allowlist, or (2) any word in the report
  is not a report word, an allowlisted name, a stand-in or a number.

## What gets cut

In place, on a branch:

- **Projects:** `Lumen.Agents`, `Lumen.Jev`, `Lumen.Models` and their test projects; `GitAgentWorktreeFactory`.
- **Proto RPCs:**
  - `SetOpenRouterKey`, `RemoveOpenRouterKey`, `SetCloudflareCredentials`, `RemoveCloudflareCredentials`
  - `UpdateConnectionSettings`, `GetConnections`
  - `StartWalkthrough`, `SetReviewPointState`, `SetTriageGroupAcknowledged`
  - `PostReviewCommentRequest.review_point_id`
  - the `Tier` fields, replaced by `Fold` plus reason
- **Engine:** walkthroughs, investigation coordinator, connections command and probe, Cloud AI and JEV settings,
  review-point pipeline and `RuleBasedAttentionPolicy`. Bump `TriageRunner.ClassifierVersion` so cached triage
  JSON with tiers is recomputed.
- **Analysis:** `PeerPatternDetector`, `PeerDeviationExplainer`, tier assignment and summary text, and
  `ReviewSensitivity` and its presets. Keep the classifiers and `mechanical_paths`. Red flags get their own
  detector interface; the review-point `IChangeDetector`/`Candidate` types go.
- **Domain:** `Walkthroughs.cs` goes, after `FileLink`/`LinkKind` move to their own file (the new resolver uses
  them).
- **Storage:** a forward migration that drops `AttentionEvaluations`, `Investigations`, `Walkthroughs` and
  `ReviewInteractions`, and re-keys tables on review target.
- **App:**
  - Connections section, `CloudLimitsView`, `DailyUsageMeter`
  - walkthrough, `ReviewCardView`, `ExamineView`, `ReviewTrayView`
  - Review plan pane and `ReviewPlan`, tier heat in the file tree
  - Map tab (`Lumen.App/Map`, `MapViewModel`, `PullRequestViewModel.Map.cs`; move its since-last-look logic out
    first)
  - Review settings that only tune peer patterns
- **Settings:** drop unknown keys from `settings.json`; delete stored credentials for removed services.
- **Docs:** README sections on AI, JEV and the Map; mark `docs/review-triage-plan.md` and `docs/map.md` as
  superseded.

Kept: the inbox, PR conversation/commits/checks, threads, comments, pending review, split view, find, command
palette, the Gauge UI, `Lumen.Roslyn/Triage/*` classifiers, `RepositoryTypeIndex` (extended), storage, and the
fixture replay and capture tooling.

## UI

The mockups show five screens. Changes the review asked for (all built in the app except *Copy comments*; see
`docs/screenshots/overhaul/` for the running app):

- **Right pane** collapsible, and off by default below about 1400px wide. Even when collapsed, the flag list
  stays reachable from the slice header.
- **Fold label** reads "Boilerplate · Not verified". The bar segments for to-read, boilerplate and mechanical
  must reach 3:1 contrast against each other.
- **Inbox:** show "4,212 changed" alone until a review has been analysed. When the head has moved since
  analysis, mark the "to read" figure as out of date.
- **"Mechanical only"** lists groups ("rename `GetOrder` → `GetOrderAsync`, 12 sites"), not files.
- **Unlinked** shows its two groups (used outside this change, nothing uses it).
- **Deleted** has its own group after "Across slices", and is marked reviewed like any slice.
- **"Since my last look"** gets a state for rewritten history.
- **Keys** to be rechecked against existing bindings (`F`, `L`, `K` and `Space` are taken). Add previous file,
  previous flag, "open all folds in slice", and comment.
- **Local branches:** *Copy comments* copies them as a list to hand back to the agent. This came from the
  mockups and still needs your OK.

## Plan

Each phase ends green (`dotnet build` + `dotnet test`) with screenshots for anything visible, and lands on
`integration/overhaul` via its own branch. Nothing reaches `main` or GitHub without a go-ahead.

Test count: **672** before the overhaul; 406 after Phase 1 (the cut removed whole projects and their tests); 422
after Phase 2; 457 after Phase 4; 483 after Phase 5; 567 after Phases 6 and 7; **574** at the end. Opt-in tests
(`LUMEN_LIVE_*`, `LUMEN_GOLDEN_*`, the sweeps and recorders) return early unless their variables are set.

### Phase 0: Fixture and answer key

- [x] Synthetic .NET 10 Razor Pages + jQuery app as the base commit, under `tests/fixtures/razor-pages-app/`. It
      should include:
      - Areas, partials with their own small JS files, a tag helper with its own JS, and a view component
      - `?handler=` AJAX
      - EF Core
      - services injected both as classes and through interfaces
      - a test project
- [x] A large AI-style change on top (40+ files, 3,000+ lines): several features at once, new DTOs, DI
      registrations, mapping code, a few proven-mechanical changes, and planted flags written for Razor Pages
      (`[IgnoreAntiforgeryToken]` added, a removed `AuthorizeFolder`, a new bindable `IsAdmin`, a skipped test, a
      vendored jQuery plugin, an unrelated rewrite).
- [x] Deliberate near-misses:
      - duplicate `EditModel` names in different folders
      - an interface with two implementations
      - a `Url.Page` built from variables
      - a shared site-wide script
      - a DTO with one initialiser
      - a mapping block with one `Ignore`
- [x] **The answer key is written before Phase 3, by a separate agent that never sees the slicer.** It covers
      the expected slices (files and members), what may fold, and every planted flag.
- [x] Record it as both a PR-shaped and a local-branch fixture.
- [x] Baseline: changed lines, and lines left after mechanical folding alone.

**Results.** The change is 75 files and 3,097 changed lines (+2,949/−148). The answer key (written by a separate
agent, committed in `93c0bf6` before Phase 3 began) expects 2,404 lines left after mechanical folding alone; the
triage leaves 2,424 (it proves 673 lines mechanical where the key allows 693, so it errs towards showing more). The
key lists 9 page slices, Shared, both Unlinked groups and Mechanical only; 7 boilerplate regions and 11 must-not-fold
regions; 18 planted flags, 10 near-misses that must not flag, and 4 debatable flags left out of scoring.
`RazorPagesFixtureRecorder` (opt-in, `LUMEN_RECORD_RAZOR`) records it through the real engine with no network as
`tests/fixtures/razor-pages-app-pr` (contoso/shop#42) and `tests/fixtures/razor-pages-app-local` (the branch
reviewed locally after a follow-up commit, with `since.json`), and writes the inbox's local-branches entry.

### Phase 1: Strip back

- [x] Delete everything in the cut list; regenerate the proto; storage migration; classifier version bump.
- [x] Replace `Tier` with `Fold` + reason; `DiffFolds` keeps "proven but stays open".
- [x] README and docs updated. Test count recorded before and after.

**Results.** 208 files changed, 20,696 lines removed. Migration 5 drops `AttentionEvaluations`,
`Investigations`, `Walkthroughs` and `ReviewInteractions`, re-keys triage and visits on review target (copying old
visits as `pr:owner/repo#n`) and adds `Marks`. Unknown `settings.json` keys are dropped on load, and the stored
OpenRouter and Cloudflare credentials are deleted on engine start. Tests: 672 → 406. One deliberate exception to
the cut list: `ReviewTrayView` (the pending review and Submit) stays — see the decisions log.

### Phase 2: Review targets and local input

- [x] A `ReviewTarget` key (PR, or clone + base + head kind) through the domain, engine and storage.
- [x] Local sessions read through `git show` and private-index snapshots of the working tree. Tests prove the
      user's working tree and index are untouched.
- [x] App: a "Local branches" section on the inbox home screen, "Open local branch" from the go-to box, posting
      controls hidden.

**Results.** Committed content is read with batched `git cat-file --batch`; the working tree is snapshotted through
a private `GIT_INDEX_FILE` under the data directory (`add -A`, `write-tree`, `commit-tree` with fixed dates, so an
unchanged tree gives the same commit). `GitLocalRepositoriesTests` compare the clone's index, `HEAD`, refs and
`git status` before and after. Posting RPCs refuse a local session. Tests: 406 → 422.

### Phase 3: Link resolver

- [x] Repo-wide index with qualified names and member nodes, built incrementally and cached per commit.
- [x] C# edges: constructor injection (class, interface → single implementation, `IEnumerable<T>` as a possible
      link), `[FromServices]`, `DbContext` sets, entity use.
- [x] `.cshtml` reader: pairing, `@page` routes, `@model`, partials, view components, tag helpers, layouts,
      scripts, `asp-page`/`asp-page-handler`, `RedirectToPage`/`Url.Page`, form handler → `OnPost{Handler}`.
- [x] JS reader: literal and `Url.Page` AJAX URLs → handlers; `#id` selectors; everything else a possible link.
- [x] WebForms pairing and `<%@ Register %>`.
- [x] Every edge carries a reason. Unit tests for each convention, including the near-misses.

**Results.** 21 resolver tests cover each convention and the near-misses (duplicate `EditModel`s resolve by
folder, the two-implementation interface and the variable `Url.Page` become possible links, the site-wide script
never joins a page). Parsed files are cached by content hash, so a second index re-parses only what changed.

### Phase 4: Slices, engine and app

- [x] Seeds, growth with a depth cap, Shared, Unlinked (two groups), handler sub-sections, reading order.
- [x] Engine and proto: slices, edges, possible links and folds over the stream. Cached per (head, merge-base,
      slicer version).
- [x] Time budget: on a 60-file PR, files show at once and slices arrive within an agreed limit (measured on
      the fixture). Falls back to the file list when the budget is exceeded or slicing fails.
- [x] App: a slice list as the default left pane (file tree one toggle away), one slice at a time, "why this
      file is here" on each header, collapsible right pane.
- [ ] **Done when:**
      - [x] slice membership reaches agreed precision and recall against the answer key;
      - [x] no slice is over an agreed size;
      - [x] Unlinked + Shared stay under an agreed share of to-read lines;
      - [x] andrew-crm#58 replays without regressions;
      - [ ] **you have run it on a real work PR at work and reported where slices looked wrong** (nothing leaves
        work), and those cases are fixed or recorded. *Pending: yours to do.*

**Results.** Targets were set at the start of Phase 4, before tuning, and are enforced by `SliceEvaluationTests`:
file-level precision and recall ≥ 85%, no feature slice over 15 files, Unlinked + Shared ≤ 35% of the lines to read.
Your OK on them is still wanted.

| Measure (fixture vs answer key) | Target | Result |
|---|---|---|
| File precision | ≥ 85% | **97.5%** (78/80) |
| File recall | ≥ 85% | **98.7%** (78/79) |
| Member precision | — | 69.4% (68/98) |
| Member recall | — | 97.1% (68/70) |
| Largest feature slice | ≤ 15 files | **11** files |
| Unlinked + Shared | ≤ 35% | **22.4%** (524 of 2,338 lines to read) |

- The one file-level disagreement: `OrderSummaryDto.cs`. The key puts it in Shared; the slicer keeps it in the
  BulkEdit and Dashboard slices, because only two slices use it and Shared starts at three (see the decisions log).
- Member precision is low by convention, not by placement: all 30 extra members are in files that are correctly in
  their slice. The slicer lists every changed member of a file (including test helpers such as `CreateDb`,
  interface members, new data types, and each member of the wholly new `CartService`); the key lists fewer.
- Timing (engine, fixture as a local branch): files after 191–285 ms, slices after 0.6–1.4 s (the slicer itself
  12–283 ms, the rest is indexing the repository); the engine test fails above 3 s. Slicing runs in the background
  after the diff, folds and red flags are published, with a 10-minute safety net before falling back to the file
  list (it was 20 s; raised for large work PRs). While it runs, the file list shows "Building feature slices" with
  the engine's current step and a running clock.
- Scale (generated repository, `LUMEN_SLICE_BENCH`; Razor pages, controllers, a service per area, one DbContext,
  shared partials and scripts, common ids like `#grid`, a 3 MB minified vendor script): a large work PR ran past the
  10-minute budget. Measured causes, each fixed and tested: an id declared in many views linked every script selecting
  it to every such view (52,809 links became 7.7 million at 14,000 files); the slicer scanned all links once per slice;
  interface implementations, partials, tag helpers, view components, script paths, page routes and `@model` types were
  each found by scanning the whole repository per use. After: 14,400 files slice in 3.7 s (was 17 s, quadratic),
  57,600 in 5.4 s, 115,000 in 11 s (index 4.9 s, links 5.5 s, slices 0.9 s). Files are read and parsed in parallel;
  `*.min.js` and files over 2 MB aren't read for links. Slicing progress shows file counts and each step's time, and
  a fallback says which step it stopped in.
- andrew-crm#58 (60 files) replayed locally through the engine (`LUMEN_SLICE_REPLAY`, local git only): files after
  346 ms, slicing done after 4.9 s (slicer 2.4 s), no fallback; 11 feature slices (5 pages and 6 seeded by test
  classes whose subject no page reaches), Shared 8 files, Unlinked 1 + 5, Mechanical only 14. The recorded #58
  session still replays in the app, and every app test that uses it passes.

### Phase 8: Grouping (slicer/4, 2026-12-07)

The fixture hid most of slicing's problems, because nearly everything in it sits under a changed page. Running the
slicer on real changes showed them: 40 andrew-crm changes of 12 or more files (each first-parent commit on
`origin/main`), 39,822 lines to read.

| Measure, 40 real changes | slicer/3 | slicer/4 |
|---|---|---|
| Files listed in two slices | 117 | **0** |
| Lines in Unlinked | 8,951 (281 files) | **355** (16 files) |
| "Nothing uses it" files a changed file uses | 12 | **0** |
| One-file feature slices | 55 of 154 | 22 of 95 |
| Slices seeded by a test class | 32 | 0 |
| Changes that fell back to the file list | 0 | 0 |

Where the lines to read now sit: feature slices 51.5%, shared groups 25.6% (48 groups), groups with no changed
entry point 5.9% (16 groups), supporting groups 15.9% (224 files, mostly docs, config and site-wide CSS),
Unlinked 0.9%.

Before and after in the app, for a markup change across 22 pages (25 slices become 12) and for a service two
pages share (its 67 lines were counted in both slices, so "lines left" said 796 for a 729-line change):
`docs/screenshots/overhaul/slicer4-markup-change-before.png` / `-after.png` and
`slicer4-shared-service-before.png` / `-after.png`.

- [x] One home per file; shared groups, named and saying who uses them; groups for code with no changed entry
      point; supporting groups; pages that changed only themselves read together; tests placed once.
- [x] Links (three investigations, each measured on real changes and with near-miss tests):
      - **C#.** A name in a body only resolves to a type the file can see (its namespace, a `using`, or written
        with its namespace): `Activity.Current` was being read as the repository's `Activity` entity. A member,
        local, label or right-hand side of a member access named like a type is not that type. A partial class
        is one type, and every file of it is linked. Handlers and controller actions link to the services they
        call through fields (`_orders.Save()`), which is what makes handler sections work. An integration test
        tests the pages it requests.
      - **Razor.** Views link to their layout, `_ViewStart` and `_ViewImports` (shown, never membership), to the
        C# types their code names (`@Icons.Render(…)`), to tag helpers that target an attribute, and to every
        file of a partial page model. Partials resolve along Razor's search path. A form in a partial links to
        the handler that receives it. WebForms code-behind, controls and scripts resolve by path, not by a
        matching file name anywhere in the repository.
      - **Scripts and styles.** ES module imports, `import()` and `require`; ids from `getElementById`,
        compound selectors, traversals and delegated events; a shared script's id selectors no longer pull other
        pages into a slice; a URL built at run time is a pattern that only suggests handlers; namespace members
        and jQuery plugins one script defines. Stylesheets are read (`.css`, `.scss`, `.sass`, `.less`):
        `@use` / `@forward` / `@import`, a compiled `.css` and its source, `bundleconfig.json` and
        `compilerconfig.json` outputs, and `X.cshtml.css` / `X.cshtml.js` beside their view.
- [x] Fixed on the way: a test-seeded slice listed one file once per link; "nothing uses it" ignored changed
      callers; a change with only deletions fell back before its Deleted slice.
- [x] The app: headings *Pages*, *Shared code*, *No changed entry point*, *Supporting files*, *Deleted*,
      *Nothing to read*; each group's caption in the slicer's words; a slice's header names the shared groups it
      also uses.
- [ ] **Run it on real work PRs and export the anonymized report**, so what is still wrong there can be seen
      without the code leaving work. *Yours to do.*

**Results.**

- Fixture against the answer key, read with one home per file (a file the key lists in two slices is expected
  in a shared group; its Unlinked files, which it doubts itself for host and config files, anywhere outside the
  feature slices): file precision and recall **98.7%** (74/75), member precision 82.7%, member recall 95.7%,
  largest feature slice 11 files, 25.9% of the lines to read outside feature slices. The one difference:
  `CartService.cs`, proven mechanical, which the key puts in the Checkout slice. It also declares a type the
  shared order service uses, so it is shared, and a proven-mechanical file never makes a shared group.
- Scale (`LUMEN_SLICE_BENCH=1500`, 16,520 files, 141 changed): index 0.8 s, links 0.6 s, slices under 0.1 s.
- Tests: **701**, all passing (442 analysis, 76 engine, 109 app, 32 repository, 29 GitHub, 13 storage). Before
  this, on a Windows checkout with `core.autocrlf=true`, 17 triage and red-flag tests failed, on `main` as well:
  their raw-string inputs picked up CRLF. `.gitattributes` now keeps test sources LF.

Not done, and why:

- **Placing part of a file.** `Program.cs`, a DbContext or an `Entities.cs` holding every entity still go where
  the file goes. Showing a file's hunks in different slices needs the diff view to show part of a file per
  slice. `Program.cs` says, per registration, which slice it belongs with.
- **A theme group for one edit repeated across pages** (the Razor investigation found two rules that cover 40
  of 50 one-file page slices: a changed `class` that the same change's CSS adds or removes, and the same line
  changed the same way in three or more files). Pages are read together by folder instead.
- **`class` and `data-*` attributes as links between views, scripts and styles.** Measured as strong signals
  (82% of the `data-*` names scripts read are declared in one view), not built: the Razor reader does not
  capture them yet.
- TypeScript sources, gulp / webpack / vite configs, MVC `Views/{Controller}/{Action}` to actions, display and
  editor templates.

### Phase 5: Boilerplate folding

- [x] The listed shapes only, each with near-miss tests (an initialiser, a computed getter, `SupportsGet`, a
      mapping `Ignore`, a registration inside an `if`, a mock `Setup` in arrange).
- [x] Bindable properties never fold; flagged regions never fold.
- [x] A hand-read sweep of every boilerplate fold on the fixture and a commit history. Folds wrongly hiding
      logic or security: **0**, recorded like the Phase 2 mechanical sweep.
- [x] Measured: lines left open by default (target agreed before tuning).

**Results.**

- Fixture: 7 of 7 listed boilerplate regions fold; 0 of 11 must-not-fold regions fold. Of 3,097 changed lines,
  673 fold as mechanical, 86 as boilerplate, and **2,338 (75.5%) stay open** by default. No target for this was
  agreed with you before tuning, so this is a measurement, not a pass against a target.
- Every fold on the fixture was read by hand (7 folds): 0 wrong.
- andrew-crm, last 120 non-merge commits (`LUMEN_TRIAGE_SWEEP`, local clone): the first pass folded 36 regions
  (169 lines). Reading them found three shapes that hid more than boilerplate, now fixed and tested: a registration
  run that spanned new method headers, assignments copying bound input onto an entity or a parameter (where
  over-posting lives), and test arranges that pass lambdas. The second pass folds 30 regions (105 lines: 27
  registration runs and 3 DTOs), all read by hand: **0 folds wrongly hiding logic or security**.
- Bindable models, entities, handler parameters, request-handler classes and anything conditional never fold; any
  fold that contains a red flag opens and says so.

### Phase 6: Tracking

- [x] Member and file fingerprints on normalised changed lines; slice "reviewed" worked out from them.
- [x] "Mark reviewed" shows open flags and folds not yet opened; a second press confirms.
- [x] GitHub Viewed sync when every slice a file belongs to is reviewed.
- [x] Since-my-last-look per file against its merge-base, with the rewritten-history fallback.
- [x] Progress: "4 of 9 slices reviewed, 2 changed since you marked them".

**Results.** `EngineTrackingTests` run end to end on the fixture as a local branch: marks store each unit's
fingerprint; a push that changes one file of a reviewed slice clears only that file (the inbox's slices reviewed goes
1 → 0); a rebase onto a newer `main` lists **0** files in since-my-last-look; amending the head and pruning the old
commit falls back to fingerprints, says history was rewritten, and lists only the amended file; Fixed / New flags
come through. Viewed sync is tested on `Tracking.FilesNowReviewed` (a file shared by two slices ticks only when both
are reviewed; a mark on an old fingerprint never counts). App tests cover "1 fold not opened" and the second press.

### Phase 7: Red flags

- [x] One detector per row of the table, each with tests including near-misses (a guard converted to `?.`,
      catch-and-log, `appsettings` edits outside security config).
- [x] Flag identity, and Fixed/New in since-my-last-look.
- [x] A safety sweep on the fixture and a commit history: every flag read by hand, false positives recorded.

**Results.**

- Fixture: **18 of 18** planted flags found (recall 100%), **0** extra flags (precision 100%, debatable flags left
  out), **0 of 10** near-misses flagged. No fold hides a flag. The local fixture's follow-up commit shows 2 flags
  Fixed and 1 New.
- andrew-crm, last 120 non-merge commits, every flag read by hand. The first pass raised 614 flags. The false
  positives it showed, each now fixed and tested: an `@Html.Raw` mentioned in a doc comment; null checks that fill
  the value in rather than guard; guards removed with the whole member, file, or variable they guarded, or moved
  word for word into another changed file; a negated `Try…(out var x)` replacing a null check; catches that pass the
  exception on (`ex.Message`), and filtered retry catches inside loops; `IgnoreQueryFilters()` in test code.
- After the fixes: 323 flags (Query safety 104, Dependencies and build 95, Weakened tests 35, Swallowed errors 32,
  Over-posting 19, Authorisation loosened 14, Raw output 10, Security config 8, Antiforgery off 3, Guard removed 2,
  Warnings silenced 1). On reading, all 323 match their row's rule. Some are correct but low value: `@Html.Raw` of
  sanitised HTML (6), `catch { return "unconfigured"; }` helpers, `SupportsGet` filter properties on existing
  pages, and tests deleted along with the AI features they tested (about 33).

## Decisions log

All answered 2026-11-27:

- **Framework:** .NET 10 Razor Pages first, WebForms second.
- **Fixture:** synthetic, with the answer key written first by a separate agent. Before slicing is called done,
  you run it on real work PRs at work.
- **Home screen:** the inbox, with a Local branches section.
- **Local input:** includes uncommitted changes. Read-only on the clone.
- **DI:** both class and interface injection are used at work.
- **JS:** one script per page, plus many small scripts for partials and tag helpers. The setup is custom, so
  linking stays generic and best-effort.
- **Viewed sync:** slice marks tick GitHub's Viewed boxes.
- **Bindable properties:** always visible, never folded.

Made during implementation (2026-11-27), for your review:

- **Pending review kept.** `ReviewTrayView` (pending comments and Submit) stays, though the cut list names it:
  without it a PR review could not be submitted from the app. Only its tier and review-point parts went.
- **Shared threshold 3.** A file joins Shared when three or more slices reach it. Growth stops at Shared code, and
  a file reached only through Shared code is not pulled into a slice. This is why `OrderSummaryDto.cs` (two slices)
  stays in its slices where the key has Shared.
- **Member convention.** A file in a slice lists its changed members; a wholly new data type is listed as the type,
  a constructor as `Type.Type`, and members of new types with behaviour one by one.
- **Keys** (rechecked against the existing bindings): `J`/`K` slice, `.`/`,` file in reading order, `G`/`Shift+G`
  flag, `O` file folds, `Shift+O` slice folds, `M` mark reviewed, `U` since my last look, `T` slices/files, `I` right
  pane, `C` comment on the current change. `R`, `N`, `]`/`[`, `S`, `W`, `X`, `Ctrl+F` and `Ctrl+K` keep their meanings.
- **One file at a time.** The centre shows one file of the slice in reading order, with "why this file is here"
  above it, rather than the whole slice stacked.
- **Red flags run with triage.** They read the same sources, are cached with the triage per head, and open any fold
  they sit in before the triage is published.
- **Test code and two flags.** Query safety and raw SQL do not read test code: it never serves a request.

Made for slicer/4 (2026-12-07), for your review:

- **A file two slices use is shared, not shown in both.** The answer key lists such files in both slices; it is
  read as expecting them in a shared group.
- **Pages stay first in the list.** Shared code comes after them, and each page names the shared groups it uses.
- **Pages that changed only themselves are read together by folder**, up to 150 lines to read each
  (`SlicerOptions.ThinPageLines`).
- **A proven-mechanical file never makes a shared group**; if two slices reach it, it is listed under Mechanical
  only.
- **Test sources are kept LF** (`.gitattributes`), so the tests pass on a Windows checkout.

Made for the anonymized slicing report (2026-12-07), for your review:

- **Folder structure kept as depth plus allowlisted names.** Other folder names are stand-ins, consistent within a
  report, so "these pages share a folder" survives but the folder's name does not.
- **Allowlisted file names kept.** `Index`, `Default`, `Error`, `_Layout` and the like appear as they are, since
  routing and slicing rules depend on them.
- **Section counts read the views again.** `@section Scripts` isn't in the index, so the export reads the views'
  text once and keeps only the counts.

## Open questions

- Is three slices the right threshold for Shared? Tune on the fixture. *Answered by slicer/4: two. At three, a
  file two slices used was shown in both (117 repeats across 40 real changes). Every file now has one home.*
- Shared code is listed after the pages, each page's header naming the shared groups it uses. Reading shared
  code first would match the reading order inside a slice (dependencies first). *Left as it was (the first page
  opens first); it is one sort key to change.*
- Copy comments for local branches (from the mockups): keep? *Not built; waiting on your OK.*
