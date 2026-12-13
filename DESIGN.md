# HCL Office Connect: design system

Adapted from the Liquid Glass design template to this product. Value tags: **(Apple)** keeps Apple's rule;
**(default)** came from the template and may be tuned; **(project)** is decided for this product.

## A. Project facts

| Item | Value |
|---|---|
| Product | HCL Office Connect: watch, help and manage the office's Windows PCs over the local network |
| Profile (§1) | **Productivity / dashboard** (desktop, mouse and keyboard, dense) |
| Platform and toolkit | Windows 10/11, .NET Framework 4.8 WinForms, C# 5, built with the in-box `csc.exe`. Single-file exes, no dependencies |
| Theme source of truth | `src/Common/Theme.cs` (tokens, colours, motion, glass painter) |
| Input | Pointer (mouse) and keyboard |
| Hardware floor and blur tier | Old office PCs (2 cores, 4 GB, no GPU guarantee) → **Tier B only** (no blur) |
| Data liveness | Live: thumbnails polled every 2 s, status every 5 s, live viewer stream |
| Accessibility target | WCAG 2.2 AA (4.5:1 text, 3:1 large text and UI parts); Windows high contrast, dark mode, transparency and animation settings honoured |
| Progress file | `DESIGN_PROGRESS.md` |

Screens: admin main grid, live viewer, file browser, reports, report detail, screenshot history, rules,
password and prompt dialogs, send progress, employee message popup. Employee side: tray menu, viewing
banner, lock screen, admin message, message-to-admin, installer.

## 1. Profile: Productivity / dashboard

| Setting | Value |
|---|---|
| Glass budget on screen | 2–3 (top bar groups count as one surface each; max 3 groups (Apple)) |
| Motion intensity | Medium: template durations × 0.8 |
| Bounce (release damping) | 0.7 |
| Body text | 10 pt Segoe UI Variable Text (≈13.3 px); minimum 8.25 pt (11 px); no light weights |
| Contrast target | 4.5:1 |
| Click target | 32 px pointer minimum; capsule controls are 36 px tall |
| Live-data motion | Cross-fade only (thumbnails swap in place, text changes in place) |
| First load | Skeleton shimmer on PC cards until the first picture arrives |

## 2. Core rules (all screens)

1. **Two layers.** Content (PC cards, lists, report tables, charts, screenshots) is solid tonal surfaces.
   Glass (top bars, toolbars, dialogs, toasts, menus, the employee's banner) is the functional layer.
2. Glass sparingly, within the budget. 3. No glass on glass. 4. Regular glass only (no photo/video
   behind chrome, so no Clear glass). 5. Glass is monochrome; tint only the one primary action or a real
   status. 6. Titles, counts and status text sit beside the bar as plain text, never on glass.
7. Concentric corners: inner = outer − padding, min 8 (`Shape.Inner`). 8. No solid bar backgrounds or
   dividers; group by spacing. 9. One selection language: the sliding selection pill (`Segmented`).
10. Motion answers the user; polled data never bounces or slides. 11. Surfaces come from their source.
12. Every glass surface has opaque (transparency off), high-contrast and reduced-motion paths.
13. Never colour alone: every status is a dot + text.

## 3. Layer map

| Surface | File / component | Layer | Treatment |
|---|---|---|---|
| Admin top bar (3 groups: Add/Search, All PCs/Reports/Rules, Files/Log/Settings) | `Admin/MainForm.cs` → `GlassGroup` | Glass (small) | Capsule groups; app name and "3 of 5 online" as plain text |
| PC cards | `Admin/MainForm.cs` → `PcTile : Card` | Content | Tonal card r20 p12, thumbnail r8, status chip, tonal "View" + "More" |
| Empty state | `Admin/MainForm.cs` | Content | Card with steps and the one tinted action "Add PC by IP" |
| Toasts (file received, rules sent…) | `Common/Theme.cs` → `Toast` | Glass (small) | Layered popup, rise 12 + fade, replaces the previous one |
| Menus (More, All PCs, Settings, tray) | `Common/Controls.cs` → `GlassMenuRenderer` | Glass (large) | Rounded popup (Windows 11 corner), monochrome items |
| Viewer toolbar | `Admin/ViewerForm.cs` | Glass (small) | Groups; "Take control" tints red only while controlling (real status); quality = `Segmented` |
| Remote screen | `Admin/ViewerForm.cs` → `RemoteScreen` | Content | Dark content surface, 3 px urgent (red) ring while controlling, matching the red notice the employee sees |
| File browser bar, path field, list | `Admin/FileBrowserForm.cs` | Glass bar / content list | `ThemedList` in a card; capsule progress |
| Reports, report detail, history | `Admin/ToolsForms.cs` | Glass bar / content cards | `DayPicker` group; KPI status pills; chart and lists in cards |
| Rules | `Admin/ToolsForms.cs` → `RulesForm` | Glass (large dialog) | Tonal sections, toggle, steppers; "Save rules" is the tinted action |
| Dialogs (password, prompt, confirm, info, progress, message popup) | `Common/Dialogs.cs` | Glass (large) | r28 sections, action row trailing, one tinted action |
| Employee banner ("viewing" / "controlling") | `Agent/AgentUi.cs` | Glass (small), status-tinted | Layered pill, click-through, dot + text |
| Lock screen | `Agent/AgentUi.cs` | Content (full screen) | Dark wash, centred large panel |
| Employee dialogs (message from admin, message to admin) | `Agent/AgentUi.cs` | Glass (large) | Dialog base |
| Installer | `Agent/Installer.cs` → `SetupForm` | Glass (large) | One window, steps with checkmarks |

## 4. Tokens (in `Theme.cs`)

**Glass, Tier B (default):** fill `surfaceContainerHigh` at 88% (small) / 97% (large) over the ambient wash;
1 px rim gradient white 35% (light) / 14% (dark) → 0%; soft shadow elevation 6 / 12, 18% (light) /
40% (dark). Tinted = fill blended 35% toward `primary`, content `onPrimaryContainer`.
**Identity** (Windows "Transparency effects" off): opaque `surfaceContainerHigh` + 1 px `outlineVariant`,
no rim, no shadow. **High contrast:** Windows system colours, opaque, 1.5 px `onSurface` outline, no tint.

**Radii (project, tuned for density):** dialog 28 · card 20 · section 16 · capsule 50% · chip capsule.
Inner radii always via `Shape.Inner(outer, padding)` (min 8).

**Colour roles:** light, dark and high-contrast palettes in `Palette.Light/Dark/Contrast`; components only
read roles (`surface…`, `onSurface…`, `primary…`, `outline…`, `error`, status `success/caution/urgent/info/neutral`
with a matching wash). `Readable(fg, bg, 4.5)` corrects computed colours.

**Type:** Segoe UI Variable Text (fallback Segoe UI). Display 15 pt semibold · Title 11.5 pt semibold ·
Body 10 pt · Label 9 pt · Min 8.25 pt. Segoe UI digits are tabular by default (tables and timers line up).
Windows "Text size" accessibility setting scales all of these.

**Spacing:** 4, 8, 12, 16, 20, 24, 32, 48 only (`Sp.*`).

## 5. Motion (in `Theme.cs` → `Motion`, `Spring`)

Springs (stiffness / damping): press 1500/1.0 · release 400/0.7 (profile) · select 500/0.78 ·
morph 380/0.82 · settle 800/1.0 (reduced motion). Durations ×0.8: micro 96 ms · short 160 ms ·
medium 240 ms · long 300 ms. One shared 60 fps timer that only runs while something animates (no idle CPU).

| Pattern | Where | Notes |
|---|---|---|
| A. Press | `GButton` | Scale 0.96 on press, release spring; hover +4% `onSurface`; 2 px primary focus ring |
| B/C. Selection pill | `Segmented` (viewer quality) | Slides on `spring.select` |
| D. First load / live | `PcTile` | Skeleton shimmer until first frame; later frames swap in place |
| F. Menus | `GlassMenuRenderer` | Windows animates the popup; we style it |
| G. Dialogs | `DialogForm` | Windows opens the window; our content fades in; errors shake (text only when reduced) |
| I. Toasts | `Toast` | Rise 12 + fade 160 ms; replace, never stack |

**Reduce motion** = Windows "Animation effects" off: springs → settle, no shake, no shimmer sweep, toasts appear in place.

## 7. Layout

Window background is the ambient wash. Bars sit inset 16 from the edges; content starts below the bar
(WinForms can't scroll content under translucent chrome, so there is no scroll edge effect: "none where
nothing floats"). Cards flow in a grid with 16 gaps. No dividers.

## 8. Accessibility

| Mode | Windows source | Effect |
|---|---|---|
| Reduce transparency | `Personalize\EnableTransparency = 0` | Identity glass |
| High contrast | `SystemInformation.HighContrast` | System-colour palette, opaque glass, 1.5 px outlines, no tint |
| Dark mode | `Personalize\AppsUseLightTheme = 0` | Dark palette, dark title bars |
| Reduce motion | "Animation effects" (`SPI_GETCLIENTAREAANIMATION`) | §5 reduced mapping |
| Large text | `Accessibility\TextScaleFactor` | Fonts scale; layouts reflow |

Every icon-only control has an accessible name and tooltip; keyboard focus is visible; Tab order is logical.
Test override: environment variable `OC_THEME=light|dark|contrast|opaque` and `OC_REDUCE_MOTION=1`.

## 10. Building blocks

| # | Block | Location |
|---|---|---|
| 1 | Tokens, palettes, type, spacing | `src/Common/Theme.cs` |
| 2 | Motion: `Spring`, `Motion` timer, reduced-motion swap | `src/Common/Theme.cs` |
| 3 | Glass surface (small/large/tinted/identity/contrast) | `src/Common/Theme.cs` → `Glass` |
| 4 | Concentric radius | `src/Common/Theme.cs` → `Shape` |
| 5 | Segmented control with selection pill | `src/Common/Controls.cs` → `Segmented` |
| 6 | Scroll edge | Not used (nothing floats over scrolling content) |
| 7 | Skeleton | `src/Common/Controls.cs` → `Skeleton` |
| 8 | Readable | `src/Common/Theme.cs` → `Palette.Readable` |

## 11. Don'ts

- [ ] No glass on content: cards, rows, lists, tables, KPIs, status chips.
- [ ] No glass on glass. No more than one tinted control per glass surface.
- [ ] No status colours on chrome except the real status (controlling / viewing). No colour-only status.
- [ ] No motion on polled data beyond a swap. No bounce on content.
- [ ] No hard-coded colours, inner radii, durations or springs in screens.
- [ ] Every glass surface has its transparency-off, high-contrast and reduced-motion path.

## 12. Decisions

| # | Decision | Answer |
|---|---|---|
| 1 | Blur tier | **Tier B everywhere.** WinForms has no backdrop blur, and the hardware floor is old office PCs |
| 2 | New dependencies | **None.** The apps stay single exes that need nothing installed |
| 3 | Titles and counts off glass | App name and "online" count are plain text beside the bar; the bottom status bar is removed (toasts replace it) |
| 4 | Window frame | Keep the standard Windows frame (dark title bar in dark mode, Windows 11 rounded corners) so windows behave like every other Windows app |
| 5 | Performance | Agent runs below normal priority; admin pulls pictures only while its window is visible; unchanged screens are not re-encoded |
| 6 | Employee notices | The viewing/controlling notice is a strongly tinted pill (black / red) with an icon and words, not glass: it must be seen, and never relies on colour alone. The lock screen is always dark |
| 7 | Theme on employee notices | The agent's notices run as the Windows SYSTEM account, which has no light/dark setting of its own, so they always use the light palette. They still follow high contrast. Setup and the tray windows the employee opens follow the employee's own setting |
| 8 | Setup | One window, one password, a four-step checklist, then "This PC is set up". Windows asks for administrator rights once, before the window opens. Changing or removing it always needs the office password |
| 9 | Exception: lock screen colours | The lock screen uses fixed dark colours (not tokens) so it looks the same on every PC and in every theme |
