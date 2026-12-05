# AdofaiLauncher Brand Guidelines

## 1. Logo System ("Beat Chevron")

The **AdofaiLauncher** mark pairs a 90-degree ADOFAI rhythm-track chevron pointing right (launch momentum) with the twin Fire and Ice planets mid-step.

| Asset | File | Use |
|---|---|---|
| Color symbol (light bg) | `adofailauncher-symbol-color.svg` | Light UI, docs, print |
| Color symbol (dark bg) | `adofailauncher-symbol-dark.svg` | Dark sidebar, dark headers |
| App icon tile | `adofailauncher-app-icon.svg` | Windows `.ico`, desktop shortcuts, avatars |
| Small-size cut | `adofailauncher-symbol-small.svg` / `adofailauncher-app-icon-small.svg` | 16–24 px favicon & taskbar frames |
| 1-colour black / white | `adofailauncher-symbol-black.svg` / `adofailauncher-symbol-white.svg` | Monochrome, stamps, terminal, reversed |
| Horizontal lockup | `adofailauncher-horizontal-color.svg` / `adofailauncher-horizontal-dark.svg` | GitHub README, headers, wide banners |
| Stacked lockup | `adofailauncher-stacked-color.svg` | Square cards, splash/about dialogs |
| Windows icon | `src/AdofaiLauncher.App/Resources/AdofaiLauncher.ico` | App exe, WPF window, Velopack installer (16/24/32/48/64/256 px) |

## 2. Colour Palette

| Role | Name | Light BG HEX | Dark BG HEX | RGB (Light) | Approx. CMYK |
|---|---|---|---|---|---|
| Track / Surface | Deep Space Navy | `#1B2130` | `#F8FAFC` (track on `#1B2130`) | `27, 33, 48` | `44, 31, 0, 81` |
| Fire Planet | Fire Vermilion | `#E5483B` | `#EF4444` | `229, 72, 59` | `0, 69, 74, 10` |
| Ice Planet | Ice Cobalt | `#2563EB` | `#3B82F6` | `37, 99, 235` | `84, 58, 0, 8` |
| Secondary Wordmark | Slate | `#475569` | `#94A3B8` | `71, 85, 105` | `32, 19, 0, 59` |

## 3. Clear Space & Minimum Size

- **Clear space:** Keep at least **1× planet diameter** (≈ 22% of the symbol height) free of text, borders, or other icons on all four sides.
- **Minimum size:**
  - Symbol / App icon: **16 px** (use `*-small.svg` or the bundled `.ico` for 16–24 px).
  - Horizontal lockup: **120 px wide** (≈ 28 px tall).
  - Stacked lockup: **96 px wide**.

## 4. Typography & Outlines

- The wordmark uses **Noto Sans KR** (Bold for `Adofai`, Medium for `Launcher`; **SIL Open Font License 1.1**), converted to pure vector `<path>` outlines in all SVG lockups so no font installation is required.

## 5. Misuse (Do Not)

- Do not rotate, flip, stretch, or shear the chevron (it must point right at exact 45°/90° angles).
- Do not add drop shadows, outer glows, gradients, or outlines around the mark.
- Do not swap the Fire/Ice positions or place the light-mode dark-navy chevron directly on dark backgrounds (use `*-dark.svg` or `*-white.svg`).
