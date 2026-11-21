# Re-Import Diff Window — UI Redesign Proposals (Round 3, FOR REVIEW)

Date: 2026-11-20
Status: **PROPOSALS — not implemented.** This document is for review. No code has been
changed. Pick one proposal (A / B / C) plus the common changes (S1–S5), and we implement.
Scope: `SlideCreater\LSBReImportDiffUI.xaml(.cs)` (the W5.2–W5.4 re-import diff window).

**Explicitly out of scope this round** (per current direction): the 3-way diff line
coloring/character-tint semantics and the Colors… picker (a separate, later item).
The reference selector, pane-context stepper, cross-pane scroll sync, the decision
state machine, the asset click-to-preview window, and the raw/browser debug windows all
stay as they are.

---

## 1. Current state (as shipped, mapped to code)

```
Window 1280×800 (min 960×520) — DockPanel
├── TOP (Auto) — summary bar
│   txtSummary   "126 elements: 53 unchanged · 13 updated · 0 edited · 0 conflicts · 5 added · 55 removed"
│   txtOptions   "Options: no changes"  (or a per-option change list)
│   txtSourceHtml "Source HTML: changed since the import (sha dce2e5ab… → 2b30359e…)"
│   Filter: [combo ▾]  "126 of 126 shown"
├── BOTTOM (Auto) — [Apply defaults…] [Apply selection…] [Export report (HTML)] [Cancel]
└── centerGrid (2 columns)
    ├── COL 0: elementList (320px default, min 220px)
    │   every row = [GENERATED_UPDATED badge] [#scope(upnext-hymn)… caption] [→ NEW] [✎ source]
    │   (BuildRow — one flat line per element, 126+ identical-looking rows)
    └── COL 1 (Star): detailArea — 4 stacked rows
        ├── row 0 (Auto, ≤190px): classification title · warning chips · META GRID (id/type/block/
        │   order/inferred/marked/malformed/generator/fingerprint/lines/change-reason) ·
        │   "Decision: AdoptNew (classification default — change it with the controls below)"
        ├── row 1 (Star, ≥240px): Reference ▾ · context −10/+10 · legend · Colors…
        │   ┌ BASE ┬ CURRENT ┬ NEW ┐  3 panes, each = title + colored-line ScrollViewer
        │   + classification note ("NEW is identical to both panes." etc.)
        ├── row 2 (Star, ≥140px): "Source HTML — rendered (BASE | NEW)"  [View raw (debug)…] [Open in browser…]
        │   WebView2 page: 2 columns, EACH .shell { max-height: 420px; overflow: auto }
        │   → long documents scroll INSIDE a zone that is itself ~140–200px tall
        │   no HTML → full-zone placeholder box "No source HTML stored for this element …"
        └── row 3 (Auto, ≤240px, capped by FitDetailZones): hunk cards (CONFLICT) ·
            Adopt NEW / Keep current / Hand-merge… buttons · hand-merge editor ·
            asset rows (28×28 thumb + name + status) · "This element references no image assets."
```

Budget math (why the diff is starved): `FitDetailZones` reserves 190 (top) + 140
(preview) + a floor of 100–240 (bottom) from the window height *before* the Star pane
row gets its share. At the default 800px window the 3 panes end up around ~200–250px
tall, fighting with four other zones for the same vertical space — even though the
panes are the reason this window exists.

## 2. Pain points (your words → what they hit in the code)

| # | Pain | Code locus |
|---|------|-----------|
| 1 | The 3-way diff is the main focus — needs more real estate | 4-zone `detailArea`; `FitDetailZones` budget math |
| 2 | HTML previews: long documents → too much scrolling | `BuildPreviewPage` `.shell max-height:420px` inside a ≥140px zone (double scroll) |
| 3 | No HTML source → empty box wastes the whole zone | `ShowPreviewPlaceholder` keeps the zone visible |
| 4 | Assets: click already gives a large preview → the list doesn't need much space, "tuck to the side?" | `BuildAssetPanel` / `MakeAssetRow` in the 240px bottom zone |
| 5 | Element/source metadata is mostly gibberish to operators — shouldn't take prime space | `topPanel` meta `UniformGrid` (11 fields) + jargon decision label, up to 190px tall |
| 6 | Side pane: keep it, but make the styling *pop* | `BuildRow` (one flat line), `RefreshList`, plain `ListBox` chrome |

## 3. Design goals (UX principles driving every proposal below)

1. **Primary-task dominance.** The 3-way diff is the operator's job → it must be the
   largest, most prominent surface in the window (visual hierarchy; Fitts' law for the
   most-used controls).
2. **Progressive disclosure.** Secondary data (metadata, assets) and even the preview
   (your #2) are one gesture away, not always resident (Nielsen #8 *aesthetic &
   minimalist design*; #7 *flexibility & efficiency*).
3. **No dead space.** Never reserve a zone for content that may not exist — empty boxes
   are negative space with zero value (pain #3).
4. **Actions near the content they act on.** The Adopt/Keep/Merge buttons act on what
   you're reading → they must be visible *while* reading, not buried under a 240px pile
   of cards and asset rows.
5. **Scannable list.** Group by outcome with counts; the eye should find conflicts
   first; "53 identical rows of UNCHANGED" should be collapsible, not wall-to-wall.
6. **One color language.** The classification palette (already in `BadgeBrush`) reused
   consistently in sidebar, header, chips, and status bar.

---

## 4. Common changes (applies to ALL three proposals)

### S1. Sidebar — make it pop

- **Group sections with sticky headers**, colored per classification with a count chip,
  in operator-priority order:
  `⚠ Conflicts (3) · → Updated (13) · ✎ Edited (0) · + Added (5) · − Removed (55) · ✓ Unchanged (53) · ⋯ User-owned (n)`.
  The **Unchanged group is collapsed by default** (one click to expand) — in the
  screenshot it is ~75% of the list and none of it is decidable.
- **Row restyle** (2-line card, replaces the flat 4-element line in `BuildRow`):
  ```
  ┌────────────────────────────────────┐
  │ ▎ #scope(upnext-hymn)        → NEW │   ← name (13px semibold) + action pill (right)
  │ ▎ source changed · 2 assets        │   ← muted line: reason + asset count + ⚠ flags
  └────────────────────────────────────┘
  ```
  3px left accent bar in the classification color; hover = light background; selected =
  stronger fill + accent bar. The classification word itself disappears from the row
  (the group header carries it) — less noise per row.
- **Filter = the group headers** (click a header → show only that group; click again or
  "All" → reset). Replaces the `filterBox` combo, which today duplicates what the
  headers already do. "N of M shown" text stays.
- **Keyboard**: ↑/↓ move; Alt+↑/↓ jump to previous/next *decidable* row
  (conflict/updated/added/removed), skipping the unchanged wall.

### S2. Demote the metadata

- The detail header keeps only what an operator reads: **element name (large) ·
  classification chip · human change reason** ("Source file changed since import" /
  "Generator options changed" / "New element in this run" / "Dropped by the new run")
  **· warnings** (⚠ malformed — never auto-merged; identity is a guess) **· asset count**.
- The 11-field meta grid (id/type/block/order/inferred/marked/malformed/generator/
  fingerprint/lines/change-reason) moves to a collapsed **"Details"** affordance
  (details tab in A, strip in B, popover in C) — still one click away, still in the
  row tooltip.
- Decision label de-jargoned: `AdoptNew (classification default — change it with the
  controls below)` → `Default: Adopt NEW — change with the buttons`.

### S3. Kill the empty boxes

- No stored HTML → the preview zone **collapses to zero** (diff takes the space); no
  placeholder text at all.
- No assets → **no section, no sentence**; at most a small "no assets" chip in the
  header. (Today: "This element references no image assets." + a disabled-looking box.)

### S4. Decision bar (always visible)

One compact bar under the element header:
`[Adopt NEW]  [Keep current]  [Hand-merge…]` (+ `[Remove…]` where applicable)
+ the de-jargoned decision status. The **default action gets the accent style** so the
"do nothing and click on" path is obvious. CONFLICT keeps its per-hunk "adopt NEW"
checkboxes inline in the diff (they are per-hunk; the bar buttons act on the whole
element, exactly as today). This moves the commit action from the bottom of a
scrolling pile to a fixed position — the single biggest "where was that button?" fix.

### S5. Status bar (top)

`126 elements` + **clickable colored count chips**
`[✓ 53 unchanged] [→ 13 updated] [⚠ 3 conflicts] [+ 5 added] [− 55 removed]`
(clicking a chip = that filter — mirrors S1), then ONE muted line:
`Source HTML changed since import (sha dce2e5ab… → 2b30359e…) · options: no changes`.
Today's three loose lines + combo become two clean lines; the options list expands on
click when it exists.

---

## 5. The three layout proposals (they differ only in how the diff / preview /
assets / details zones are arranged)

### Proposal A — "Diff-first tabs"  ⭐ RECOMMENDED

```
┌──────────────────────────────────────────────────────────────────────────────────────┐
│ 126 elements   [✓ 53 unchanged] [→ 13 updated] [⚠ 3 conflicts] [+ 5 added] [− 55 removed] │
│ Source HTML changed since import (sha dce2e5ab… → 2b30359e…) · options: no changes        │
├────────────────┬─────────────────────────────────────────────────────────────────────┤
│ ⚠ Conflicts 3  │ sys:header                      [→ NEW] [Keep current] [Hand-merge…]  │
│   sys:header   │ Default: Adopt NEW — change with the buttons   ·  ✎ source changed   │
│   #stitched…   │ ·  2 assets (▣▣)   ·  ⚠ none   [Details: metadata ▾]                │
│ → Updated 13   │ ┌───────────────────────────────────────────────────────────────────┐ │
│   #scope(…)    │ │  [ Diff ]   [ Preview ]   [ Details ]                             │ │
│ + Added 5      │ │ ┌─────────────────┬───────────────────┬───────────────────────┐  │ │
│   #stitched…   │ │ │     BASE        │      CURRENT      │         NEW           │  │ │
│ − Removed 55   │ │ │                 │                   │                       │  │ │
│   #scope(…)    │ │ │   3-way diff —  │                   │                       │  │ │
│ ✓ Unchanged 53 │ │ │   all the       │   (scroll-synced, │                       │  │ │
│   (collapsed)  │ │ │   remaining     │    reference/ctx/ │                       │  │ │
│   ⋮ 52 more ⋮  │ │ │   height        │    Colors… row)   │                       │  │ │
│                │ │ └─────────────────┴───────────────────┴───────────────────────┘  │ │
│                │ │ CONFLICT only: per-hunk cards + hand-merge editor (same tab)      │ │
│                │ └───────────────────────────────────────────────────────────────────┘ │
├────────────────┴─────────────────────────────────────────────────────────────────────┤
│                                                        [Apply defaults…] [Apply sel…] │
│                                                        [Export report (HTML)] [Cancel] │
└──────────────────────────────────────────────────────────────────────────────────────┘
```

Tab contents:
- **Diff (default):** the 3 panes at the full remaining height + reference/context/
  Colors row + (CONFLICT) hunk cards and the hand-merge editor, one coherent scroll.
- **Preview:** the rendered BASE | NEW (or NEW-only, with a small "side-by-side / new
  only" toggle) at **full height, single scroll, no 420px shell cap**. **The tab is
  hidden entirely for elements with no stored HTML** (S3) — zero dead space.
- **Details:** the 11-field metadata grid (2 columns) + the asset thumbnails (40px,
  status color, still click → the existing large preview window) + fingerprint etc.

| Pros | Cons |
|------|------|
| Diff gets ~85% of the window height, full width — the #1 pain, solved outright | Diff and preview are not simultaneously visible (one click to flip) |
| Preview gets 100% height when you open it — the #2 pain, solved; long hymns/readings read top-to-bottom in one scroll | ~30px cost for the tab strip |
| Zero dead space (S3 is structural, not a special case) | Slightly less "wow" than C |
| **Lowest implementation cost**: mostly re-homing existing zone builders into a `TabControl`; no new resize/drag machinery; WebView2 already lazy-inits fine on tab switch (keep it alive, just `Visibility.Collapsed`) | |
| Mental model is universal (VS Code, GitHub, file managers) | |

### Proposal B — "Diff + preview column" (side-by-side)

```
┌──────────────────────────────────────────────────────────────────────────────────────┐
│ (S5 status bar)                                                                      │
├────────────────┬───────────────────────────────────────────┬─────────────────────────┤
│ sidebar        │ sys:header      [→ NEW] [Keep current] [Hand-merge…]                 │
│ (S1 styling)   │ Default: Adopt NEW — change with the buttons · ✎ source changed      │
│                │ ┌──────────────┬───────────────┬──────────────────────────────────┐ │
│                │ │    BASE      │    CURRENT    │                NEW               │ │
│                │ │              │               │         3-way diff (~60% width)  │ │
│                │ └──────────────┴───────────────┴──────────────────────────────────┘ │
│                │ hunks · hand-merge (inline, scrolls)  [Details ▾ metadata strip]     │
│                │                                                                     │
│                │                          PREVIEW COLUMN (~35% width, resizable)     │
│                │  ┌───────────────────────────────────────────────────────────────┐  │
│                │  │ BASE | NEW rendered — full height, one scroll                 │  │
│                │  ├───────────────────────────────────────────────────────────────┤  │
│                │  │ assets  ▣ ▣ ▣   (vertical thumbnail rail, 40px, click→large)  │  │
│                │  └───────────────────────────────────────────────────────────────┘  │
└────────────────┴─────────────────────────────────────────────────────────────────────┘
```

- The preview column **auto-collapses when the element has no HTML** → the diff takes
  100% width (S3).
- Assets ride in the preview column's footer rail (your "tuck to the side", literally).
- Metadata = one-line strip under the panes + `Details ▾` expander (S2).

| Pros | Cons |
|------|------|
| Diff AND preview visible at the same time (good for cross-referencing a line with its render) | **3 panes squeezed into ~60% width** → each pane ~190–220px at 1280px window; long lines wrap more; directly against the #1 priority |
| Assets always visible, no extra click | Two scroll regions side by side compete with three pane scroll regions — 5 scrollers on screen |
| Resizable splitter = familiar | |
| Medium implementation cost (splitter + column, same as the sidebar splitter pattern) | |

### Proposal C — "Resizable preview drawer" (DevTools-style)

```
Default state — the diff is the hero:
┌──────────────────────────────────────────────────────────────────────────────────────┐
│ (S5 status bar)                                                                      │
├────────────────┬─────────────────────────────────────────────────────────────────────┤
│ sidebar        │ sys:header            [→ NEW] [Keep current] [Hand-merge…]           │
│ (S1 styling)   │ Default: Adopt NEW — change with the buttons · ✎ source changed     │
│                │ ┌─────────────────────────────────────────────────────────────────┐  │
│                │ │                3-way diff — 100% of the height                  │  │
│                │ └─────────────────────────────────────────────────────────────────┘  │
│                │ ┌─────────────────────────────────────────────────────────────────┐  │
│                │ │  assets ▣▣▣      [Details ▾]                    [▲ Show preview] │  │ ← dock bar
│                │ └─────────────────────────────────────────────────────────────────┘  │
└────────────────┴─────────────────────────────────────────────────────────────────────┘

Preview open — the drawer slides up (drag the handle; like VS Code's panel / DevTools):
┌──────────────────────────────────────────────────────────────────────────────────────┐
│ (S5 status bar)                                                                      │
├────────────────┬─────────────────────────────────────────────────────────────────────┤
│                │ header + decision bar (S4)                                          │
│                │ ┌─────────────────────────────────────────────────────────────────┐  │
│                │ │ 3-way diff (top)                                                │  │
│                ├─ ─ ─ ─ ─ ─ ─ ─ ─ ─ ─ ─ ─ ─ ─ ─ ─ ─ ─ ─ ─ ─ ─ ─ ─ ─ ─ ─ ─ ─ ─ ─ ─ ┤  ← drag handle
│                │ │ PREVIEW (bottom — up to ~80% of height, one scroll)             │  │
│                │ └─────────────────────────────────────────────────────────────────┘  │
└────────────────┴─────────────────────────────────────────────────────────────────────┘
```

- The **dock bar shows only what exists**: the asset strip, `Details ▾` popover, and
  `[▲ Show preview]`. Element with no HTML and no assets → the dock bar is *gone* (S3).
- Drawer height is remembered per window; keyboard-accessible (a toggle shortcut).

| Pros | Cons |
|------|------|
| Diff is never compromised (default state = 100%) | **Most to build**: drag-resize + state + aether of edge cases (drawer open while switching elements, WebView2 init timing, min heights) |
| Preview can be as big as you want, on demand, same element | Two vertical scroll regions sharing one axis (same cost as A pays per flip) |
| Assets visible without leaving the flow | Most moving parts to keep in sync with the existing "deferred first render" WebView2 machinery |
| Most "sleek and sexy" of the three | |

### Comparison

| Concern (your priorities) | A — tabs | B — column | C — drawer |
|---|---|---|---|
| 1. Diff real estate | ⭐ ~85% height, full width | ~80% height, **~60% width** | ⭐ 100% by default |
| 2. Preview readability | ⭐ full height, one click | ⭐ full height, always on | ⭐ full height, resizable |
| 3. Empty-box waste | structural (tab hidden) | structural (column hidden) | structural (dock hidden) |
| 4. Assets tucked to the side | Details tab, 40px | rail, always visible | dock bar strip |
| 5. Metadata demoted | Details tab | strip + expander | popover |
| 6. Sidebar pop | S1 (all) | S1 (all) | S1 (all) |
| Diff + preview simultaneously | ✗ (one click) | ✓ | ✓ while open |
| Implementation cost/risk | **low** | medium | high |
| Mental model | universal (tabs) | familiar (split) | familiar (DevTools) |

## 6. Recommendation

**Proposal A.** It satisfies your stated priority order with the least complexity and
risk:

1. *Diff is the hero* — the diff owns the entire content area by default; no zone
   competes with it for height.
2. *Previews readable* — the Preview tab gives the render 100% of the height with a
   single scroll and no nested 420px shell; long readings/hymns read top-to-bottom.
3. *No wasted space* — hidden tabs for no-HTML elements, no asset rows for no-asset
   elements.
4. *Assets & metadata tucked* — one click into the Details tab (or the asset strip in
   the header for a glance).
5. *Sidebar pop* — S1 grouping/styling is orthogonal and lands in all three.

And A **evolves into C** later if operators want simultaneous diff+preview: the zone
builders (panes / preview / assets / meta) are unchanged, only their container changes
from tab to drawer — so choosing A now costs nothing against a future C. B is the right
pick *only if* "seeing the rendered output while reading a line" is a daily workflow —
say the word and we spec B instead.

## 7. Implementation sketch (Proposal A, for scoping)

All in `LSBReImportDiffUI.xaml(.cs)`; engine untouched; house style kept (no XAML
bindings, non-modal windows `Owner = this`).

- `detailArea` 4-row grid → 2-row grid: [S4 header + decision bar (Auto)] +
  [`TabControl` (Star)]. Remove `FitDetailZones`/`DetailArea_SizeChanged` budget math
  (tabs make it unnecessary) and `topScroll`/`bottomScroll` caps.
- **Diff tab**: `panesHost` moves here unchanged (header row + panes + notes);
  CONFLICT hunk cards + hand-merge panel + decision buttons (S4) re-home to the
  header bar (buttons/label) and this tab (hunk cards/editor). `BuildDetail`'s
  switch over classifications keeps calling the same builders; only their host panel
  changes (`detailBottom` → tab content / header).
- **Preview tab**: row-2 preview zone moves here; `ShowPreviewPlaceholder` →
  `TabItem.Visibility = Collapsed` instead; `BuildPreviewPage`: drop
  `.shell { max-height:420px }`, add a "side-by-side / NEW only" toggle (small HTML
  change, shared with the "Open in browser…" window). WebView2 stays alive across tab
  switches (`Visibility.Collapsed`, never removed from the tree) — the existing
  gen-guarded deferred-render machinery keeps working.
- **Details tab**: the meta `UniformGrid` (S2) + `BuildAssetPanel` output
  (40px thumbnails, status colors, click → existing large preview window unchanged).
- **Sidebar (S1)**: `RefreshList` builds group headers + rows; `BuildRow` restyled
  (2-line card, accent bar, action pill); `filterBox` replaced by header-click
  filtering; Alt+↑/↓ decidable-jump on `elementList.KeyDown`.
- **Status bar (S5)**: `BuildSummaryBar` emits count chips (colored, clickable) +
  one merged options/source line.
- **Gates** (per `ui-improvement.plan.md` standing constraints): `dotnet build
  SlideCreater\SlideCreater.csproj --no-incremental` → 0 errors / 339-warning baseline;
  `dotnet test LutheRunTests\LutheRunTests.csproj --no-build` stays green (engine
  untouched); manual cases appended to `SlideCreater\Docs\reimport-manual-tests.md`.

## 8. Open questions (answer any; defaults are marked)

1. Preview layout default: **side-by-side BASE | NEW (keep today's order)** or NEW-only
   with a toggle to side-by-side? *(default: side-by-side + toggle)*
2. Sidebar: **Unchanged group collapsed by default**? *(default: yes — it's 53 of 126
   rows and none are decidable)*
3. Do you ever want to see the rendered preview **while** reading the diff (which would
   push us toward B or C), or is the preview a "check, decide, next" step (A is fine)?
4. Decision bar position: **top (S4, recommended)** vs keeping it at the bottom?
