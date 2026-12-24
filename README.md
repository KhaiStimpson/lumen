<p align="center"><img src="docs/brand/sagaro-lockup.svg" alt="Sagaro" width="300"></p>

# Sagaro Review

[![Proudly Vibe Coded - Neon Flame](https://vibecoded.fyi/badges/flat/main/proudly-vibe-coded-neon-flame.svg)](https://vibecoded.fyi/)

**Which parts of this pull request need a closer look?** Review groups changes by feature so you can read a Razor page, its handler and the code it calls together, or a React page down to the .NET endpoint behind it. It folds edits it can prove are mechanical and flags lines worth checking.

The analysis runs locally without an AI service. Review reads project files and Git objects without building or restoring the code under review.

[Review on Sagaro](https://sagaro.stimpson.dev/review/) · [Download for Windows x64](https://github.com/KhaiStimpson/lumen/releases/latest) · [Keyboard shortcuts](#keyboard) · [Build from source](#build-from-source)

![Feature slices: the Orders / Edit page with its files in reading order, and the right pane](docs/screenshots/readme/slices-dark.png)

## Open your first review

1. Download the portable ZIP from the [latest release](https://github.com/KhaiStimpson/lumen/releases/latest) and extract the whole folder. The .NET runtime is included.
2. Install Git and the GitHub CLI, then sign in with `gh auth login`.
3. Run `Lumen.exe`. Pick a pull request from the inbox or press `Ctrl+K` and paste a GitHub pull request URL.
4. Open a feature slice and place the caret on a changed method. Press `D` to see its callers in the **Dossier**, including callers the author left untouched. Press `R` to review pending comments before submitting them.

For a read-only review before there's a pull request, paste a local clone's path into the same box. Review leaves your working tree and Git index alone.

## Inside a review

Read the conversation, commits and checks alongside the diff. Select one or more lines to draft a comment or suggestion. What you haven't sent yet stays when you reload; if its line is gone, the text moves to the Conversation's comment box. When you're ready, submit the review as **Comment**, **Approve** or **Request changes**.

Use **Peek definition** (`Alt+F12`) or **Find all references** to follow a symbol without losing your place. On a removed line, Review looks up the symbol in the base revision.

| | |
|---|---|
| ![A red flag written next to the line it is about](docs/screenshots/readme/red-flag-dark.png) | ![The inbox workbench: views and saved views on the left, the filtered list, and an inspector showing the selected pull request's lines to read, slices and red flags](docs/screenshots/readme/inbox-dark.png) |
| A red flag, next to the line it is about | The inbox: filter, saved views and a look inside before opening |
| ![Peek definition in a card under the line](docs/screenshots/readme/peek-definition-dark.png) | ![Quick info on a method declared in this change](docs/screenshots/readme/quick-info-dark.png) |
| Peek definition (`Alt+F12`) | Quick info: signature, and whether this change declares it |
| ![A Razor partial link with a preview of its target](docs/screenshots/readme/razor-link-light.png) | ![Quick info on a removed line, read against the merge-base](docs/screenshots/readme/base-side-dark.png) |
| Views navigate: a partial, with why it links (light theme) | Removed lines are read against the merge-base |

![Find all references: grouped by file, filtered in and outside this change](docs/screenshots/readme/find-references-dark.png)

## Build from source

To build the Windows app, install the .NET 10 SDK specified in [global.json](global.json). From the repository root, try the bundled Razor Pages pull request offline.

```powershell
dotnet build Lumen.slnx
./src/Lumen.App/bin/Debug/net10.0/Lumen.exe --fixture tests/fixtures/razor-pages-app-pr --pr contoso/shop#42
```

For a live review, use Git and an authenticated GitHub CLI and replace the example URL with your pull request.

```powershell
./src/Lumen.App/bin/Debug/net10.0/Lumen.exe --pr https://github.com/owner/repo/pull/123
```

Or start `Lumen.exe` with no arguments: the home screen is the **inbox**, a triage workbench: review requested, your
own, watched repositories and local branches in one list, with unread and new-since-your-last-visit marks, refreshed in
the background. A filter field narrows it (see [Inbox filters](#inbox-filters)), and the inspector on the right shows
what is inside the selected pull request before you open it: the lines to read, its slices, red flags and checks.
Paste a pull request URL (or `owner/repo#123`) into the filter field or the go-to box (`Ctrl+K`) to open anything else. A clone's folder opens it as a local branch: `C:\work\shop` (working tree
against the default branch), `C:\work\shop@feature/x` or `C:\work\shop@feature/x..develop`; it is read with
`git show` and a private index, so your working tree and index are never touched. Repositories to watch beyond your own requests are under **Settings → Inbox**.

The app starts the review engine (`engine/Lumen.Engine.exe` next to it) as a separate process and talks to it
over a per-user named pipe with gRPC. The engine keeps a blobless clone per repository under
`%LOCALAPPDATA%\Sagaro\Review\repos` and reads pull requests straight from it: nothing in a pull request is checked out, built or run. It exits when the app does. Engine logs: `%LOCALAPPDATA%\Sagaro\Review\logs\engine.log`.

Earlier versions kept their data in `%LOCALAPPDATA%\Lumen`. Sagaro Review no longer uses it, apart from copying its settings once on the first start; you can delete that folder. Clones, the review history ("Since my last look") and cached results start fresh.

### Useful flags

| Flag | Effect |
|---|---|
| `--pr <url or owner/repo#n>` | Open a pull request on start |
| `--fixture tests/fixtures/razor-pages-app-pr --pr contoso/shop#42` | Replay the synthetic Razor Pages change instead of GitHub (no network), sliced and flagged |
| `--fixture tests/fixtures/razor-pages-app-local` | The same change as a local branch, after a follow-up commit (open it from the inbox) |
| `--fixture tests/fixtures/contoso-shop-42` | The same change as a pull request under review: inbox, conversation, commits, checks and threads |
| `--reduced-motion` | Reduced-motion equivalents for every transition (also follows the OS setting and Settings → Appearance; `SAGARO_REDUCED_MOTION=1` does the same, and the old `LUMEN_REDUCED_MOTION` still works) |
| `--capture <dir> --capture-script slice,fold,flag,dark` | Render states to PNGs and exit (design review without a human) |

### Settings

**Settings** is a full view: the gear at the foot of the rail, `Ctrl+,`, or **Open settings** in the palette. Back,
`Esc` or `Alt+Left` returns to where you were.

- **Appearance**: theme (System, Light or Dark; the only place the theme changes) and reduced motion (System, On or
  Off).
- **Reading**: code zoom, tab width, member lenses (on or off) and where tests go in the slice list.
- **Inbox**: repositories to watch, whose open pull requests join the inbox.
- **Files**: paths treated as mechanical (folded as proven, like generated code) and paths that never raise a red
  flag, for all repositories or the open pull request's repository.
- **About**: the version and commit, links, and **Copy version info** for bug reports.

All settings live in one file, `%LOCALAPPDATA%\Sagaro\Review\settings.json`: the app's preferences at the top level,
the engine's under `Inbox` and `Review`. A repository's overrides are in
`%LOCALAPPDATA%\Sagaro\Review\review\{owner}\{repo}.json`. Settings from the removed AI features are dropped from
`settings.json` on start, and the credentials they stored in Windows Credential Manager are deleted. A settings change
applies to the next analysis: a **Re-analyse** button appears instead of the open pull request re-running on its own.

### Inbox filters

Type into the inbox's filter field, or press **Filters** beside it for menus that write the same filters (the ones
that are on show as chips in the field). Terms separated by spaces
must all match; commas inside a term are alternatives; a leading `-` excludes. Anything else is free text, matched
against the title, number, branch, author and repository. Filtering runs on the inbox already loaded: nothing is sent.

| Filter | Matches |
|---|---|
| `repo:shop`, `repo:contoso/shop`, `repo:contoso/*` | Repository |
| `author:me`, `-author:dependabot[bot]` | Author |
| `is:unread` `new` `draft` `mine` `requested` `watched` `local` `stale` `bot` | State |
| `review:awaiting` `approved` `changes` `none` | Review state |
| `checks:failing` `pending` `passing` `none` | Checks |
| `toread:<200`, `changed:>5000`, `toread:100..500` | Lines to read after folding; changed lines |
| `touches:Orders/` | A changed path or slice title contains it |
| `flags:any`, `flags:raw-sql` | Has a red flag (of a kind) |
| `updated:<7d`, `updated:>30d` | Last activity |

`toread:`, `touches:` and `flags:` need an analysis: pull requests not analysed yet are listed under "Can't tell yet"
rather than hidden. `Ctrl+S` saves the filter as a view in the left rail, with a live count; saved views are kept in
the engine's settings next to the watched repositories. The filter, grouping and sort are remembered.

Inbox keys (also under **Keys** in the status bar): `/` or `Ctrl+F` filter, `Tab` complete a suggestion, `J` / `K`
move, `Enter` open, `1`–`9` open at that slice, `Ctrl+S` save the view, `Esc` clear (text first, then the whole
filter), `Backspace` in an empty field removes the last filter.

### Keyboard

| Key | |
|---|---|
| `J` / `K` | Next / previous slice |
| `.` / `,` | Next / previous file in the slice's reading order (on into the next slice) |
| `A` / `Shift+A` | Next / previous red flag (was `G`, which now starts the view keys) |
| `O` | Open or close the current file's folds |
| `Shift+O` | Open every fold in the slice |
| `M` | Mark the slice reviewed (says what's still open first; press again to confirm) |
| `U` | Since my last look: only what changed since you last opened it. Files whose change was undone are listed under **No longer in this change** |
| `T` | Slices or the file tree |
| `I` | Show or hide the right pane |
| `D` | The Dossier: what the member at the caret touches |
| `P` | Pin the Dossier to the member it is on (again to let it follow the caret) |
| `1`–`9` | Peek at that caller from the Dossier's list under the caret's line (`Enter` goes there, `Esc` closes) |
| `?`, `F1` | Every key, grouped |
| `C` | Comment on the current change (`Ctrl+Enter` adds to the review, `Ctrl+Shift+Enter` posts now) |
| Gutter `+`, drag or shift-click | Comment on a line or a range of lines ("Suggest change" pre-fills a suggestion) |
| `Esc` | Cancel a comment, close find, the submit dialog or the key list, or go from the Review tab back to the Dossier |
| `N` / `Shift+N` | Next / previous review thread |
| `]` / `[` | Next / previous change in the file, then on into the next / previous file |
| `R` | The Review tab: what's still open, your pending comments by slice, the summary (pull requests only) |
| `Ctrl+Enter` | Outside a text box: Submit… (the submit dialog); in it, submit |
| `S` | Split / unified diff |
| `W` | Ignore whitespace |
| `X` | Full file / diff only |
| `Ctrl+F` | Find in diff, starting from the selected text (`Enter` / `Shift+Enter` or `F3` / `Shift+F3` next / previous) |
| `Alt+C` / `Alt+W` / `Alt+E` | In find: match case / whole word / regular expressions |
| `Ctrl+G` | Go to line (head side; `b120` or the Base toggle for the base side); opens the full file when needed |
| `Ctrl+wheel`, `Ctrl+plus` / `Ctrl+minus` / `Ctrl+0` | Zoom the code (50%–300%, remembered; also in Settings) |
| `Ctrl+E`, `W` | Wrap long lines (unified view) |
| `Ctrl+Shift+Down` / `Ctrl+Shift+Up` | Next / previous occurrence of the word at the caret |
| `Ctrl+M`, `M` / `Ctrl+M`, `L` / `Ctrl+M`, `O` | Full file: collapse or expand here / everything / to definitions |
| `F12`, `Ctrl+click` | Go to definition (holding `Ctrl` underlines what can be followed); several definitions open a picker; a framework or package symbol says which assembly it is in |
| `Alt+F12` | Peek definition in a card under the line (`Enter` opens it, `Esc` closes) |
| `Alt+Left` / `Alt+Right`, mouse back / forward | Navigate back / forward through jumps (definitions, go to line, files) and, in the inbox, through the rows selected; also the arrows at the left of the file header |
| `Ctrl+K`, `Ctrl+I`, or rest the pointer | Quick info: signature, documentation, and whether this change declares it |
| `Shift+F10`, `Menu`, right-click | Code menu: go to / peek definition, quick info, copy, go to line, find all references, go to implementation, callers, go to base |
| `Shift+F12` | Find all references: a panel under the code, grouped by file (changed files first), filtered all / in this change / outside it |
| `F8` / `Shift+F8` | Next / previous result, from anywhere (arrows and `Enter` in the panel; `Esc` closes it) |
| `Ctrl+F12` | Go to implementation (one goes straight there, several open the panel) |
| `Ctrl+K`, `Ctrl+T` | Callers of the symbol at the caret |
| `Alt+Home` | Go to base (base types, interfaces, overridden and implemented members) |
| `Ctrl+T` | Go to symbol: the palette's `@` mode searches the review's types and members (camel humps: `GIFP`) |
| `Ctrl+F2` | File outline under the header's outline button (type to filter; `Enter` goes) |
| `Alt+2` | References of the changed member at the caret (its lens) |
| `Ctrl+K`, `F` | Command palette: views, files, pull requests, commands (`>` commands, `#` pull requests, `@` symbols); `Ctrl+K` again closes it |
| `G` then `I`, `S`, `F`, `C`, `K`, `B` | Go to the Inbox, Slices, Files, Commits, Checks or Feedback (the second key within 1.2 s; not while typing) |
| `Ctrl+,` | Settings |
| `F6` / `Shift+F6` | Next / previous pane: rail, list, code, inspector |
| `Shift+F` | Feedback, on the review thread at the caret (or the first comment waiting); again, back to Review where you left it |
| In Feedback: `J` / `K` | Next / previous comment |
| In Feedback: `R`, `E` | Reply (`Ctrl+Enter` sends; on your own pull request it queues the reply and resolves the thread when the replies post) / resolve |
| In Feedback: `Enter` | The comment's line in Review |
| In Feedback: `Ctrl+F`, `Esc` | Filter the comments (`reviewer:`, `label:`, `file:` and words) / clear the filter |

C# is coloured by the engine's symbols (types, methods, parameters, locals… as Visual Studio colours them) once they
load; until then, and for other files, TextMate colours it. A definition outside the change opens read-only in the
centre with a "Not part of this change" banner; one inside it opens on its diff, and says so when this change edits it.
The status line says how far symbols have loaded ("No symbols" when a file has none: its tooltip says why).
A review you have left lets its symbols go after a few minutes to free memory; going back to it loads them again.

Views, scripts and stylesheets navigate too: a partial, tag helper, `asp-page` / `asp-page-handler`, `<script src>`,
`?handler=` URL, `#id` selector or Sass name goes where it links (hovering says why and shows the target's first lines),
and the C# in a view (`@Model.Order.Number`) is C#. Removed lines are read against the merge-base: their names colour,
hover, find references and go to definition on the base side, and a base location outside the change opens read-only
with a banner saying it is the base.

TypeScript, TSX and JSX navigate by syntax and imports: functions, components, types, props, destructured names and
members whose type is written in the code, through index files, path aliases and workspace packages. A component's
attribute goes to its prop, a `fetch` or axios address to the C# endpoint it calls, and a controller action's
references list those requests. Types aren't worked out, so a member of an inferred type has no answer rather than a
guess, and a search for a member's references says it may miss such uses. A name from a package says which package.

Find all references lists every use with the line, the kind of use in words (reference, call, renders, posts to, model
of, used as tag helper, selects, loads…) and the member around it; a page handler lists the forms and AJAX calls that
reach it. Above each changed type or member a quiet lens says "N references, M outside this change" (click it, or
`Alt+2`); its row is reserved when the file's outline arrives, so the code under the reader doesn't move. The outline
button above the code names the member you are in.

The README's screenshots are in [docs/screenshots/readme](docs/screenshots/readme). The full code area set is not
kept in the repository: `scripts/capture-code-area.sh` renders it, dark and light, with the real engine into
`docs/screenshots/code-area/` (ignored by git).

Above the code, the file header is two rows: the file with its kind, line counts and flags, Changes / Full file and
**Mark reviewed** (`M`); then its place in the reading order (`‹ 2 of 7 ›`), which slice it is in and why, its changes,
**View** and the outline. **View** holds Since last review, Ignore whitespace, Split and Wrap, and counts the ones that
are on. A new file is shown as plain code under a "New file" note: when every line is added, tinting each one says
nothing.

The diff's scrollbar is a map of the file: removed lines on the left, added lines on the right, flags, threads, drafts
and find matches on top. Click a mark to jump to it; hover it to see its lines. A file that was only moved or renamed
shows the path change ("Moved without changes") instead of a diff; a rename with edits shows just the edits.

Inside a replaced line the words that changed are marked (a stronger background and an underline); a line rewritten
end to end is left whole. Tabs are drawn to tab stops (width in Settings). Selecting a word, or resting the caret on
one, outlines its other uses in the file and on the scrollbar map. In the full-file view the chevrons beside the line
numbers collapse types, members, blocks, regions and comments (unrelated to the mechanical-change fold badges), and a
sticky header names the type and member you are reading.

Posting anything always requires an explicit click or key; nothing is sent to GitHub otherwise, and a review stays
pending until you submit it.

### The right pane: Dossier and Review

The **Dossier** (`D`) follows the member the caret is in. It shows how the member's signature compares with the base
(changed, unchanged, or new here / renamed), lists its callers (calls through an interface it implements included),
and says for each whether this pull request changed that call's line, left it alone in a changed file, or is outside it
entirely, and whether you've read it (its file marked reviewed or ticked Viewed). The callers are numbered: `1`–`9`
peeks at one under the caret's line without leaving where you are. When the signature changed and some callers weren't touched, it leads with a **Check** and the call sites;
"Comment with this evidence" opens a composer in the pane that quotes them. Label a comment `Nit`, `Question` or
`Must fix`: the label is written into the comment as bold text, so it reads the same on GitHub. Your pending comments
on the member are listed under it. Between members, or in a view or script, the Dossier shows the slice: its lines to
read and its flags. The file header above the code carries the rest: hover the slice's thin bar for the line counts and
its name for why its files are together. `P` pins it to a member while you look elsewhere. `?` lists every key.

The **Review** tab (`R`) lists what's still open (slices not marked reviewed, flags with no comment near them, Dossier
checks no comment answers), every pending comment grouped by slice in reading order with the code line it is on, and
the summary. `Ctrl+Enter` opens the submit dialog: the open checks again, your summary (with "Insert list of
comments"), the review exactly as it will post, and the verdict. The verdict starts on a suggestion (Request changes
when a comment is marked Must fix, otherwise Comment) and is always yours to choose; `Esc` goes back with nothing lost.

### Feedback: reading what reviewers said

Every pull request has a **Review | Feedback** switch at the top of the left rail (`Shift+F`). Feedback collects the
review comments into a queue: on your own pull request grouped as *Needs you* (a reviewer has the last word),
*Waiting on reviewer* (you replied, or have a reply queued) and *Resolved*; on someone else's as *Waiting on the
author*, *Waiting on reviewer* and *Resolved*. Group them by reviewer instead to read each review as a whole (the
verdict and summary they wrote, then their comments in the order they wrote them), or by file. Each comment shows its
label (`Must fix`, `Question`, `Nit`, or `Bot`), and whether a later commit changed its line: "Looks addressed" is a hint
from git, never a verdict; whether the change satisfies the reviewer is up to them. The bar above says where the pull
request stands first ("Blocked: priya-n requested changes"), then who reviewed and the checks.

On your own pull request replies are queued in your pending review: a reply to a comment whose line changed starts
with "Fixed in abc1234. " for you to finish, and "Queue reply and resolve" resolves the thread once the replies post.
**Since review** shows what changed since a reviewer's review with their comments pinned where their lines are now,
checks what's ready to go back to them, and posts every queued reply at once, re-requesting their review if you like.
On someone else's pull request a reply posts straight away, or joins your review if you have one in progress.

A pull request opens on Feedback when it's yours, when you reviewed it and it changed since, or when others reviewed
it; on Review when your review is requested or nobody has reviewed. Switching by hand is remembered for that pull
request. Thread cards in the diff say where they stand and link to Feedback; the Review tab shows "Already reviewed by
N people" until you've opened Feedback, and on your own pull request it is **Replies**: your queued replies and who to
re-request.

### What is folded

A fold hides lines the engine proved don't change what the program does, and says why. Opening it shows every line.
In C#, TypeScript, TSX and JSX these fold:

- **Formatting**: spaces and line breaks. In TypeScript also quotes, semicolons and trailing commas, as a formatter
  changes them.
- **Comments**, but not one that tells a tool something in TypeScript (`@ts-ignore`, `eslint-disable`, `prettier-ignore`),
  or gives a type in JSX files (`@type`).
- **Imports** that are only in another order. In TypeScript that is the names in the braces and `import type`:
  the order of other imports is the order their modules run in, so a change to it stays open.
- **Renames** of a name that nothing outside can see. In TypeScript: variables, parameters, functions and types that
  aren't exported.
- **Moves** of code that means the same in its new place. In TypeScript: functions and types, and methods in their class.
  A move to another file is shown as a move but stays open: other files may still import it from the old one.
- **Generated files**: `*.g.cs`, `*.generated.ts`, `*.gen.ts`, `__generated__/`, lock files and the like.

Anything in doubt stays open, and so does a file with syntax errors, except for generated files, which are known by
their names. What only shows in code that inspects itself isn't
counted: the order of a class's methods, or a private function's name in a stack trace.

### Red flags in TypeScript and React

A red flag is a fact about a line, never a score, and a fold never hides one. In TypeScript, TSX and JSX a change is
flagged when it brings one of these (moving one within its function, or editing a line that had one, doesn't count; moving it anywhere else does):

- **Raw output**: `dangerouslySetInnerHTML`, unless the markup is a fixed text in the code.
- **Warnings silenced**: a new `any` (not in tests), `@ts-ignore`, `@ts-expect-error`, `@ts-nocheck`, a comment that turns an
  ESLint, Oxlint, TSLint or Biome rule off, or a rule set to `off` (or, with its name in quotes, 0) in ESLint's, Oxlint's or Biome's config.
- **Error swallowed**: a `catch`, `.catch(…)` or second `.then(…)` handler that does nothing with the error, or only returns an empty value.
- **Tests weakened**: a test singled out (`it.only`, `fit`) or skipped (`it.skip`, `xit`, `skipIf`, `{ skip: true }`).
- **Secret in the browser**: a `VITE_` variable named like a secret (`VITE_API_SECRET`), in code, `.env` files, pipelines
  and Dockerfiles. Vite builds those variables into what browsers download. Keys that are meant to be public, such as a
  publishable or Firebase key, aren't flagged. Only the name is shown.

The same line twice in one function is one flag. Code taken out of a comment is flagged too, unless the file has syntax errors. Markup that reaches an element through `{...props}` isn't followed.
Plain `.js` files get fewer of these checks.

### How a change is grouped

Every changed file is in exactly one slice. **Pages** are the changed entry points (Razor and WebForms pages, React pages,
controllers, minimal APIs, hosted services, middleware, filters), each with the code only it reaches; pages that
changed only themselves are read together by folder. **Shared code** is what two or more slices use, in groups
named after their leading file that say who uses them. **No changed entry point** holds changed code no changed
page reaches, grouped from its top file and saying which unchanged page reaches it. **Supporting files** are
site-wide files and startup, styles, docs, build and config, and infrastructure.

A **React page** is a component a React Router route shows (`<Route>` or `createBrowserRouter`). Its slice reads from
the page through its components, hooks and API calls to the controller action or minimal API that answers them, and on
to the services and data. Requests made with `fetch`, axios or your own wrapper around them are matched to C# by method
and route. When more than one endpoint could answer, or the address is only known at run time, the match is listed
under **Possible links** and moves no file. An endpoint that several changed pages call is shared code. The file with
the routes joins a page's slice when only that page's route changed; otherwise it is site-wide. TypeScript is read from
its syntax and imports (`tsconfig.json` paths, Vite aliases and workspace packages included), without type checking.
If some TypeScript files can't be read, a note above the slices says how many.

### Anonymized slicing report

For tuning the slicer on code that can't leave your machine: the command palette's **Export anonymized slicing
report…** (pull requests and local branches) shows a JSON report of the change's and the repository's shape and
where the slicer put each file, with every name replaced by a stand-in (`F12` is a file, `S3` a slice, `d4` a
folder). Read it in the card, then **Save…** it where you choose. Every export is checked for leaks first and
refused, with the field at fault, if any name from the repository or the target would appear.

## Projects

| Project | Role |
|---|---|
| `Lumen.App` | Avalonia 12 desktop client: diff editor (AvaloniaEdit), slices, folds, flags, motion |
| `Lumen.Engine` | Local daemon: sessions, event log with replay, gRPC service on a named pipe |
| `Lumen.Contracts` | `review_engine.proto` and the pipe/socket channel factory |
| `Lumen.Domain` | Review targets, pull requests, diffs, folds; unified diff parser; ports |
| `Lumen.Triage` | Fold pipeline seams and the mechanical file classifier |
| `Lumen.Code` | Mechanical proofs (rename, move, formatting, imports, comments, ripple, migrations), boilerplate folds, the link resolver and slicer, red-flag detectors |
| `Lumen.ParseWorker` | A small process that parses TypeScript and JSX for the engine, with a memory limit; ended when a file takes too long |
| `Lumen.GitHub` | REST and GraphQL client (inbox, details, threads, pending reviews, Viewed) and `gh` token source |
| `Lumen.Repository` | git CLI: blobless clone, PR fetch, merge-base, diff, files read from git objects; read-only local clones |
| `Lumen.Storage` | SQLite: visits, folds, reviewed marks and cache, keyed by review target |

## Tests

```bash
dotnet test Lumen.slnx
```

Opt-in suites that touch the network or a local clone. Without their variables they are reported as skipped:

| Variable | Test |
|---|---|
| `LUMEN_LIVE_PR=owner/repo#n` | Full engine against real GitHub (read-only) |
| `LUMEN_LIVE_PR` + `LUMEN_RECORD_FIXTURE=<dir>` | Re-record a UI fixture |
| `LUMEN_LIVE_PENDING_PR=owner/repo#n` | Creates and deletes a pending review on a scratch PR (never submits) — run only on a PR you own |
| `LUMEN_SLICE_REPLAY=<clone>\|<base>\|<head>` | Opens a local branch through the engine and prints its slices, flags and timings (local git only) |
| `LUMEN_CLOCK_CHECKS=1` | Also fails tests that ran too slowly (the Markdown parser on hostile text, slices after the files). Run on a quiet machine; CI leaves it off |
| `LUMEN_RECORD_RAZOR=<tests/fixtures>` | Re-records the Razor Pages fixtures through the engine (no network) |
| `LUMEN_RECORD_TRIAGE=<fixture>` + `LUMEN_TRIAGE_REPO=<clone>` | Re-records a fixture's triage from a local clone |
| `LUMEN_RECORD_LOCAL=<dir>` + `LUMEN_TRIAGE_REPO=<clone>` + `LUMEN_LOCAL_COMMIT=<commit>` | Records a local commit as a UI fixture |

## Gauge

The app's look comes from the [Gauge design kit](https://github.com/KhaiStimpson/gauge-design-kit), vendored unmodified
in `tools/gauge/kit/` at the commit in `tools/gauge/kit/GAUGE_COMMIT`. `tools/gauge/generate_tokens.py` turns its
`tokens.json` into the app's resources (`Theme/GaugeTokens.g.axaml`, `Theme/GaugeFluent.g.axaml`,
`Motion/GaugeMotion.g.cs`); those files are never edited by hand.

```bash
pwsh ./scripts/gauge-check.ps1          # what CI runs: drift, contrast, literal colours, unknown tokens, old names
pwsh ./scripts/gauge-check.ps1 -Online  # also compares the vendored kit with GitHub at the pinned commit
```

To update Gauge: copy the new kit files into `tools/gauge/kit/`, write the commit to `GAUGE_COMMIT`, rewrite
`gauge.sha256` (`sha256sum` of the vendored files), run `python tools/gauge/generate_tokens.py`, then the check, and fix
whatever it reports.

## Releases

Push a version tag on a commit that is on `main`:

```bash
git tag v0.1.0
git push origin v0.1.0
```

[.github/workflows/release.yml](.github/workflows/release.yml) publishes the app and its engine
self-contained for Windows x64 (no .NET install needed), and attaches the portable `SagaroReview-<version>-win-x64-portable.zip` to a
GitHub release named after the tag, with notes generated from the merged pull requests. A tag with a suffix
(`v0.2.0-beta.1`) makes a prerelease; a tag on a commit that is not on `main` fails before anything is built. Unzip
it anywhere and run `Lumen.exe`. Live GitHub reviews also need Git and a signed-in GitHub CLI.
The zip also carries `LICENSE` and `THIRD-PARTY-NOTICES.md`.

## Licence

Sagaro Review is released under the [MIT licence](LICENSE), copyright Khai Stimpson. It ships open-source libraries
under their own permissive licences (MIT, Apache-2.0, BSD and, for the Inter typeface, the SIL Open Font License);
[THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md) lists them with their licence texts.
