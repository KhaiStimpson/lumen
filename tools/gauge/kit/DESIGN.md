# Gauge design guide

Gauge is a quiet, dense interface for inspection tools. Neutral greys do the structural work. One accent covers links, focus, and the primary action. Colour is reserved for meaning, and that meaning is always also written as text. Component specs are in [COMPONENTS.md](COMPONENTS.md). How to carry the theme into native chrome, SVG, exports, and print is in [PLATFORMS.md](PLATFORMS.md).

## Surfaces and hierarchy

Start with a quiet working surface (`bg-0`). Use `bg-1` for an adjacent reading pane, `bg-2` for chrome and table headers, `bg-3` for controls, and `bg-4` for an active navigation item or a hovered control. A single 1px `line` separates neighbouring regions. Use `line-2` for dividers inside a control and for borders on filled controls. Use `line-ctl` wherever a border is a control's only boundary, such as fields, ghost buttons, and the outside of a segmented control. Both themes preserve these roles.

Use the strongest text (`fg-0`) for headings and values, `fg-1` for body copy, `fg-2` for labels, and `fg-3` for quieter metadata. Prefer a heading followed by a row of related facts over a dashboard of individual cards.

Hierarchy comes from surfaces as much as from text. The working surface where the reader reads (code, a document) is the darkest in dark mode and white in light; lists and inspectors sit one step up on `bg-1`; chrome sits on `bg-2`. Keep `fg-0` and weight 600 for headings, the current item and values, so the quieter tiers can recede. Show a fact once: a count or an action that appears in two panes at once is noise in one of them.

## Contrast

Every pairing below meets WCAG 2.2 AA in both themes: 4.5:1 for text, 3:1 for boundaries and indicators. `python check-contrast.py` verifies them after any token change.

| Role | Allowed on |
| --- | --- |
| `fg-0`, `fg-1`, `fg-2` | any surface, including `sel` |
| `code` | `bg-0` to `bg-4` |
| `accent`, `crit`, `warn`, `info` (as text) | `bg-0` to `bg-3` |
| `fg-3`, `ok`, `val-str`, `val-num` | `bg-0` to `bg-2` only |
| `sel-fg`, `sel-warn`, `sel-crit` | `sel` |
| `accent-ink` | `accent`, `accent-hover` |
| `crit-ink` | `crit`, `crit-hover` |
| `tm-fg` | `tm-1` to `tm-9` |
| `syn-*`, and `fg-0` to `fg-2` in code | `bg-0` and `bg-1`, and every `diff-*` and `find-*` fill over them (see [Code views](#code-views)) |
| `diff-add-sign`, `diff-del-sign` | `bg-0`, `bg-1`, and their own line and gutter fills |
| `diff-change-sign` | `bg-0`, `bg-1` |
| `diff-hunk-fg` | `diff-hunk` |
| `line-ctl`, `sel-edge` (boundaries) | `bg-0` to `bg-2` |
| `accent`, `accent-hover`, `crit`, `crit-hover` (button fills and the focus ring) | `bg-0` to `bg-4` |
| `find-current-edge`, `diff-focus-edge`, `find-occurrence-mark` (indicators) | `bg-0`, `bg-1` and the fill they outline |

When quiet text lands on a raised surface, such as a count in a hovered or current nav item, step it up to `fg-2`. `line` and `line-2` are decorative separators. They don't meet 3:1 and must never be the only thing that identifies a control.

## Type and density

The desktop baseline is 13px system sans at 1.45 line height. Use weight 600 for headings and important states. Set identifiers, code, and stack frames in 12px monospace. Right-align comparable quantities and use tabular numerals. Keep prose and navigation in sans. Use compact 3–4px radii (`r-1` to `r-3`) on controls, rows and menus, and `r-4` (6px) only on surfaces that float over a scrim: dialogs and the command palette. Leave 8px between related controls and about 14px of horizontal pane padding. Increase hit areas for touch, and respect system text scaling.

## Interaction

Use the accent for links, keyboard focus, and the primary action. Pair a filled accent button with `accent-ink`, and use `accent-hover` for its hover fill. Secondary buttons use a neutral surface and border. A destructive or high-risk confirmation uses the danger button: a `crit` fill with `crit-ink` text, `crit-hover` on hover, a written verb as its label, and default focus on the safe choice beside it. An entity that opens details is an underlined text button. Keep a visible 2px accent keyboard focus ring with a 2px offset. Hover can change a neutral surface by one step. Transitions follow the motion rules below.

Use text labels for severity. Critical uses `crit`, warning uses `warn`, and confirmed healthy states can use `ok`. A neutral condition needs only text. Colour is for what asks the reader to act: a failure, a warning, something stale. Passing checks, approvals, "ready" and "your turn" are neutral, so they are text (with an icon or weight 600 where they matter), not `ok` or `warn`. A screen that shows every state in colour has no colour left for the problem. On a selected row, use `sel`, `sel-fg`, `sel-warn`, and `sel-crit` together, with a 2px inset leading edge in `sel-edge`. Dark selection uses white text on deep blue with a light-blue edge. Light selection uses a pale blue fill, a blue edge, and dark red or amber state text. The fill alone is too close to the page to identify the selection, so always draw the edge. The written state stays legible when selection changes its colour.

## Code views

Code, diffs, SQL and stack frames use three token groups so every app colours them the same way. Code sits on `bg-0`, or on `bg-1` in a reading pane, and the check covers both. Some roles are references, written `{role}` in `tokens.json`: they are separate roles that today share another role's value, so an app can name the meaning it wants and still follow the palette.

**Syntax (`syn-*`).** Plain code is `syn-text`, which is `fg-1`. Only a few roles carry colour, so the code stays calm and the coloured roles stay easy to find.

| Role | Used for |
| --- | --- |
| `syn-text` | plain code and identifiers (`{fg-1}`) |
| `syn-keyword` | keywords, built-in types written as keywords, `true`, `false`, `null`, markup tag names |
| `syn-control` | control-flow keywords: `if`, `return`, `await`, `throw` |
| `syn-type` | classes, records, delegates, SQL data types, the type in a stack frame |
| `syn-struct`, `syn-interface` | structs; interfaces |
| `syn-enum`, `syn-type-param` | enums and type parameters (`{syn-interface}`) |
| `syn-method` | methods and functions, including SQL functions and the method in a stack frame |
| `syn-local` | locals |
| `syn-param`, `syn-variable` | parameters; SQL `@variables` and other variables that aren't locals (`{syn-local}`) |
| `syn-property`, `syn-field`, `syn-constant`, `syn-enum-member`, `syn-event`, `syn-namespace`, `syn-label`, `syn-operator` | named for apps that tell them apart; today all `{syn-text}` |
| `syn-string` | strings and characters |
| `syn-number` | numeric literals |
| `syn-comment` | comments, set in italics (`{fg-2}`) |
| `syn-doc-tag`, `syn-excluded` | documentation-comment tags; code excluded by the preprocessor (`{fg-2}`) |

Comments are quiet grey rather than a hue, so colour stays for code. Set them in italics so they read apart from `syn-punct`, which shares their colour. Not `fg-3`: it falls below 4.5:1 on the diff fills.
| `syn-punct` | punctuation and delimiters (`{fg-2}`) |

**Diff (`diff-*`).** Added and removed lines each have a line fill, a slightly stronger gutter fill and a strong word fill for the characters that changed within the line. A line changed in place has no line fill, only a word fill on the changed characters, so the focused line stays the only blue line in a diff. The `+`, `-` and `~` signs are always drawn in the gutter, so a change never relies on colour alone.

| Role | Used for |
| --- | --- |
| `diff-add`, `diff-add-gutter`, `diff-add-word`, `diff-add-sign` | added lines, their gutter, added words, the `+` sign (`{ok}`) |
| `diff-del`, `diff-del-gutter`, `diff-del-word`, `diff-del-sign` | removed lines, their gutter, removed words, the `-` sign (`{crit}`) |
| `diff-change-word`, `diff-change-sign` | the changed words in a line changed in place (a side-by-side row, or a compared value), and its `~` sign (`{info}`) |
| `diff-hunk`, `diff-hunk-fg` | hunk headers (`{bg-2}`, `{fg-3}`) |
| `diff-focus`, `diff-focus-edge` | the line a reader jumped to, with a 2px inset leading edge (`{accent}`) |

The added and removed colours are the diff's meaning, not decoration, so they don't break the rule that `ok` and `crit` mark only what needs attention.

**Find (`find-*`).** Every match gets `find-match`. The current match gets the stronger `find-current` and a 1px `find-current-edge` outline (`{warn}`), so it reads apart from the other matches without relying on the fill alone. Other occurrences of the symbol under the caret get `find-occurrence` with a 1px `find-occurrence-edge`. In the overview ruler beside the scroll bar, a match or occurrence is a `find-occurrence-mark` (`{fg-2}`) tick, and the visible range is `find-ruler-thumb` with a `find-ruler-thumb-edge` border. The match and occurrence fills are translucent, so they also work over a diff line.

## Motion

Motion explains a change. It shows where something came from, where it went, or that work is happening. It is never decoration. Every animation uses one of seven roles, each with fixed timings from `tokens.json`. The roles are listed in [COMPONENTS.md](COMPONENTS.md#motion), and how to build them on each stack is in [PLATFORMS.md](PLATFORMS.md#motion).

| Token | Value |
| --- | --- |
| `motion-fast`, `motion-base`, `motion-slow` | 120ms, 180ms, 240ms |
| `ease-standard` | `cubic-bezier(0.2, 0, 0, 1)`, for things that move or change in place |
| `ease-enter` | `cubic-bezier(0, 0, 0, 1)`, for things arriving |
| `ease-exit` | `cubic-bezier(0.3, 0, 1, 1)`, for things leaving |
| `motion-shift` | 24px, the slide distance for panels and navigation |
| `loading-delay`, `loading-min` | 300ms, 400ms |
| `indeterminate-cycle` | 1100ms |

- Nothing bounces or overshoots. A spring is allowed only with a damping ratio of 1.
- No parallax, shimmer, animated gradients, rolling counters, staggered cascades, or logo animation inside the app.
- A loading indicator waits `loading-delay` before it appears, so a fast load never flickers. Once shown, it stays up for at least `loading-min`. Skeleton placeholders are static.
- Indeterminate progress is the only endless animation, and it always has a written label.

**Reduced motion.** When the system asks for reduced motion, slides, scaling, and shared-element movement become a fast crossfade or happen instantly. Colour state changes can stay at `motion-fast` or become instant. Indeterminate progress becomes a static bar with its label. `theme.css` sets every duration to 0ms in this mode, so anything built on the tokens follows.

**Haptics.** Where the platform has them, pair a haptic with a long-press selection, crossing a pull-to-refresh threshold, and a long task finishing. Never use one for routine taps.

## Optional workbench

For inspection tools, put navigation on the left, the working list in the centre, and the selected record in a docked inspector alongside it. A command palette (Ctrl+K) reaches every view and record. A status bar can show record counts and hold the theme control. Start with a relevant record selected. Selecting another updates the inspector while keyboard focus stays on the initiating control. At narrow widths, the navigation becomes a row and the inspector stacks beneath the list. Other products can use the same roles in their own navigation and layouts.

## Differences from Dump Debugger

Gauge fixes three accessibility gaps the app had when this kit was extracted. It adds `line-ctl` for control borders, sets the dark `sel-edge` to the accent instead of transparent, and limits `fg-3` to pane surfaces. [PLATFORMS.md](PLATFORMS.md#known-drift-in-dump-debugger) lists the app's surfaces that drifted from its own palette.

## Check an adaptation

1. Run `python check-contrast.py` if you changed tokens.
2. Open the reference offline. Select a waiting record and compare its label, fill, and edge in both themes.
3. Tab to a different record before activating it. The focused control and the selected record should be separately identifiable.
4. Open the command palette with Ctrl+K, move with the arrow keys, and press Escape. Focus should return where it was.
5. Open the More menu from the keyboard, move through it, and press Escape. Focus should return to the button.
6. Check that critical and waiting remain distinguishable by their words, and that everything fits at 320px wide.
7. Turn on reduced motion in the system settings. Menus, panels, and the palette should open instantly, and the loading bar should be static with its label.
8. Turn on Windows contrast themes, or emulate `forced-colors: active`. Selection, the current nav item, and focus should still be visible.
