# Fix Plan — Re-Import Diff Window (Round 3)

Date: 2026-11-18 (round 3)
Status: **OPEN** — all five items below are user feedback from the running app after the
round-2 rework (R2-2 / R2-4 / R2-5) shipped. None implemented yet.
Scope: `SlideCreater\LSBReImportDiffUI.xaml(.cs)` (the W5.2–W5.4 re-import diff window). No
engine changes are expected in `LutheRun\ReImport\` for any item — every fix is UI-side over
engine utilities that already exist (`LineDiff.MapLines`, `XenonMarkerParser.TryFindSpan`,
`Result.{Base,Current,New}Text`, `CharDiff.ChangedRegionsPaired`).

**Working-tree note:** the round-2 rework is **uncommitted** on branch `re-import`. Consider
committing it before starting round 3 so each item's diff stays reviewable (user's call —
the plan below assumes round 3 stacks on the rework either way).

## Standing constraints (apply to every item)

- **Zero new build warnings.** Gate: `dotnet build SlideCreater\SlideCreater.csproj --no-incremental`
  → 0 errors, **339 warnings = pre-existing baseline** (the 2 in `MainWindow.xaml.cs` at :2749
  CS4014 + :2775 CS0168 are the known pre-existing ones).
- **Engine stays pure/UI-free/never-throws.** `LutheRun\ReImport\` must not reference WPF. UI may
  *call* pure engine utilities but adds no WPF to the engine. (None of R3-1…R3-5 should touch it;
  if an item's helper is moved there for testability, the 403/403 test baseline moves too.)
- **House style:** WPF built programmatically (no XAML bindings), non-modal windows `Owner = this`,
  avoid CS4014 (the fully-awaited `Task.Run(async …)` + `Dispatcher.InvokeAsync(async …)` shape used
  by `ShowHtmlInBrowser` is the safe pattern — do **not** copy `MainWindow.xaml.cs`'s fire-and-forget).
- **WPF can't run headless.** Automated gates per item: the build above + `dotnet test
  LutheRunTests\LutheRunTests.csproj --nologo` (**currently 403/403** — 393 baseline + the 10
  `CharDiff.ChangedRegionsPaired` tests from the R2-2 rework). Everything else is verified in the
  running app and shipped with a new case appended to `SlideCreater\Docs\reimport-manual-tests.md`
  (currently R0–R32; **round-3 cases start at R33**).

---

## R3-1. Context stepping extends past the element's own code — drop the Element | Whole file toggle

**Status (2026-11-18): OPEN.**

**Problem.** The R2-4 rework split the panes into two modes — `PaneView.Element` vs
`PaneView.WholeFile` (`_paneView` :117, `MakeViewCombo` :1462, `ViewCombo_SelectionChanged`
:1482, `RebuildPaneGrid` branching :946-950). In Element mode each pane shows *only the element's
own text* (`PanesFor` :1313 → `entry.{Base,Current,New}Text`), and the ±10 "Pane context" stepper
(`_paneContext` :109, `PaneContextStep_Click` :1907) only widens the window *around the change
runs inside the element* (`WindowPaneLines` :1823 — "… N lines hidden — click +10 to reveal").
There is no way to see the file lines *above/below the element* without switching modes — and
switching modes changes the panes' content, coloring, and scroll sync. The user wants no mode
toggle at all: **the +10/−10 buttons should extend the visible range past the element's own code
bounds as needed, seamlessly** — "just wants to see their requested selection of context."

**Fix.** (UI only — every engine piece already exists; this supersedes the R2-4 toggle, which
is removed.)

- Remove `MakeViewCombo`/`ViewCombo_SelectionChanged`/the `PaneView` enum + `_paneView` field and
  the `RebuildPaneGrid` branch (:948-950). The header row keeps the Reference combo, the
  `Pane context:` ±10 stepper, and the color legend always visible (the `_elementHeaderControls`
  collapse logic at :866-873 / :1502-1505 goes away).
- Per-side pane text becomes the **whole-file text** (`WholeTextFor` :1049, i.e.
  `_report.Result.{Base,Current,New}Text`) instead of the element text; the set of sides shown
  per classification stays `PanesFor` (:1313) — but each pane's text is that side's whole file
  (fall back to the element text on a side that has no whole file at all).
- The element's span in each side's file is located exactly as `MakeWholeFilePane` :1098 already
  does: `XenonMarkerParser.TryFindSpan` (exact marker range) with the chunk
  `LineStart/LineEnd` hint fallback, applied only on the side the hint was parsed from
  (`StoredHintAppliesTo` :1075). The span keeps its amber tint + left-edge accent
  (`ChunkSpanBrush`/`ChunkSpanEdgeBrush` :1547-1548, :1170-1172) so the element's own code stays
  identifiable inside the extended context.
- Coloring: reference-keyed on whole files — the pane's lines diffed against the *reference
  side's whole file* (`MergedAgainstReference` :1568 with `includeReferenceOnly: false`, the
  whole-file-mode path at :1133-1138). The "(reference)" title flag becomes
  `pane.Side == _referenceSide` (simpler than today's text comparison at :1368-1369).
- **Context windowing re-anchored on the span.** Generalize `WindowPaneLines` :1823 (or replace
  it) so that, for context N, the pane keeps `[spanStart − N, spanEnd + N]` (clamped to the file)
  and collapses everything outside into the existing "… N lines hidden" markers. ±10 then extends
  the visible range past the element's top/bottom as long as file lines remain, and shrinks it
  back down. Fallback when the span can't be located on a side (element absent there, markers
  malformed): today's diff-run-anchored windowing, unchanged.
- **Scroll sync must survive the windowing.** `TopLineAt`/`OffsetOfLine` (:1232/:1251) currently
  assume host child *i* = file line *i*. With omitted markers inserted, each pane records a
  visible-row→file-line map at render time (−1 for marker rows); `TopLineAt` returns the first
  real file line at/after the anchor and `OffsetOfLine` scrolls to the first visible row whose
  file line ≥ the mapped target. The `LineDiff.MapLines` maps (:1041) and `_syncLock` guard
  (:1274) are unchanged.
- The item-2a hunk-context combo (CONFLICT hunk cards only — distinct control, see :884-885) is
  untouched.

**Acceptance.**

- The Element | Whole file combo is gone; header shows Reference + Pane context ±10 + legend in
  every classification.
- Selecting an element shows its lines (span tinted) in each shown side, colored against the
  selected reference — at context 0 this looks like today's Element mode.
- Clicking +10 adds ~10 file lines above the span top and ~10 below the span bottom (clamped at
  the file's edges); repeated clicks extend further; −10 shrinks back toward the element only.
  No mode switch, no pane identity change, no "hidden" markers inside the requested range.
- Cross-pane scroll sync works in the extended view; the reference combo, context stepper,
  decisions/hunk cards, assets, and preview are all unaffected.
- A side where the element can't be located renders without a crash (fallback windowing).

**Priority:** P0 — the user's main workflow complaint; it replaces a shipped control, so it gets
its own dedicated manual pass.

---

## R3-2. Source HTML preview columns: BASE left, NEW right

**Status (2026-11-18): OPEN.**

**Problem.** `BuildPreviewPage` :3436 renders **NEW (this run)** in the left column and
**BASE (snapshot)** in the right; the title string reads "Source HTML — rendered (NEW | BASE)"
(`txtPreviewTitle` :3023, page `<title>` :3449). The user reads old→new left-to-right: they want
**BASE on the left, NEW on the right**. The same reversed order exists in the raw-markup debug
window (left = "NEW (this run) — full element markup" :3290, right = "BASE (snapshot) — stored
preview" :3302) and in the no-WebView2 fallback text (NEW first, then "— BASE (snapshot) —",
`ShowPreviewFallback` :3235).

**Fix.** (UI only, same page builder — trivial.)

- Swap the two columns in `BuildPreviewPage` :3471-3501: BASE column first, NEW column second;
  each column keeps its own `<details>` raw-markup section with it.
- Update every label that states the order: `txtPreviewTitle` :3023, page `<title>` :3449,
  `ShowPreviewFallback` :3235 text order, and the raw-debug window's two column headers
  :3290/:3302 (left = BASE raw, right = NEW raw).
- Grep the file for "NEW | BASE" and flip any remaining occurrence (legend/help strings).

**Acceptance.**

- In-app preview: left column header "BASE (snapshot) — rendered", right "NEW (this run) —
  rendered", content verified against the raw-markup debug window for the same selection.
- "Open in browser…" window: same order (it shares `BuildPreviewPage` — free).
- Raw-debug window: left = BASE raw, right = NEW raw. No "NEW | BASE" string remains anywhere.

**Priority:** P2 — cosmetic, but it touches the same functions as R3-3, so do it in the same pass.

---

## R3-3. Bug: in-app preview never updates when selecting a different element ("Open in browser…" does)

**Status (2026-11-18): OPEN.**

**Problem.** After the first rendered preview appears, clicking another sidebar element does not
change the in-app preview — it keeps showing the first element. "Open in browser…" (button at
:3320, backed by `_previewHtmlNew`/`_previewStoredNew`/`_previewBaseRaw`, which `RefreshPreview`
:3006 sets **synchronously** at :3017-3019) shows the correct element every time. This is a
*residual* bug: the R2-5 rework already fixed "previews never populated at all" (the
`BridgeSourceElements` data bridge + deferred first render via `_pendingPreview` /
`Window_IsVisibleChanged` :3117 / `FlushPendingPreview` :3135). Selection → `BuildDetail` →
`RefreshPreview(entry)` :802 demonstrably runs (the button fields update) — only the WebView
navigation leg fails to take effect.

**Root cause (strong candidate — verify while implementing).** The in-app pane navigates to one
**stable** temp page: `_previewTempPage` is allocated once
(`"lsbreimportdiff-main-" + GUID`, :3182-3187) and merely rewritten per selection; the navigation
is then `_previewView.Source = new Uri(tmpFile)` :3199 — **the same URI every time**. A
same-URL re-navigation is a no-op / can be served from WebView2's session cache (the WPF wrapper
may not even call `Navigate` when the value is unchanged), so the pane keeps the first page's
content. The known-good path never reuses a URL: `ShowHtmlInBrowser` allocates a **fresh GUID
per call** (:3539-3542), which is exactly why "Open in browser…" always shows the current
selection.

**Fix.** (UI only.)

- In `ShowPreviewInWebView` :3145: allocate a **fresh temp page per navigation** (new GUID per
  call, matching `ShowHtmlInBrowser`), write it, navigate to the new URI; delete the previous
  page file best-effort (tracked in a field) when it is superseded or in `Preview_Closing`
  :3341 (which already deletes `_previewTempPage` — same semantics with the new scheme).
- Keep the `_previewGen` guard (:3008/:3126/:3166) for the slow first-init race — it stays
  correct with per-navigation allocation.
- Prefer the fresh-URI fix alone (it matches the known-good path); do **not** add
  `CoreWebView2.Reload()` hacks unless the fresh-URI approach still misbehaves.
- If verification shows the pane updates with a fresh URI but the first render still needs the
  deferred path, keep `_pendingPreview`/`Window_IsVisibleChanged` as-is.

**Acceptance.**

- Select element A → preview shows A. Select element B → preview shows B (cross-check against
  the raw-markup debug window and "Open in browser…" for the same selection).
- Rapid A→B→C clicking converges on the last clicked element — no stale render, no blank pane,
  no init crash.
- The deferred first-render path (element selected before the window is visible) still populates.
- No temp-file accumulation: while the window is open, only the current page + the CSS sidecars
  exist in `%TEMP%`.

**Priority:** P0 — it's a bug in the main display, and it blocks meaningful verification of
R3-2/R3-4 (both change what the preview shows).

---

## R3-4. Preview images don't render — reference the import's on-disk assets

**Status (2026-11-18): OPEN.**

**Problem.** Hymns/elements that contain images render broken-image icons in both the in-app
preview and "Open in browser…": the inlined element HTML (`FullNewHtml` :3631 for NEW;
`LookupBasePreview` :3374 for BASE) references assets **relative** to the source file (the
Chrome-save sidecar `<service>_files/…` or `images/…`), but the preview page lives in `%TEMP%`,
so the relative `src` 404s. The CSS sidecar already gets handled — copied to temp and linked by
absolute URI (`CollectCssFiles` :3659, `<link>` emission :3464-3468); images get no equivalent.

**Fix.** (UI only, inside the page builder — the import folder is ephemeral but outlives the
window, so **reference the assets on disk** rather than copying them, per the user.)

- New helper (static, next to `BuildPreviewPage` :3436): given the inlined HTML and the source
  directory (`Path.GetDirectoryName(_sourceHtmlPath)` :63/:3670), rewrite relative image
  references — `src="…"` / `src='…'` and `url(…)` in inline `style` — to an **absolute
  `file:///` URI** when the referenced file exists on disk (resolve against the source
  directory; the `<service>_files` sidecar is the expected home, but accept any file that
  exists under the source directory).
- Leave a reference alone when the resolved file doesn't exist (today's broken-image state is
  the floor, not a regression).
- Apply to **both** column HTMLs in `BuildPreviewPage` (NEW and BASE) — the in-app pane and the
  browser window both inherit it.
- Attribute-aware rewrite: a small regex over `src="…"|src='…'` is acceptable under the
  local-HTML trust model R2-5 already accepted (untrusted local HTML in a WebView2 page is a
  documented trade-off); document that in the helper's XML comment.
- No engine changes; `CollectCssFiles` and its cleanup stay as-is.

**Acceptance.**

- An element whose image file exists in the import's sidecar directory renders the image in
  both the in-app preview and "Open in browser…".
- Elements without images are unchanged (no new 404s, no layout shift); CSS styling still
  applies (the sidecar `<link>` path is untouched).
- If the sidecar file is missing (import cleaned up mid-session), the pane degrades to today's
  broken image — no exception, no dialog.

**Priority:** P1 — visible quality gap in the main display, but independent of R3-3's
mechanics (do it while the R3-3/R3-2 page-builder context is warm).

---

## R3-5. Diff colors are "still weird" — add a color picker for added/modified/removed

**Status (2026-11-18): OPEN.** (User's screenshot of the current colors taken 2026-11-18.)

**Problem.** After the R2-2 rework the palette is a strong KDiff3-like set —
`LineAddedBrush` `#66E266`, `LineDeletedBrush` `#F26B6B`, `LineModifiedBrush` `#FFD24D`,
`AddedCharBrush` `#1E9E1E`, `DeletedCharBrush` `#C22B2B` (:1536-1540) — but the user still finds
the 3-way diff colors "weird". The palette is hardcoded `static readonly` fields: there is no
way to tune it without a code change. One concrete contributor is likely the **amber-on-amber
collision** between Modified lines (`#FFD24D`) and the element-span tint (`ChunkSpanBrush`
`#FFF1B8` + `#E0B84F` edge, :1547-1548) — the picker should at least let the user pick a
modified color that clearly distinguishes from the fixed span amber.

**Fix.** (UI only.)

- Convert the diff-color brushes (:1536-1540) from `static readonly` to **instance**
  `SolidColorBrush` fields (instance avoids cross-window bleed; `LineClassBrush` :1797 and
  `AppendCharHighlightedRuns` :1775 already resolve them through instance methods — the change
  is mechanical). `ChunkSpanBrush`/`ChunkSpanEdgeBrush` stay `static readonly` in v1 (the span
  tint is a "where the element is" marker, not a diff color).
- Add a **"Colors…" button** in the panes header row (next to the legend, :912-919) opening a
  non-modal `Window` (`Owner = this`, house style) — WPF has no built-in color picker, so build
  one per channel: a swatch (a `Button` whose `Background` is the current brush) + a hex
  `TextBox` accepting `#RRGGBB` (validate with `ColorConverter`; reject invalid input quietly —
  no exceptions, no partial application) + a **"Reset to defaults"** button.
- Three rows: **Added / Modified / Removed** — pre-populated with the current defaults
  (`#66E266` / `#FFD24D` / `#F26B6B`). On confirm: set the three `LineClass` brushes *and* the
  two character-level accents (`AddedCharBrush`/`DeletedCharBrush`) from the same hues, then
  `RebuildPaneGrid(_currentEntry)` in place — the same pattern as `PaneContextStep_Click` :1907.
- The legend string (:914) keeps its role-based wording ("added = green · removed = red ·
  modified = amber") — it stays accurate under user-chosen colors.
- **No persistence in v1** (defaults restored per session); note this in the picker window's
  caption so it isn't mistaken for a bug.
- No engine changes.

**Acceptance.**

- "Colors…" opens a non-modal picker pre-populated with the current palette.
- Picking a new added/modified/removed color re-renders the current panes immediately, including
  the character-level accents inside Modified lines; a "Reset" restores the defaults.
- Invalid hex input is rejected without an exception or a half-updated palette.
- A modified color visibly distinguishable from the span amber can be chosen (the collision is
  user-resolvable).
- Reference combo, context stepper, scroll sync, decisions, assets, preview: all unaffected.

**Priority:** P1 — the user's explicit ask; self-contained rendering work.

---

## Suggested order

1. **R3-3** (preview not updating) — the bug; small, isolated, and it unblocks *verification* of
   R3-2/R3-4 (both change what the preview shows; without this fix you can't confirm them by
   switching elements).
2. **R3-2** (column order) — trivial, same functions as R3-3 (`BuildPreviewPage` + the title
   strings); ship in the same pass.
3. **R3-4** (images) — extends the same page builder while that context is warm.
4. **R3-5** (color picker) — self-contained; independent of the preview work.
5. **R3-1** (context extension, toggle removal) — the biggest structural change (removes the R2-4
   toggle, re-anchors `WindowPaneLines` on the span, adds the row→file-line sync mapping). Do it
   last, after the preview items are stable, and give it the dedicated manual pass its P0
   priority deserves.

Each item, when implemented, gets: the standing-constraint gates re-run (build **0 errors / 339
warnings** baseline; tests **403/403** — the count only moves if an item touches engine code or
its tests, which none are expected to), a manual check in the running app, and a new case appended
to `SlideCreater\Docs\reimport-manual-tests.md`. Round-3 cases continue from **R33**, in
implementation order: **R33 = R3-3**, **R34 = R3-2**, **R35 = R3-4**, **R36 = R3-5**,
**R37 = R3-1**.
