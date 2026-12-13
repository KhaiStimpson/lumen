# Gauge components

`components.css` implements these patterns for the web. Load it after `theme.css` and put `class="g-root"` on `body` or on the region that uses Gauge. [reference.html](reference.html) uses every component here. On other stacks, rebuild each pattern from the anatomy, sizes, states, and keyboard behaviour below.

Sizes are for desktop at 13px base type. On touch, raise every hit target to at least 44 by 44px (40px on dense desktop-class tablets) and keep the type sizes.

## Shared states

| State | Treatment |
| --- | --- |
| Hover | Neutral surfaces step up one level (`bg-2` → `bg-3` → `bg-4`). Text links and entities turn `accent`. |
| Keyboard focus | 2px `accent` outline, 2px offset, `r-3` corners. Inside a clipped container (segmented control, menu), use a -2px offset instead. Never remove it. |
| Pressed or current | `bg-4` fill, `fg-0` text, weight 600. Toggle buttons use an `accent` border and text. |
| Selected record | `sel` fill, `sel-fg` text, and a 2px inset leading edge in `sel-edge`. Use `sel-warn` and `sel-crit` for state text inside it. Only one record in a view is selected. |
| Parent of the selection | A group or tree row whose child is selected is *current*, not selected: `bg-3` fill, `fg-0` text, and a 2px inset leading edge in `fg-2`. Never draw two `sel` fills on top of each other. |
| Disabled | 45% opacity, default cursor, and no hover change. Explain what would enable it nearby, rather than in a tooltip. |
| Motion | Colour only, over `motion-fast` with `ease-standard`. This is the `state` role in [Motion](#motion). |

## Button

`.g-btn`, `.g-btn--primary`, `.g-btn--danger`, `.g-btn--ghost`

- **Size:** 26px minimum height, 3px × 11px padding, `r-2` corners, 8px gap to an icon or `.g-kbd`.
- **Secondary (default):** `bg-3` fill, `line-2` border, `fg-0` text. Hover uses `bg-4`.
- **Primary:** `accent` fill and border, `accent-ink` text, weight 600. Hover changes the fill and border to `accent-hover`, a token rather than a filter so native stacks match the web. Pressed uses `accent-hover` too. Use at most one per view or dialog.
- **Danger:** for a high-risk or destructive confirmation. See [Danger button](#danger-button).
- **Ghost:** no fill and a `line-ctl` border, because the border is its only boundary. Use it in headers and toolbars.
- **Toggle:** a button with `aria-pressed="true"` gets an `accent` border and text.
- **Keyboard:** a native `<button>`, so Enter and Space activate it.
- Label it with a verb and an object, such as “Retry job”. Keep the button in place and disable it rather than hiding it when the action is unavailable.

## Danger button

`.g-btn g-btn--danger`

For the one action in a view or dialog that is destructive or high-risk, such as “Delete job” or Scout's tier-3 “Approve this action”. Everyday actions that can be undone use a secondary or primary button.

- **Anatomy:** the button's size and padding, a `crit` fill and border, `crit-ink` text, weight 600. No icon is needed; if one is used, it sits before the label and the label still says everything.
- **States:** hover changes the fill and border to `crit-hover`, and so does pressed. Focus is the standard 2px `accent` ring with a 2px offset, so focus never looks like part of the danger styling. Disabled is 45% opacity with no hover change. In forced colours the fill is gone, so the border becomes 2px `ButtonText` (see [Forced colours](#forced-colours)).
- **Label:** always a written verb and object that names the consequence, such as “Delete job” or “Approve this action”. Never “OK”, “Yes” or “Continue”. The colour adds weight; the words carry the risk, and the dialog title or body says what will happen and whether it can be undone.
- **Default focus:** goes to the safe choice (“Keep job”, “Deny”), not to the danger button, unless the reader has just asked for exactly this action and nothing irreversible follows. Enter must never trigger it by accident.
- **At most one per view or dialog.** A view that has a danger button has no primary button beside it. Pair it with a secondary or ghost button for the safe choice.
- **Placement:** in a dialog, the danger button is last in the action row and the safe choice comes before it.

## Field

`.g-field` on `input`, `select`, and `textarea`

- **Size:** 26px minimum height, 3px × 8px padding. A text area has a 64px minimum height and resizes vertically.
- `bg-0` fill and a `line-ctl` border, which meets 3:1 against every pane surface. Placeholder text uses `fg-3` and never replaces a label.
- Always pair it with a visible `<label>`. In a status bar, a compact variant with 20px height and 11.5px type is acceptable.

## Segmented control

`.g-seg` containing `<button aria-pressed>`

- For two to five short, mutually exclusive views or filters. Use a select for more options.
- **Size:** 22px minimum height, 2px × 10px padding, 12px type. The outer border is `line-ctl` and the dividers are `line-2`.
- **States:** off is `fg-2` with no fill. Hover uses `bg-3`. On uses `bg-4`, `fg-0`, and weight 600.
- **Semantics:** a `role="group"` with an `aria-label`. Each option is a toggle button, and exactly one is pressed.
- **Keyboard:** each option is a tab stop. Enter and Space select an option. The change applies immediately, with no confirm step.

## Entity link

`.g-entity`, `.g-entity--sans`

- Any named thing that opens details, such as a job, thread, object, or file. Entities are underlined text, never badges.
- 12px monospace in `fg-0`, with a `fg-3` underline at 3px offset. Hover turns the text and underline `accent`. Use `--sans` at 13px for human-readable names.
- **Semantics:** a `<button>` when it opens an in-app inspector, or an `<a>` when it navigates. After it selects a record, give it `aria-current="true"`.
- **Keyboard:** Enter activates it. If the entity has secondary actions (copy, pin, show elsewhere), offer them in a context menu that opens with right-click, Shift+F10, and the Menu key.

## Severity label

`.g-sev`, `.g-sev--crit`, `.g-sev--warn`, `.g-sev--ok`

- Always a word, such as Critical, Waiting, or Healthy. Colour reinforces the word and never replaces it.
- 12.5px, weight 600, no wrapping. Neutral states use `fg-2`. Only critical, warning, and confirmed-healthy states carry colour.
- A confidence qualifier follows as text, for example “Critical · high confidence”.

## Navigation rail

`.g-nav` containing links or buttons

- **Width:** 172px. **Items:** 30px tall, 0 × 9px padding, `r-3` corners, 2px apart, 15px stroke icons with a 9px gap.
- `bg-2` rail, `fg-2` items. Hover uses `bg-3` and `fg-0`. The current item uses `aria-current="page"`, `bg-4`, `fg-0`, and weight 600.
- **Counts:** `.g-count` is right-aligned 12px `fg-3`, switching to `fg-2` on hover and current items because `fg-3` falls below 4.5:1 on `bg-3` and `bg-4`. A count that needs attention uses `.g-count--crit`.
- Separate groups with an `hr`. Below 720px, the rail becomes a wrapping row above the content.

## Data table

`.g-table`, `.g-num`, `tr.is-selected`, `tr.is-current`

- 6px × 14px cells, with an 8px horizontal padding below 720px. 12px `fg-2` headers on `bg-2` with weight 500. 1px `line` row separators.
- Right-align quantities with `.g-num`, which uses tabular numerals.
- **Hover:** `bg-2`. **Selected:** `.is-selected` (see shared states). **Group row of the selection:** `.is-current`. The selected row's entity link carries `aria-current="true"`.
- **Keyboard:** each row's entity link is the tab stop, and Enter selects its row. Selecting a row updates the inspector, but focus stays in the table. Start with a relevant record selected.

## Pane header

`.g-pane-h` with `.g-facts` and `.g-actions`

- 8px × 14px padding and a 1px `line` bottom border. 14px weight-600 title.
- `.g-facts` holds inline counts and metadata in 12.5px `fg-2`, such as “1 failed · 1 waiting”. Prefer this over a row of stat cards.
- `.g-actions` pushes controls to the right with 8px gaps and wraps under the title when space runs out.

## Menu and context menu

`.g-menu` with `role="menu"` and `role="menuitem"`, `menuitemcheckbox`, or `menuitemradio`

- At least 190px wide, 4px padding, `bg-2` fill, `line-2` border, `r-3` corners, `0 8px 24px shadow`.
- **Items:** 6px × 10px padding, `fg-1`. Hover and focus use `bg-4` and `fg-0`. A checked item uses weight 600. Put a shortcut or hint in `.g-note` at 12px `fg-2`, right-aligned. Separate groups with an `hr`.
- **Menu button:** use `aria-haspopup="menu"` and `aria-expanded`. Enter, Space, or Down opens the menu and focuses the first item. Up opens it on the last item.
- **Inside the menu:** Up and Down move focus and wrap, and Home and End jump to the ends. Enter or Space runs the item, closes the menu, and returns focus to the menu button. Escape closes the menu and returns focus. Tab or a pointer press outside closes it without moving focus back.
- **Context menu:** the same component opened at the pointer, or at the focused element for Shift+F10 and the Menu key. Keep it inside the viewport.

## Command palette

`.g-scrim` and `.g-palette` (`role="dialog"`, `aria-modal="true"`)

- Up to 600px wide (with 12px margins on narrow screens), placed 70px from the top. `bg-2` fill, `line-2` border, `r-4` (6px) corners, `0 12px 32px shadow`. The scrim behind it is `scrim`.
- **Input:** 15px type, 14px × 16px padding, a `line` divider below, and `role="combobox"` with `aria-controls` pointing to the list.
- **List:** a `role="listbox"` of `role="option"`, grouped under 12px `fg-2` labels. The active option uses the selected-record treatment and is announced through `aria-activedescendant`. Focus stays in the input.
- **Keyboard:** Ctrl+K (Cmd+K on macOS) toggles the palette. Typing filters the list, and the first match becomes active. Up and Down move the active option and wrap. Enter runs it. Escape, or a click on the scrim, closes the palette. Closing returns focus to the control that opened it. If the command removed that control, for example by re-rendering a list, focus goes to the record the command selected. Tab does not leave the dialog.
- Offer a visible button that opens the palette too, with the shortcut shown in a `.g-kbd`.

## Dialog

`.g-scrim` and `.g-dialog` (`role="dialog"` or `role="alertdialog"`, `aria-modal="true"`)

- Use a dialog only to confirm something, usually a destructive or high-risk action. Everything else belongs in a pane, an inspector or the command palette.
- Up to 440px wide (with 12px margins on narrow screens), centred. `bg-2` fill, `line-2` border, `r-4` (6px) corners, `0 12px 32px shadow`, 16px × 18px padding. The scrim behind it is `scrim`.
- **Content:** an `h2` title at 15px weight 600 in `fg-0`, named by `aria-labelledby`, that states the decision (“Delete job-102?”). Body text in `fg-1` says what happens and whether it can be undone, and is named by `aria-describedby`. A `.g-actions` row at the bottom right holds the safe choice first, then the action.
- **Keyboard:** focus moves into the dialog when it opens, on the safe choice for a destructive confirmation. Tab and Shift+Tab stay inside it. Escape, or a click on the scrim, closes it as the safe choice. Closing returns focus to the control that opened it.
- **Motion:** `panel`, as for the command palette: fade and grow from 0.98 over `motion-base`, out over `motion-fast`.

## Smaller pieces

- **`.g-kbd`:** 11px monospace, `bg-2`, `line-2` border with a 2px bottom border, 0 × 5px padding.
- **`.g-term`:** a glossary term with a dotted `fg-3` underline and a help cursor. Its definition must also be available without hovering, for example in a glossary view.
- **`.g-callout`:** 12px × 16px padding, `bg-2`, `line-2` border, 18px vertical margin. Use `.g-callout--crit` for a blocking problem, and put the problem and next step in the text.
- **`.g-statusbar`:** 24px minimum height, `bg-2`, a `line` top border, 11.5px `fg-2` text, 16px gaps. It holds counts, background progress, and the theme control.
- **`.g-mono`:** 12px monospace for identifiers, code, and stack frames.
- **`.g-sr-only`:** hides text visually but keeps it available to screen readers.

## Motion

Every animation uses one of these roles. Timings are tokens from `tokens.json`, and the principles are in [DESIGN.md](DESIGN.md#motion). With reduced motion on, slides and scaling become a fast crossfade or instant, and indeterminate progress becomes a static bar with its label.

| Role | Used for | Spec |
| --- | --- | --- |
| `state` | hover, pressed, selected, toggled | `motion-fast`, `ease-standard`. Colour only, plus a switch thumb's position. |
| `reveal` | menus, popovers, tooltips | `motion-fast`. `ease-enter` on the way in, `ease-exit` on the way out. Fade, and grow from 0.96 scale at the anchor. |
| `panel` | dialogs, sheets, docked inspector | In: `motion-base`, `ease-enter`, fade plus a `motion-shift` slide (fade plus 0.98 scale for a centred dialog). Out: `motion-fast`, `ease-exit`. The scrim fades with it. |
| `navigate` | moving into or out of a level of hierarchy; moving between peers | Hierarchy: `motion-base`, `ease-standard`, a `motion-shift` slide in the direction of travel plus a fade, reversed on back. Peers (tabs, nav rail items): a `motion-fast` crossfade only. |
| `layout` | rows added, removed, reordered | `motion-base`, `ease-standard`. A list fades in as a whole when it loads, never row by row. |
| `progress` | determinate value; indeterminate | A value eases to its new position over `motion-base`. Indeterminate loops every `indeterminate-cycle`. It is the only endless animation allowed, and it always has a written label. |
| `direct` | pinch, drag, scrub, swipe to dismiss | Follows the finger exactly. On release, settles over `motion-slow` with `ease-standard` and no overshoot. |

Show a loading indicator only after `loading-delay`. Once it is visible, keep it up for at least `loading-min`, even if the work finishes sooner.

`components.css` applies these roles:

- **State:** buttons, entities, segments, nav items, table rows, and menu items transition their colours.
- **Reveal:** `.g-menu` fades and scales in when its `hidden` attribute is removed, and out when it is set again. It grows from the top left. Set `transform-origin` to the corner nearest its anchor if it opens elsewhere.
- **Panel:** the command palette, a dialog and their scrim fade in, and the palette or dialog grows from 0.98. Add `.g-panel` to a sheet or a docked inspector that opens and closes. It slides in from the right by `motion-shift` as `hidden` is removed. Set `--g-panel-from: -1` for a panel on the left. Don't give these elements a `display` value that overrides `hidden`.
- **Layout:** `.g-appear` fades an element in once, for a list as it loads or a row as it is added. To remove a row, add `.g-leaving` and remove the element after `motion-base`.
- **Progress:** `.g-progress` is a 4px `bg-4` track holding a `span` in `accent`. Set `--g-value` (for example `40%`) and `aria-valuenow` on a `role="progressbar"`. `.g-progress--indeterminate` loops instead. Always label it with visible text through `aria-labelledby`.

Exits rely on `@starting-style` and `transition-behavior: allow-discrete`. Browsers without them show and hide instantly, which is acceptable.

## Forced colours

In Windows high contrast and other forced-colour modes, the system replaces Gauge's palette. `components.css` restores the cues that relied on fill alone. Selected rows, the active palette option, the current nav item, and pressed segments use `Highlight` and `HighlightText`, and control borders use `ButtonText`. The danger button loses its `crit` fill, so it gets a 2px `ButtonText` border and relies on its label. A dialog's border becomes `CanvasText`. Rebuild those mappings on other stacks, such as with `SystemColors` on Windows.
