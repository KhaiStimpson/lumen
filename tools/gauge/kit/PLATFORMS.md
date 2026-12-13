# Using Gauge across platforms

Gauge's source of truth is `tokens.json`. `theme.css` is one rendering of it. The rules below keep every other surface, such as window chrome, SVG, exports, and print, on the same palette, and every stack on the same motion.

## Apply the theme before first paint

A stored preference must be applied before the stylesheet renders. Otherwise, the page paints in the system theme and then flips. In the `<head>`, before the stylesheet links, add a blocking inline script:

```html
<script>
  try {
    const saved = localStorage.getItem('gauge.theme');
    if (saved === 'light' || saved === 'dark') document.documentElement.dataset.theme = saved;
  } catch {}
</script>
```

Store only `light` or `dark`. To follow the system, remove the key and the attribute, and the CSS media query takes over. If your code needs to know the resolved theme (for chrome, canvas, or charts), read `data-theme`, or fall back to `matchMedia('(prefers-color-scheme: light)')`. Listen for the media query's `change` event while the preference is System.

Server-rendered apps can read the preference from a cookie instead and set `data-theme` in the HTML they return.

## Native window chrome

Pass the resolved theme to the host whenever it changes, and colour the host from the same tokens:

| Host surface | Token |
| --- | --- |
| Window and web view background (shown before and between page paints) | `bg-0` |
| Custom title bar | `bg-2`, with a `line` bottom border |
| Caption button glyph | `fg-2` |
| Caption button glyph, inactive window | `fg-3` |
| Caption button hover background and glyph | `bg-3`, `fg-0` |
| Caption button pressed background and glyph | `bg-4`, `fg-0` |
| Close button hover | the platform's own red. Don't substitute `crit`. |
| Native dialogs and menus | the platform's light or dark theme, matching the resolved theme |

On Windows App SDK with WebView2, set `WebView2.DefaultBackgroundColor`, the root element's background and `RequestedTheme`, and `AppWindow.TitleBar` button colours. On Electron, set `BrowserWindow`'s `backgroundColor` and `titleBarOverlay.color` and `symbolColor`. On macOS, set the window's `appearance` to Aqua or Dark Aqua and its `backgroundColor`.

Native code can't read CSS variables, so generate a constants file from `tokens.json` or copy the hex values into it, and keep it next to the token source. Eight-digit hex is `#RRGGBBAA`. Windows `Color.FromArgb` takes alpha first, and so do XAML colour strings in WPF, WinUI and Avalonia (`#AARRGGBB`): `#e9b44c38` in `tokens.json` is `#38E9B44C` in XAML.

A value written `{role}` refers to another role in the same theme, for example `"syn-text": "{fg-1}"`. `theme.css` keeps it as `var(--gauge-fg-1)`. A generator resolves it to the referenced role's value, following references until it reaches a colour, and emits the role under its own name, so `Gauge.SynText` exists beside `Gauge.Fg1`. `build-theme.py` rejects unknown and circular references.

## SVG, canvas, and charts

- **Inline SVG and HTML-rendered charts:** use `var(--gauge-*)` in `fill`, `stroke`, and `style` so they follow the theme with no extra code.
- **Canvas and libraries that need literal colours:** resolve with `getComputedStyle(document.documentElement).getPropertyValue('--gauge-accent')`, then redraw when the theme changes. Observe `data-theme` with a `MutationObserver`, and listen for the media query's `change` event.
- **Series colours:** Gauge has no categorical palette. Use the neutral scale and `accent` for one highlighted series, and the severity roles only when the data means severity. The `tm-1`…`tm-9` ramp is a sequential scale (for example, for a treemap ordered by size) with `tm-fg` as the label colour on every step.

## Code colours

The `syn-*`, `diff-*` and `find-*` roles are described in [DESIGN.md](DESIGN.md#code-views). Build every code view from them, in both themes, and rebuild the colours when the theme changes. Never ship a stock editor theme (Dark+, Light+, Monokai, the SSMS defaults) beside Gauge. In high contrast, use the platform's high-contrast colours instead.

**TextMate grammars** (TextMateSharp, VS Code-style editors, Shiki). Build the theme at runtime from the tokens instead of loading DarkPlus or LightPlus. The default foreground is `syn-text` and the background is transparent, so the pane's `bg-0` or `bg-1` shows through. Map scopes like this; a longer scope wins over a shorter one.

| Scopes | Role |
| --- | --- |
| `comment` | `syn-comment`, italic |
| `comment.block.documentation`, `storage.type.class.jsdoc`, `entity.name.tag` inside a documentation comment | `syn-doc-tag` |
| `string`, `constant.character` | `syn-string` |
| `constant.numeric` | `syn-number` |
| `keyword`, `storage`, `storage.type`, `storage.modifier`, `constant.language`, `entity.name.tag`, `support.type.primitive` | `syn-keyword` |
| `keyword.control` | `syn-control` |
| `keyword.operator` | `syn-operator` |
| `punctuation` | `syn-punct` |
| `entity.name.type`, `entity.name.class`, `support.type`, `support.class` | `syn-type` |
| `entity.name.type.struct`, `entity.name.type.interface`, `entity.name.type.enum`, `entity.name.type.type-parameter` | `syn-struct`, `syn-interface`, `syn-enum`, `syn-type-param` |
| `entity.name.function`, `support.function` | `syn-method` |
| `variable`, `variable.other.readwrite` | `syn-local` |
| `variable.parameter` | `syn-param` |
| `variable.other.property`, `support.variable.property`, `entity.other.attribute-name` | `syn-property` |
| `variable.other.constant` | `syn-constant` |
| `variable.other.enummember` | `syn-enum-member` |
| `entity.name.namespace` | `syn-namespace` |
| `entity.name.label` | `syn-label` |

**Roslyn classifications** (C# in AvaloniaEdit, the Visual Studio editor and similar). `keyword` → `syn-keyword`; `keyword - control` → `syn-control`; `class name`, `record class name`, `delegate name` → `syn-type`; `struct name`, `record struct name` → `syn-struct`; `interface name` → `syn-interface`; `enum name` → `syn-enum`; `type parameter name` → `syn-type-param`; `method name`, `extension method name` → `syn-method`; `property name` → `syn-property`; `field name` → `syn-field`; `constant name` → `syn-constant`; `enum member name` → `syn-enum-member`; `event name` → `syn-event`; `local name` → `syn-local`; `parameter name` → `syn-param`; `namespace name` → `syn-namespace`; `label name` → `syn-label`; `string` and `string - verbatim` → `syn-string`; `number` → `syn-number`; `comment` → `syn-comment` (italic); `xml doc comment - *` → `syn-doc-tag` (its text stays `syn-comment`); `excluded code` → `syn-excluded`; `operator` → `syn-operator`; `punctuation` → `syn-punct`; `identifier` → `syn-text`.

**SQL.** Keyword → `syn-keyword`; data type → `syn-type`; function → `syn-method`; identifier (table, column, alias) → `syn-text`; `@variable` and `@@global` → `syn-variable`; string → `syn-string`; number → `syn-number`; comment → `syn-comment` (italic); operator → `syn-operator`; punctuation → `syn-punct`. Bold keywords are allowed; they don't change contrast.

**Stack frames.** Namespace → `syn-namespace`; type → `syn-type`; method → `syn-method`; parameter types → `syn-type`; parameter names → `syn-param`. The file and line are metadata in `fg-2`, or an entity link when they open the source. Line numbers in a source snippet are gutter text in `fg-3` on `bg-0` to `bg-2`.

**Diffs.** For added and removed lines, paint the line fill across the full width and the gutter fill under the line numbers and sign, and draw word fills over the line fill. A line changed in place gets no line or gutter fill: only `diff-change-word` on the changed characters and the `~` sign in `diff-change-sign`. The signs use `diff-*-sign`. A focused line gets `diff-focus` with a 2px inset leading edge in `diff-focus-edge`. Hunk headers use `diff-hunk` and `diff-hunk-fg`.

**Find.** Draw `find-match` and `find-current` behind the text, over any diff fill. Outline the current match with 1px `find-current-edge`. Occurrence highlights use `find-occurrence` and 1px `find-occurrence-edge`. In the overview ruler, the thumb is `find-ruler-thumb` with a 1px `find-ruler-thumb-edge` border, and marks are `find-occurrence-mark`.

## Exports

Anything that leaves the page, such as an HTML report, an SVG download, or an image, can't depend on the live stylesheet. Inline literal hex values taken from `tokens.json` for the theme the user chose. A shared document defaults to `light`, which reads well in email, on paper, and in viewers that ignore dark mode. Embed the font stacks as written. Don't embed font files unless you have a licence to.

## Print

`theme.css` switches to the light palette under `@media print`, whatever the screen theme. In your print stylesheet:

- Hide the navigation, status bar, scrims, menus, and the command palette.
- Expand scroll containers (`overflow: visible`, `height: auto`) so content isn't clipped.
- Keep severity words and selection edges, since browsers drop background fills by default. Don't rely on `sel` or `-dim` fills to carry meaning.
- Add `print-color-adjust: exact` only on elements where a fill is essential, such as a chart.

## High contrast and forced colours

In forced-colour modes, the system replaces Gauge's palette. `components.css` maps selection, current navigation, pressed toggles, and focus to system colours (see [COMPONENTS.md](COMPONENTS.md#forced-colours)). Native apps should switch to the platform's high-contrast resources instead of Gauge tokens when high contrast is on. In code views, find matches use `Mark` and `MarkText` with a 2px `CanvasText` outline on the current match, diff lines keep their written signs, changed words are underlined, and a focused line keeps a 4px `Highlight` leading edge, drawn as a border because forced colours remove `box-shadow`. `reference.html` shows the web version.

## Motion

The motion tokens and roles are the same on every stack. See [COMPONENTS.md](COMPONENTS.md#motion) for the roles and [DESIGN.md](DESIGN.md#motion) for the rules. Native code can't read CSS variables, so copy the values from `tokens.json` into a constants file, as with colours.

- **Web and WebView2:** use the custom properties, such as `transition: opacity var(--gauge-motion-fast) var(--gauge-ease-enter)`. `theme.css` sets the durations to 0ms under `prefers-reduced-motion: reduce`. Script that waits on an animation should read the duration with `getComputedStyle` rather than hard-code it, so it sees 0ms too.
- **Android and Compose:** add a `GaugeMotion` object with the same constants, and role functions that return `tween(durationMillis, easing = CubicBezierEasing(...))`. The system's Remove animations setting sets `Settings.Global.ANIMATOR_DURATION_SCALE` to 0. Compose honours it for finite animations, but an endless animation, such as indeterminate progress, must check it and show a static bar instead. Use predictive back for `navigate` on Android 14 and later.
- **WinUI and WPF:** map durations to `TimeSpan` or `Duration`, and easings to a `KeySpline` (it takes the same two control points, for example `0.2,0 0,1` for `ease-standard`) or the nearest `CubicEase`. Respect `UISettings.AnimationsEnabled` on WinUI and `SystemParameters.ClientAreaAnimation` on WPF.
- **Terminal.Gui:** no motion.

## Known drift in Dump Debugger

Gauge was extracted from Dump Debugger. When this kit was written, a few of the app's surfaces did not use its own palette. Treat Gauge as the baseline, not these values.

| Surface in Dump Debugger | Current value | Gauge value |
| --- | --- | --- |
| `MainWindow.xaml` root and WebView2 default background | `#0b0d10` | dark `bg-0` `#181818` |
| Dark window background in `MainWindow.ApplyTheme` | `#0b0d10` | dark `bg-0` `#181818` |
| Dark caption buttons in `MainWindow.ApplyTheme` | `#8b93a1`, `#5e6673`, `#1e232b`, `#eef0f3`, `#262c35` (an earlier blue-grey palette) | `fg-2`, `fg-3`, `bg-3`, `fg-0`, `bg-4` |
| Exported report print styles in `web/src/report/report.ts` | `#1a1d22` text, `#f1f3f5` code, `#d0d5dc` borders, `#fff7e6` notes | light `fg-0`, `bg-2`, `line-2`, `warn-dim` |
| Control borders (`.titlebar .search`, `.seg`, ghost buttons) | `line-2` (1.71:1 on light `bg-0`) | `line-ctl` |
| Dark selected row edge | `transparent` (fill alone, 1.80:1 on `bg-0`) | `sel-edge` `#7cc0ff` |
