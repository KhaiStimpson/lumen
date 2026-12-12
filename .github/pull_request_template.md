## What changed

## Proof

<!-- UI changes: screenshots in dark and light, rendered with --capture (see AGENTS.md). -->

## Checks

- [ ] `dotnet build Lumen.slnx` with 0 warnings
- [ ] `dotnet test Lumen.slnx` green
- [ ] `dotnet format Lumen.slnx --verify-no-changes --no-restore`
- [ ] `./scripts/gauge-check.ps1` passes
- [ ] README.md updated if what a user sees or does changed

## Gauge: check an adaptation (gauge-design-kit DESIGN.md)

- [ ] 1. `check-contrast.py` passes (part of the Gauge check).
- [ ] 2. A selected record shows its label, fill and leading edge in both themes.
- [ ] 3. Tab to another record: the focus ring and the selection can be told apart.
- [ ] 4. Ctrl+K, arrows, Escape: focus returns where it was.
- [ ] 5. A menu opened from the keyboard (Shift+F10 or the Menu key), arrows, Escape: focus returns to its opener.
- [ ] 6. Critical and waiting read by their words; everything fits at 960×600 (desktop apps have no 320px layout).
- [ ] 7. Reduced motion on: menus, panels and the palette open instantly; the loading bar is static beside its label.
- [ ] 8. A Windows contrast theme: selection, the current nav item and focus are still visible.
