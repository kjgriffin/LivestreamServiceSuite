# UI-Improvement Plan — Re-Import Diff Window

Date: 2026-11-16 (round 1) · 2026-11-17 (round 2)
Status: **Round 1 COMPLETE** — items 1, 2a, 2b, 3, 4, 5 implemented, gates green (build 0 errors / 339 warnings baseline; tests 358/358); manual checks R18–R23 pending in the running app (WPF can't run headless).
**Round 2 COMPLETE** — items R2-1…R2-6 (below) added 2026-11-17 from user feedback on round 1; all six implemented, gates green. **R2-1 IMPLEMENTED** (case R24), **R2-6 IMPLEMENTED** (case R25, test count 358 → 359); **R2-5 IMPLEMENTED** (case R26), **R2-4 IMPLEMENTED** (case R27), **R2-2 IMPLEMENTED**
(case R28, test count 359 → 370); **R2-3 IMPLEMENTED** (case R29, test count 370 → 370 unchanged — UI-only).
Scope: `SlideCreater\LSBReImportDiffUI.xaml(.cs)` (the W5.2–W5.4 re-import diff window), plus small
plumbing changes in `MainWindow.xaml.cs` and, where noted, the pure engine in `LutheRun\ReImport\`.

This file records issues and missing features noticed while using the shipped Phase-4 UI
(commit `436639e`). Items are numbered in the order they were noticed; the **Suggested order**
at the bottom is the recommended implementation order. Each item is independently shippable.

## Standing constraints (apply to every item)

- **Zero new build warnings.** Gate: `dotnet build SlideCreater\SlideCreater.csproj --no-incremental`
  → 0 errors, **339 warnings = pre-existing baseline** (the 2 in `MainWindow.xaml.cs` at :2749 CS4014
  + :2775 CS0168 are the known pre-existing ones).
- **Engine stays pure/UI-free/never-throws.** `LutheRun\ReImport\` must not reference WPF. UI may
  *call* pure engine utilities (e.g. `LineDiff.Diff`) but adds no WPF to the engine.
- **House style:** WPF built programmatically (no XAML bindings), non-modal windows `Owner = this`,
  avoid CS4014 (the fully-awaited `Task.Run(async …)` + `Dispatcher.InvokeAsync(async …)` shape used by
  `ShowHtmlInBrowser` at `LSBReImportDiffUI.xaml.cs:1491` is the safe pattern — do **not** copy
  `MainWindow.xaml.cs:3026`'s fire-and-forget).
- **WPF can't run headless** — `dotnet build` is the only automated check; `dotnet test
  LutheRunTests\LutheRunTests.csproj --nologo` (358/358; `--no-build` OK while test code is untouched)
  guards the engine; the rest is verified by running the app and, when shipped, adding cases to
  `SlideCreater\Docs\reimport-manual-tests.md` (currently R0–R17).

---

## 1. More real estate for the 3-way diff; compact the sidebar

**Status (2026-11-16): IMPLEMENTED — gates green (build 0 errors / 339 warnings baseline; tests
358/358); manual case R18 appended (pending run).**

- The window is now 1280×800; `centerGrid` = sidebar column (default **320px**, min 220px — clamped
  in `Splitter_DragCompleted`) + `GridSplitter` + Star detail column; `DetailArea_SizeChanged` →
  `FitDetailZones` caps the bottom scroll zone (`h − 190 − 240`, floor 100) so the Star pane row
  (MinHeight 240, ≥ today's 220) always keeps its minimum.
- `BuildRow` is one compact line (badge + caption + change indicator); the id/type/block meta and the
  change reason moved to the row **tooltip** (the row also keeps a `ToolTip` with the full meta).
- The detail zone is three rows: `topPanel` (classification + chips + **2-column meta grid** + change
  reason + decision label, `topScroll` MaxHeight 190), `panesHost` (Star, MinHeight 240),
  `detailBottom` (hunk cards, decision controls, assets, source HTML; `bottomScroll` MaxHeight 240,
  re-capped by `FitDetailZones`).
- `MakePaneBox` = Auto title row + Star text row; `MakeReadOnlyPane(text, 0)` stretches (the hunk
  cards 120px and source-preview panes 100px stay fixed).
- **Bug found and fixed along the way:** the hand-merge panel was built and visibility-toggled but
  never added to the visual tree (`_handMergePanel` was absent from any panel) — it is now added to
  `detailBottom` in both `BuildConflictControls` and `BuildGeneratedControls`. R18 step 6 is its
  regression check.

**Problem.** The detail pane (the actual diff) is a fixed `Width="520" MinWidth="380"` dock on the
right (`LSBReImportDiffUI.xaml:13`). The sidebar `ListBox` of element cards gets the rest of the
1160px window, but each card is loose and tall (badge + type + classification + change-reason text,
3px row margins — `BuildRow` at `LSBReImportDiffUI.xaml.cs:327`). Net result: the panes are cramped
(220px fixed-height boxes, `MakePaneBox` :634 / `MakeReadOnlyPane` :648) while the list eats a lot of
width per row of information.

**Proposal.**

- Replace the `DockPanel` with a two-column `Grid` + `GridSplitter`: sidebar column fixed-ish
  (default ≈ 300–340px, min ≈ 220px), detail column `Star` (fills the rest). User-resizable, no fixed
  520px.
- Compact sidebar rows into tighter cards: classification badge (dot or small chip) + element type +
  classification label on one line (font ≈ 11), change-reason demoted to a smaller second line or a
  tooltip. Target: meaningfully shorter rows, denser list, same information.
- Let the diff panes grow with the window: panes should size to the detail pane's available height
  (star rows) instead of the fixed `Height = 220`; the window itself can start larger
  (e.g. 1280×800) since the diff is now the primary zone.

**Acceptance.** In a 3-pane element (CONFLICT / GENERATED_UPDATED) each pane is at least as wide as it
is today *and* at least as tall, with the window at default size; the sidebar still shows all elements
in a denser list; splitter drags in both directions; nothing else regresses (decisions, assets,
preview still work).

**Priority:** P0 — prerequisite for items 2 and 4 being usable.

---

## 2. The diff viewer is too bare-bones

**Problem.** The panes are plain white read-only `TextBox`es with no styling
(`MakeReadOnlyPane` :648) and no way to see more of the document around a change. For CONFLICT /
GENERATED_UPDATED the per-hunk cards show `hunk.CurrentText` / `hunk.NewText` with the engine's
default context window of **3 lines** (`LineDiff.DefaultContext = 3`, `LutheRun\ReImport\LineDiff.cs:24`;
`EffectiveHunks` :1574 falls back to a whole-body pseudo-hunk when no hunk data exists).

### 2a. Load more context (before/after)

**Status (2026-11-16): IMPLEMENTED — gates green (build 0 errors / 339 warnings baseline; tests
358/358); manual case R19 appended (pending run).**

- Context combo (`3 / 10 / 50 / All`, default `3`) on the right of the CONFLICT "Per-hunk decisions"
  section title row (`MakeContextCombo` + `AddDetailSection(…, trailing = …)`); the `3` path keeps
  `entry.Hunks` (the engine's own hunks) — unchanged until the user opts in, as proposed.
- On change the UI re-runs `LineDiff.Diff(entry.CurrentText, entry.NewText, ctx)` and rebuilds the
  hunk cards. **Documented choice: reset to Auto with visible re-prefill** — a context change moves
  hunk boundaries (close changes merge at higher context), so the stored `HunkAdopt[]` positions no
  longer map onto the displayed hunks; `Mode` → Auto, `HandEdit` → null, `HunkAdopt` re-sized; the
  decision label and checkboxes visibly re-render.
- New indirection `ActiveHunks(entry, s)` + `ElementUiState.Hunks` (null = engine default):
  `BuildConflictControls` **and** `ComposeHandMerged` (the hand-merge prefill) now use the *displayed*
  hunks — this also fixes a latent correctness hazard (before 2a the prefill indexed stored checks
  against the engine's ctx-3 hunks, which a context re-diff would have desynchronized).
- `All` maps to context **1 000 000** — `int.MaxValue` would overflow `re + context` in
  `LineDiff.BuildHunks`; 1M is far beyond any real body (the `MaxDpCells` 4M cap degrades to a
  whole-body hunk first anyway).
- The combo is CONFLICT-only (GENERATED_UPDATED has no hunk cards; its hand-merge prefill is
  `entry.NewText` directly). The selection persists window-level across rows; each element's decision
  state resets independently.

**Proposal.** A context control on the detail pane (e.g. a combo: `3 / 10 / 50 / All` lines of
context, default 3 = today's behavior) that re-runs the diff with the chosen window. The engine
already supports this — `LineDiff.Diff(oldText, newText, contextLines)` is public and pure
(`LineDiff.cs:53`); the UI calls it with `entry.CurrentText` / `entry.NewText` (both full texts are on
the DTO, `ReImportDiffReport.cs:61-67`) and rebuilds the hunk cards. No engine change needed; keep the
existing `entry.Hunks` as the default-3 path so behavior is unchanged until the user opts in.

**Acceptance.** For an element with a small change mid-body: at context 3 the user sees ≈ 3 lines
either side; at `All` the full CURRENT/NEW bodies are visible with the change still marked; decision
state (hunk checkboxes / mode) survives a context change for the same element, or is safely reset with
a visible re-prefill — pick one and document it.

### 2b. Add/delete/modified coloring + switchable reference side

**Status (2026-11-16): IMPLEMENTED — gates green (build 0 errors / 339 warnings baseline; tests
358/358); manual case R21 appended (pending run). The reference-selector mechanics below are
unchanged; the palette and legend were superseded by R2-2 (rework, complete 2026-11-18 — strong
KDiff3-like colors, direction-aware reference-keyed classification; manual case R32).**

- Merged ghost-line view (interpretation B): each pane renders the line diff of its own text against
  the selected reference via the pure `LineDiff.Diff(reference, pane, 0)` (context 0 → maximal change
  runs, so pairing stays local per run — no engine change; the engine's `entry.Hunks` stay the
  CONFLICT/GENERATED_UPDATED (current, new) diff used by the hunk cards).
- Per change run: the i-th reference line pairs with the i-th pane line → **Modified (blue `#CCE0FF`,
  pane text)**; unpaired pane lines → **Added (green `#E6FFCC`)**; unpaired reference lines →
  **Deleted (red `#FFC8C8` ghost lines, reference text)** — deleted lines are visibly red *in* the
  panes, as the spec requires. Context lines plain on white.
- Line-rendered panes: Consolas 11 `TextBlock` rows (wrap) with per-line background tints inside the
  same 1px white border; `panesHost` is now a `StackPanel` (header row, pane grid, notes stack
  vertically instead of overlapping in one grid cell); `MakeReadOnlyPane` is unchanged and still used
  by the hunk cards and the source-HTML panes.
- Reference selector: `BASE / CURRENT / NEW` ComboBox in the pane zone header (default `BASE`,
  window-level like `_contextLines` so it persists across rows; handler wired after the selection
  restore, 2a pattern). Re-coloring replaces only the pane grid in place (`_paneGrid` field,
  `IndexOf` guard). The pane matching the reference is labelled "(reference)" and renders plain.
- All three reference options work in every classification: UNCHANGED → plain; ADDED vs BASE → all
  green; REMOVED vs NEW → all red ghosts; USER_EDITED → BASE/NEW selections color identically.

**Proposal.**

- Color lines in the diff panes: **Add = green, Delete = red, Modified = blue** (modified = a
  paired delete+add within a hunk; unpaired additions/deletions keep their pure colors). Light
  background tints per line (e.g. `#E6FFCC` / `#FFC8C8` / `#CCE0FF` on white), context lines
  uncolored. Implement as a line-rendered view (one styled line per `TextBlock`/`Run`, or a
  read-only `FlowDocument`/`RichTextBox`) — a plain `TextBox` can't color per line. Keep the
  Consolas font.
- A **reference selector** (BASE / CURRENT / NEW) on the detail pane. Each visible pane is colored
  relative to the selected reference: e.g. reference = BASE → the CURRENT pane shows the user's edits
  (vs BASE) and the NEW pane shows the generator's output (vs BASE); reference = CURRENT → both
  panes are colored against CURRENT, and so on. This is the natural reading of "switch which is the
  reference (base, current or new) to mark add/delete/modified."
- The line operations come from the same `LineDiff` machinery used by 2a (it already emits the
  line-level ops needed to classify each line add/delete/context).

**Acceptance.** With reference = BASE on a CONFLICT element: lines the user changed appear green/red
in the CURRENT pane; lines the new run changed appear green/red in the NEW pane; a line present on
both sides unchanged is uncolored. Switching reference re-colors in place (no rebuild flicker
required, but a rebuild is acceptable). All three reference options work in every classification
(2-pane and 3-pane elements).

**Priority:** P0 (2a) / P1 (2b) — the core of the diff experience.

---

## 3. Asset thumbnails too small

**Status (2026-11-16): IMPLEMENTED — gates green (build 0 errors / 339 warnings baseline; tests
358/358); manual case R23 appended (pending run).**

- `MouseEnter` on a real thumbnail starts a 300ms `DispatcherTimer` (spec 200–400ms); on `Tick`
  the shared `Popup` opens with the **same** `ImageSource` at up to 480×360 (`Stretch = Uniform`,
  1px white box), anchored `PlacementMode.Right` of the thumbnail (WPF flips when off-screen).
  `MouseLeave` stops the timer and closes it. One popup instance + one timer serve every row;
  the `"?"` placeholder gets no handlers; `CloseThumbPreview()` runs in `BuildDetail` so a popup
  never outlives the thumbnail it previews.
- `Focusable = false` (never steals focus from the decision controls); the enter/leave lifetime
  means the popup can't sit over the list long enough to capture scroll-wheel events. The stretch
  goal (click-to-pin) is intentionally not implemented — the spec marks it optional.
- Reuses `ThumbImageFor` exactly (staged-bitmap → on-disk `CurrentPath` → `"?"`); no new
  asset-loading code.

**Problem.** Asset thumbnails are 28×28 inside a 34px grid column (`MakeAssetRow`
`LSBReImportDiffUI.xaml.cs:1211-1223`). At that size it's hard to tell which image is which, or
whether a "replaced" asset actually changed.

**Proposal.** Hover preview: on `MouseEnter` over a thumbnail (small delay ≈ 200–400ms so it doesn't
flicker while scrolling), show a WPF `Popup` with the same `ImageSource` at a much larger size
(max ≈ 480×360, `Stretch = Uniform`), anchored near the thumbnail; close on `MouseLeave`. The image
source is already computed by `ThumbImageFor` — reuse it, no new asset-loading code. Edge cases:
the `"?"` placeholder (no source) gets no popup; a popup must not steal focus from the decision
controls (`Focusable = false`). Optional stretch: click to pin the preview.

**Acceptance.** Hovering any real thumbnail (staged-bitmap and on-disk `CurrentPath` variants) shows
a clearly larger preview within ≈ 0.5s and dismisses on mouse-out; placeholder rows show nothing;
no focus loss, no scroll-wheel capture by the popup.

**Priority:** P2 — small, low-risk.

---

## 4. Source-HTML preview should be *rendered*, not raw markup

**Status (2026-11-16): IMPLEMENTED — gates green (build 0 errors / 339 warnings baseline; tests
358/358); manual case R20 appended (pending run).**

- 5th ctor arg `sourceHtmlPath` (optional; `MainWindow.xaml.cs` passes `ofd.FileName`, which is in
  scope at the ctor call) → field `_sourceHtmlPath`; null-safe (a missing path just means an
  unstyled preview). Engine untouched — the path is pure UI plumbing.
- NEW side = the **full** element HTML: `chunk.Source.OuterHtml` (the live `IElement`) with a
  try/catch fallback to the stored `SourceHtmlPreview` (`FullNewHtml`) — the re-parse route from the
  proposal was unnecessary, as the plan's own note anticipated. BASE side = the snapshot's stored
  (truncated) `PreviewHtml` — best available (the snapshot caps at 4KB by design).
- `CollectCssFiles` derives `<service>_files` from the source path (the wizard's `LoadAndBuild`
  pattern), copies each `*.css` to a unique `lsbreimportdiff-<guid>.css` temp path (so the
  `file:///` links sit beside the temp page); any failure is swallowed → unstyled is a valid
  outcome.
- `ShowHtmlInBrowser(newHtml, newRaw, baseRaw)`: builds the page, writes a temp
  `lsbreimportdiff-<guid>.html`, and navigates `view.Source = new Uri(tmpFile)` — a bare
  `NavigateToString` cannot load file:// subresources reliably (the wizard uses a real file for the
  same reason); falls back to `NavigateToString` on a failed write, and to the existing read-only
  TextBox on a missing WebView2 runtime; keeps the fully-awaited `Task.Run(async …)` +
  `Dispatcher.InvokeAsync(async …)` shape (no CS4014). Best-effort temp-file cleanup on window close.
- `BuildPreviewPage`: bordered `.shell` divs (the `LSBReCompiler` precedent) inline the element
  markup live — the Import Debugger precedent (untrusted local HTML in a WebView2 page is an
  accepted trade-off, noted at the call site) — plus the raw markup escaped (`<pre>`) under
  `<details>`, exactly the debug-option ask.
- The in-window "Source HTML" panes stay raw/truncated (quick reference); the rendering happens in
  the browser page.

**Problem.** "Open in browser…" shows the source element as **escaped raw HTML**
(`BuildPreviewPage` :1520 onward — explicitly "never render them live"), in a plain WebView2 window.
Users won't read raw markup. They want to see the block as it would actually look — with the import's
real stylesheet and enough high-level structure that the block renders correctly.

**Guide.** The Import Debugger already does exactly this: `LSBImportWizardUI.LoadAndBuild`
(`SlideCreater\LSBImportWizardUI.xaml.cs:36-81`) — re-parse the saved service with `LSBParser`
(same `options`), collect the Chrome-save sidecar CSS
(`<service>_files/*.css`, :49-71), render with `LSBReCompiler.GenerateHTMLReport`
(`LutheRun\Wizard\LSBReCompiler.cs:16`) into a temp HTML file, and load it in a `WebView2`.

**Proposal.**

1. **Data plumbing.** The diff UI needs the *directory* of the source file to find
   `<service>_files/*.css`. Today only the file **name** survives (`PipelineRunner.cs:90` stores
   `Path.GetFileName(sourceHtmlPath)` into `ReImportResult.SourceHtmlFileName`), while the full path
   `ofd.FileName` is right there in `MainWindow.xaml.cs:1586`. Pass it in (extra ctor arg, or store the
   full path on the report — prefer the smallest change that keeps the engine UI-free).
2. **Rendered preview (default).** For the selected element: take the element's *full* source HTML
   (not the truncated `SourceHtmlPreview` — that is clipped by
   `ImportSnapshotBuilder.cs:197` `Truncate(…, PreviewHtmlMaxChars)`), wrap it in a minimal structural
   shell (the Import Debugger's bordered `div` pattern, `LSBReCompiler.cs:33-62`, is a good starting
   point), `<link>` the collected `_files/*.css`, write a temp HTML file, and load it in the existing
   WebView2 window (`ShowHtmlInBrowser` :1454 — already fully awaited and CS4014-safe, with the
   TextBox fallback if WebView2 is missing).
   - *Where to get the full element HTML:* re-parse the saved file and match the chunk's source
     element (fingerprint match — `ImportSnapshotBuilder.IndexElementsBySource` :131 already shows the
     matching technique). Fallback if the element can't be matched: render the truncated
     `SourceHtmlPreview` with the CSS (still a big improvement over escaped markup).
   - The new-side element is available live as `ImportChunk.Source` (AngleSharp `IElement`,
     `ImportChunk.cs:61`) when the in-process `ReImportResult` is still alive — check usability before
     committing to a re-parse.
3. **Raw markup stays as a debug option.** Add a "View raw (debug)" toggle/tab in the preview window
   showing today's escaped output — nothing is lost.

**Acceptance.** For a hymn/reading element with the saved service's `_files` present: the preview
window shows the block styled (fonts/colors/spacing from the service's CSS), recognizable as the
actual content, not a wall of tags. With no `_files` folder: the block still renders (unstyled but
live) and the raw-debug view still works.

**Priority:** P1 — biggest perceived-quality win; needs the most plumbing.

---

## 5. Sidebar should show the recommended default action

**Status (2026-11-16): IMPLEMENTED — gates green (build 0 errors / 339 warnings baseline; tests
358/358); manual case R22 appended (pending run).**

- Every sidebar row carries a default-action label between the caption and the source-change
  indicator, driven by the UI's existing `DefaultDecisionFor` (the mirror of the differ's
  `DefaultDecision`): GENERATED_UPDATED → `→ NEW` (green `#2E7D32`); ADDED → `+ add` (green);
  USER_EDITED / REMOVED → `keep` (gray-blue `#3D5A80`); CONFLICT → `keep ⚠ review` (amber `#9A6A00`
  — the one that needs attention); UNCHANGED / USER_OWNED → `—` (gray `#808080`).
- A 4th Auto column was added to the row grid (badge | caption | action | indicator); the
  source-change indicator moved from column 2 to 3. Nothing else in the row layout changed.
- The stretch goal (the bubble tracking the user's live per-element choice) is intentionally not
  implemented: the label is the classification default (what "Apply defaults…" would do), and the
  detail pane's decision label already shows the effective choice once changed.

**Problem.** Sidebar rows show classification and change reason, but not *what the system will do by
default*. The user has to open each element to discover that, e.g., a CONFLICT defaults to
"Keep current" while a GENERATED_UPDATED defaults to "Adopt NEW."

**Grounding.** The engine's default per classification is
`ThreeWayChunkDiffer.DefaultDecision` (`LutheRun\ReImport\ThreeWayChunkDiffer.cs:406-422`):

| Classification | Default decision |
|---|---|
| GENERATED_UPDATED | `AdoptNew` |
| ADDED | `AdoptNew` |
| USER_EDITED | `KeepCurrent` |
| CONFLICT | `KeepCurrent` |
| REMOVED | `KeepCurrent` |
| UNCHANGED / USER_OWNED | `Default` (no-op) |

**Proposal.** A small icon/bubble on each sidebar row conveying the recommended action, distinct from
the classification badge, e.g.:

- GENERATED_UPDATED → `→ NEW` (green)
- ADDED → `+ add` (green)
- USER_EDITED / REMOVED → `keep` (neutral gray-blue)
- CONFLICT → `keep ⚠ review` (amber — the one classification that needs attention)
- UNCHANGED / USER_OWNED → `—` (gray, no action)

Stretch: the bubble reflects the user's *current* per-element choice once they've changed it (the
UI state already tracks this per element in `_uiState` — `ElementUiState.Mode` etc.).

**Acceptance.** Every row shows a default-action indicator consistent with the table above; CONFLICT
rows are visually distinguishable as "needs review"; nothing else in the row layout breaks (item 1's
compacted cards should already have room).

**Priority:** P2 — small, high information value.

---

## Round 2 (2026-11-17) — user feedback on round 1

Six follow-ups from using the round-1 UI. Each is independently shippable; the standing
constraints (zero new warnings, engine purity, WPF built programmatically, non-modal, and a manual
check + a `reimport-manual-tests.md` case starting at **R24**) apply to each.

> **Rework (2026-11-17).** After round-2 shipped, the user came back with sharper feedback on
> **R2-2, R2-4 and R2-5** — all three are being **reworked** (their earlier "IMPLEMENTED" status is
> superseded). R2-1, R2-3, R2-6 stand as implemented. The rework requirements are written into each
> item below and the build order at the end. Manual cases for the rework start at **R30** (R24–R29
> remain the pending round-2 runs).

### R2-1. The splitter bar is invisible and only resizes one side

**Status (2026-11-17): IMPLEMENTED — gates green (build 0 errors / 339 warnings baseline; tests
358/358); manual case R24 appended (pending run).** Two-column canonical `GridSplitter` (resizable
sidebar col + Star detail col), visible `#C8C8C8` 7px bar, `Splitter_DragCompleted` clamps sidebar
220px min / detail 380px min.

**Problem.** Two issues with the sidebar/detail splitter (item 1): (a) the `GridSplitter` is
`Background="Transparent"` (`LSBReImportDiffUI.xaml:59-60`), so there is no visible bar to find or
grab; (b) per user feedback, dragging it "resizes the 3-way diff correctly, but doesn't make the side
pane any bigger — it should control the width of **both**."

**Fix.**

- Make the splitter a visible, grabbable bar: give it a solid neutral background (e.g. `#C8C8C8`),
  keep ≈ 6px wide (bump to 7–8px for a bigger target).
- Make it control both panes: the drag must trade width between the sidebar (col 0) and the 3-way diff
  (col 2) — the sidebar column is the resizable column and the detail (Star) fills the rest. The
  current columns are `sidebar 320 (fixed) | Auto (splitter) | detail *`; the existing
  `Splitter_DragCompleted` clamp (sidebar min 220px, `:378-389`) already assumes the sidebar is the
  resizable column — keep that and ensure the splitter actually resizes it. If the Auto-column
  placement is resizing the wrong side (per the report), switch to the classic "splitter at the right
  edge of the sidebar column" layout.

**Acceptance.** The splitter is visible as a distinct vertical bar; dragging it changes **both** the
sidebar width and the 3-way diff width (they trade off); the sidebar can be made bigger **and**
smaller (down to the 220px min); no other regression.

**Priority:** P0 — the primary layout control.

---

### R2-2. Colored diff: KDiff3-style strong coloring, keyed to the selected reference

**Status (2026-11-18): COMPLETE — gates green (build 0 errors / 339 warnings baseline; tests
403/403 = baseline 393 + 10 new `CharDiff.ChangedRegionsPaired` tests); manual case R32 in
`reimport-manual-tests.md` (pending user run in the live app). The user found the colors "too mild"
and the added/removed/modified logic "not quite right" relative to the selected reference; the
rework delivered the KDiff3-style strong palette with direction-aware, reference-keyed
classification and paired old+new character regions — in BOTH Element and Whole file modes (the
original R2-2 intra-line base — the `CharDiff` engine utility and `PaneLine.RefText` plumbing —
is reused). Original implementation below.**

**Rework requirements (2026-11-17, user verbatim).** "the colors are too mild. Also, the logic
doesn't quite seem right. I want the added/removed/modified coloring (based on the selected
reference version) to highlight in a similar manner to how kdiff3 does it."

Concretely:
- **Strong palette (KDiff3-like, high contrast).** Replace the pale tints (`#E6FFCC` added /
  `#FFC8C8` deleted) with saturated, clearly distinct colors: **Added = strong green**, **Deleted
  = strong red**, **Modified = strong amber/yellow** line background, with the changed characters
  inside a Modified line tinted a darker accent (the pane side's additions green-tinted, its
  removals red-tinted). The legend is updated to match.
- **Reference-keyed, direction-aware logic.** The added/removed/modified classification of each
  line must be correct **relative to the selected reference version** (the BASE / CURRENT / NEW
  combo). A line present only in the pane is "added" when the pane side is newer than the
  reference and "removed" when the pane side is older; a line present only in the reference is the
  opposite. This is the "logic doesn't quite seem right" fix — today a pane-older-than-reference
  still shows its extra lines green (as if added). Ordinal convention: BASE = 0, CURRENT = 1,
  NEW = 2.
- **Paired character regions.** `CharDiff` gains a paired API returning **both** the old-side and
  new-side changed ranges from the same LCS backtrack (today only the new side is reported), so a
  Modified line can tint the pane side's additions and removals correctly on either side.

**Fix (engine + UI).**
- **Engine** (`CharDiff.cs`): add `ChangedRegionsPaired(oldText, newText)` returning
  `(List<CharRange> oldRanges, List<CharRange> newRanges)` computed from one shared LCS backtrack
  (the existing `ChangedMask` extended to mark both sides), reusing `MergeRegions` per side. Keep
  `ChangedRegions` (new-side only) as a convenience wrapper so existing tests/callers are
  unaffected. New pure engine tests pin both sides.
- **UI** (`LSBReImportDiffUI.xaml.cs`):
  - Strong brushes: `LineAddedBrush` → strong green, `LineDeletedBrush` → strong red, add a
    `LineModifiedBrush` → strong amber/yellow (re-introduced as the Modified line background).
  - `MergedAgainstReference` becomes direction-aware: it receives the pane side and the reference
    side (or their ordinals) and classifies pane-only / reference-only lines as Added or Deleted
    per the ordinal rule above (Modified pairs unchanged).
  - `MakeLinePane` / `AppendCharHighlightedRuns`: Modified lines get the amber background; the
    pane line's changed characters are tinted green when the pane is newer than the reference, red
    when older (using the paired ranges, selecting the pane side's range set).
  - Legend text updated to the new palette.

**Acceptance.** With a long modified element: Added lines are unmistakably green, Deleted lines
unmistakably red, Modified lines amber with only the changed characters further tinted; switching
the reference combo re-keys the added/removed direction so a pane older than the reference shows
its extra lines as **removed (red)**, not added; the two original intra-line examples
(`"ladies"`, `"folks"`) still highlight only the changed characters.

**Priority:** P0 — the user's core "color the diff" ask, reworked.

---

### R2-2 (original, superseded as the primary ask but kept as the base)

**Status (2026-11-17): IMPLEMENTED (base of the rework) — gates green (build 0 errors / 339
warnings baseline; tests 370/370, new baseline — 11 new `CharDiff` engine tests).** New pure
engine utility
`CharDiff` (`LutheRun\ReImport\CharDiff.cs`, the `LineDiff` precedent — pure, no new
NuGet): character-level LCS with the same deterministic tie-break as `LineDiff`; changed
fragments of the NEW line separated by ≤ 3 unchanged characters merge into one region (so
`"world"` → `"folks"` highlights as one `"folks"`, not `"f"` + `"ks"`), distant changes stay
separate; a 4M-cell grid cap degrades to one whole-line region (the pre-R2-2 coloring) so
pathologically long lines never block the window. `CharDiff.ChangedRegions(oldText, newText)`
returns `CharRange`(s) into the new text. UI wiring: `PaneLine.RefText` carries the paired
reference line (set in `MergedAgainstReference` for the Modified pairs), and `MakeLinePane`
renders Modified lines as plain `Run`s with the changed regions tinted the added-green
(`#E6FFCC`, via `AppendCharHighlightedRuns`) — the old whole-line blue (`LineModifiedBrush`)
is removed and the pane legend now reads `added green · modified: only the changed
characters green · deleted red`. Both acceptance examples pass as specified (the `"ladies"`
space may land on either side of the word — two equally valid LCS alignments — asserted as
invariants in the tests). Pure Added/Deleted lines keep their whole-line behavior. Manual
case R28 appended (pending run).

**Problem.** Item 2b colors whole lines. For a **modified** line pair, the whole line is tinted even
if only a few characters changed. The user wants intra-line (character-level) highlighting: e.g.
`"Hello world!"` → `"Hello ladies world!"` highlights only `"ladies "` (the added text);
`"Hello world!"` → `"Hello folks!"` highlights only `"folks"` (the modified text, from `"world"`).

**Fix.** For each modified line pair (the i-th deleted line vs. the i-th added line within a change
run, already paired by `MergedAgainstReference` `:949-1003`), compute a **character-level diff** (LCS over
characters — a small pure helper, either a new utility in `LutheRun\ReImport\` with the
`LineDiff.cs` precedent [pure, no new NuGet] or computed in the UI). Render the line as styled `Run`s:
unchanged characters plain, the changed region tinted (added characters = green `#E6FFCC`; the paired
deleted/modified-from characters = red `#FFC8C8` or a "modified" tint). The pane rendering (`MakeLinePane`
`:1047`) switches from one plain `TextBlock` per line to a `TextBlock` with multiple `Run`s for
modified pairs. Keep the Consolas font and the existing line-level colors as the base; intra-line
highlighting is an enhancement on top of them.

**Acceptance.** `"Hello world!"` → `"Hello ladies world!"`: only `"ladies "` is highlighted (green),
`"Hello "` / `"world!"` plain. `"Hello world!"` → `"Hello folks!"`: `"folks"` highlighted. Unchanged
lines and pure add/delete lines keep today's whole-line behavior.

**Priority:** P1 — the core of the "color the diff" ask.

---

### R2-3. Image preview: magnifying-glass cursor + click to open

**Status (2026-11-17): IMPLEMENTED — gates green (build 0 errors / 339 warnings baseline; tests
370/370, unchanged — R2-3 is WPF-UI-only, no engine code).** The 300ms `DispatcherTimer` + shared
`Popup` machinery (item 3) is **removed**. Hovering a real 28×28 thumbnail (handlers on the `Border`
so the whole cell is live) now shows a **magnifying-glass cursor** — a generated real `.cur` asset
(`SlideCreater\Cursors\magnifier.cur`, 32×32, hotspot at the lens center, registered as a WPF
`<Resource>`), loaded once via `Application.GetResourceStream` → `new Cursor(stream)` into a cached
static, falling back to `Cursors.Hand` if the asset is ever missing (this section's documented
substitute). **Clicking** the thumbnail (`MouseLeftButtonUp`, `Tag` = asset name) opens the large
preview — user-approved as **one shared non-modal `Window`** (`Owner = this`, `ShowInTaskbar =
false`, `CenterOwner`, default 700×560, freely resizable down to 320×240) with the asset-name
caption + the image (`Stretch = Uniform`) instead of the old 480×360 `Popup`: re-clicking the same
thumbnail toggles it shut, Esc / X close it, and `BuildDetail` closes it on element switch. The
"?" placeholder gets no cursor change and no click action. As a real owned window it can never sit
over the list to eat scroll-wheel events, and it auto-closes when the diff window closes. Manual
case R29 appended (pending run).

**Problem.** The item-3 hover popup is unreliable ("can't figure out how to make them show
reliably"). Change the interaction: on hover over a thumbnail, the cursor becomes a **magnifying
glass** (a clear "click to preview" affordance); **clicking** the thumbnail opens the large preview
(the existing 480×360 `Popup`).

**Fix.** Replace the 300ms-hover-popup mechanism (`Thumb_MouseEnter` `:1886`, `_thumbPopup` /
`_thumbTimer` `:100-101`, `:1877-1963`) with: on `MouseEnter` set the cursor to a magnifying glass
(a new `.cur` asset added to `SlideCreater`, or a documented standard-cursor substitute such as
`Cursors.Hand` if a magnifier asset is not wanted); on `MouseLeave` restore the default cursor; on
`Click` open the existing shared `Popup` (same `ImageSource`, up to 480×360, anchored near the
thumbnail) and keep it open until the user clicks the thumbnail again / clicks away / switches element
(simple pin/unpin). The `"?"` placeholder keeps no cursor change and no click action. One `Popup`
instance serves every row.

**Acceptance.** Hovering any real thumbnail shows a magnifying-glass cursor; clicking opens a clearly
larger preview near the thumbnail; the preview can be dismissed (click again / click away / switch
element); placeholder rows show no magnifier and don't open a preview; no focus loss, no scroll-wheel
capture.

**Priority:** P2 — small, low-risk.

---

### R2-4. View the entire file per pane + cross-pane scroll sync

**Status (2026-11-17): REWORK IN PROGRESS — the original R2-4 (progressive `-10/+10` context window
with "N lines hidden" markers) is superseded. The user wants to be able to see the **whole file** in
each pane (not just the element's generated code), with **synchronized scrolling** across panes that
stays aligned even when the line counts differ (deletions). Original implementation below (the
bounded `panesHost` Grid and the `ScrollViewer` panes are reused).**

**Rework requirements (2026-11-17, user verbatim).** "I want a robust solution where we can view
more source (even stuff that the element itself didn't generate), so we can view above/below past to
ultimately see the entire file if required. We should also match scrolling, so scrolling 1 view
scrolls the other. We'll need a solution to handle deletions so the scrolls line up even if the # of
source lines differ."

Concretely:
- **Whole-file panes.** Each pane (BASE / CURRENT / NEW) can show the **entire file** —
  `_report.Result.BaseText` / `CurrentText` / `NewText` — not only the selected element's chunk. An
  "Element | Whole file" toggle in the pane header switches modes; the selected element's span
  (`chunk.LineStart`–`chunk.LineEnd`, 1-based, per side) is still highlighted so the user can find
  it inside the whole file. The R2-2 reference-keyed coloring applies in both modes.
- **Cross-pane scroll sync.** Scrolling any whole-file pane scrolls the other whole-file panes to
  the corresponding line (scroll one view, the others follow), with a feedback guard so the
  programmatic scroll doesn't re-trigger.
- **Robust to differing line counts.** Line correspondence is computed by the pure engine
  (`LineDiff` LCS, the same alignment the hunks use): for each line on one side, the corresponding
  line on the other side. Deletions/insertions map best-effort (a deleted line has no counterpart;
  the mapping clamps), so the panes stay aligned even when the files have different line counts.

**Fix (engine + UI).**
- **Engine** (`LineDiff.cs`): add `LineMap(string oldText, string newText)` returning `int[]` where
  `map[oldLine]` = the corresponding new line index (0-based) or `-1` when the old line has no
  counterpart (pure deletion). Built from the same LCS edit-ops as the hunks (a shared private
  helper), so it is deterministic and consistent with the hunk view. The reverse map (new → old) is
  derived by inverting. New pure engine tests pin the mapping for add/delete/modify shapes.
- **UI** (`LSBReImportDiffUI.xaml.cs`):
  - "Element | Whole file" toggle in the pane header (a two-state button or radio pair) that
    re-renders the pane grid in place (no decision-state change).
  - Whole-file mode: `PanesFor` returns the full side text; `MakeLinePane` renders every line with
    the R2-2 coloring against the reference side, fixed row height (no wrap; horizontal scroll for
    long lines) so line offsets are stable, and highlights the selected chunk's span (a distinct
    left-border accent or subtle band) so the element is findable in the file.
  - Scroll sync: each whole-file pane's `ScrollViewer` exposes its top line; on `ScrollChanged` of
    the driving pane, compute each other pane's target line via the `LineDiff` line map and set its
    `VerticalOffset` (top line × row height) with a re-entrancy guard. Element mode keeps the
    existing wrap + independent scroll (the chunks are short).

**Acceptance.** Toggling "Whole file" shows the full file in each pane with the element's span
still highlighted; scrolling one pane scrolls the others to the matching line (verify with an
element that has deletions so the line counts differ — the panes stay aligned); the R2-2 coloring
is present in whole-file mode; nothing else regresses.

**Priority:** P0 — the user's "see the whole file" ask, reworked.

---

### R2-4 (original, superseded as the primary ask but kept as the base)

**Status (2026-11-17): IMPLEMENTED (base of the rework) — gates green (build 0 errors / 339
warnings baseline; tests 359/359).** `panesHost` is now a three-row Grid (Auto header / **Star
body** / Auto note) so the
pane grid is bounded and the panes' `VerticalScrollBarVisibility=Auto` `ScrollViewer`s activate —
long bodies scroll. The header row carries **Pane context: [-10] value [+10]** (`MakeContextStepButton`
/ `PaneContextStep_Click`): it steps a window-level `_paneContext` (default 10, floor 0) and
re-renders the pane grid in place; `WindowPaneLines` (pure UI helper beside `MergedAgainstReference`)
keeps every changed line plus N context lines either side and collapses each omitted stretch into one
italic "… N lines hidden — click +10 to reveal" marker (`LineClass.Omitted`, light-gray). A pane with
no changed lines shows its full text, no markers. Deliberately distinct from the item-2a hunk-context
combo (3/10/50/All), which re-diffs the CONFLICT hunk cards and resets that element's decisions — the
pane buttons never touch decision state. `AddDetailNote` split into `MakeDetailNote` so the
classification notes take the Grid's Auto note row. Manual case R27 appended (pending run).

**Problem.** The 3-way **panes** don't offer scrollable, progressively-expandable context around a
change. The user wants: scrollbars on the 3-way diff panes, plus buttons above/below that add/remove
**N** lines of context (e.g. 10) so they can progressively see more of the file.

**Root cause.** `panesHost` is a `StackPanel` (unbounded height, `LSBReImportDiffUI.xaml:82`), so the
inner `ScrollViewer`s never activate and the panes can't scroll.

**Fix.**

- Make the pane zone scrollable: give each pane (or the pane zone) a bounded height with a working
  `VerticalScrollBarVisibility=Auto` `ScrollViewer` so long bodies scroll.
- Add "context" controls above/below the pane grid: a button (or combo) that adds/removes N lines of
  context around the change (e.g. ±10 at a time), showing a windowed slice of the file centered on the
  change, progressively expandable. Reuse the pure `LineDiff` / `SplitLines` machinery; the context
  window is computed in the UI around the change runs.
- Keep the item-2a context combo (it controls the CONFLICT hunk cards) distinct from this pane context
  (it controls how much of the file body is shown).

**Acceptance.** On a long element, the panes scroll; "add context" reveals more lines above/below the
change (e.g. +10 at a time); "remove context" trims it back; the change stays visible/marked; nothing
else regresses.

**Priority:** P1 — usability of the diff.

---

### R2-5. HTML preview: actually populated, by default, and correlated to the source element

**Status (2026-11-17): REWORK IN PROGRESS — the original R2-5 (rendered view as the main display)
is kept, but the user reports the previews "aren't ever populated" (only "View in browser" works)
and that some elements that should have a source HTML don't. Root causes confirmed: (a) the NEW-side
`chunk.Source` / `chunk.SourceHtmlPreview` are **never written in production** —
`PipelineRunner.RunAsync` (`:165`) sets `result.NewElements = markerParse.Chunks` and **discards
`parser.ServiceElements`**, the live DOM that carries each element's `SourceElements`; and (b)
`RefreshPreview` attaches + navigates the in-app WebView2 **before the window is shown**, unlike the
working "View in browser" path (attach → `Show()` → init → navigate). Original implementation below
(the main-display layout, WebView2 host, raw-debug window and CSS sidecar plumbing are reused).**

**Rework requirements (2026-11-17, user verbatim).** "The previews aren't ever populated. But
clicking the view in browser option works. It should be loaded by default. Also, some elements which
should have html source don't appear to. Do a deep dive to figure out why. We may need to widen the
search/change logic. Look at how the import debugger works, when it assigns/correlates xenon code to
it's sourcing/generating html element. We want this type of logic to be mimicked here."

Root causes (confirmed by deep dive):
- **NEW side has no data.** `ImportChunk.Source` (`:61`) and `SourceHtmlPreview` (`:87`) have **zero
  production writers** (repo-wide grep; only `ThreeWayChunkDifferTests` writes them).
  `PipelineRunner.RunAsync` discards `parser.ServiceElements` after `CompileToXenon`, so
  `FullNewHtml(chunk)` (which serializes `chunk.Source.OuterHtml`) always returns `""` and
  `chunk.SourceHtmlPreview` is always `""`.
- **BASE side lookup is too narrow.** `LookupBasePreview` matches by `chunk.Id` then
  `chunk.Fingerprint` — but `chunk.Fingerprint` has **no production writers** (dead), and it never
  uses `chunk.SourceFingerprint` (the stable 16-hex `src`), the key `ImportSnapshotBuilder` actually
  indexes the snapshot by.
- **Correlation model.** The Import Debugger (`LSBImportWizardUI` →
  `LSBReCompiler.GenerateHTMLReport`) does no key-matching: it walks `parser.ServiceElements` in
  order and prints each element's parser-captured `SourceElements`. The fix is to **not discard that
  live DOM** — bridge it onto the marker chunks.
- **In-app navigation ordering.** `RefreshPreview` is `async void`, fires during `BuildDetail`
  (before the window's `Show()`), and navigates before the view has a live window; the browser path
  works because it attaches, `Show()`s, then inits and navigates.

**Fix (engine + UI).**
- **Engine (the bridge).** In `PipelineRunner.RunAsync`, after `CompileToXenon` and before parsing
  the markers, bridge `parser.ServiceElements[i].SourceElements` onto the NEW-side `ImportChunk`s:
  - Index the service elements by the marker's 16-hex `src` prefix (reuse the
    `ImportSnapshotBuilder.IndexElementsBySource` pattern — re-fingerprint exactly as the generator
    does, key by `ElementFingerprinter.ShortSrc`), so the join key matches the marker's
    `chunk.SourceFingerprint`.
  - For each chunk, set `chunk.Source` = the element's captured source DOM element and
    `chunk.SourceHtmlPreview` = its normalized preview HTML (the `SourceOuterHtml` helper).
  - **Widen the search** (per the user): when the `src` join misses, fall back to
    type + `TextSimilarity` (the `ChunkAligner.TextSimilarity` / `ChunkAligner.Align` machinery) so
    elements whose fingerprint drifted still correlate; record the guess so the UI can flag it.
- **UI (BASE side).** `LookupBasePreview` gains a `chunk.SourceFingerprint` fallback: match the
  snapshot element whose `Fingerprint` starts with the chunk's 16-hex `src` (the key
  `ImportSnapshotBuilder` indexes by), in addition to the existing Id / Fingerprint matches.
- **UI (ordering).** Rework `RefreshPreview` to mirror the working browser path: attach the view to
  the host, ensure the window is shown, then `EnsureCoreWebView2Async`, then navigate — so the
  in-app preview is **loaded by default** the moment an element is selected (keep the `_previewGen`
  guard and the raw-`TextBox` fallback).
- **UI (dead code that becomes live).** Once `chunk.Source` / `SourceHtmlPreview` are populated, the
  currently-dead `ComputeReason` `:461` newPreview comparison and the `FullNewHtml` path light up;
  the legend / status text should reflect the populated state.

**Acceptance.** Selecting an element **immediately** shows a **populated** rendered NEW | BASE
preview in the main display (not blank); elements that the parser captured source for show their
source HTML on **both** sides; the previously-blank elements now correlate (via the widened
`src`-then-similarity search); "View in browser…" and the in-app view show the same content; the
raw-debug window still works.

**Priority:** P0 — the user's "previews aren't ever populated" blocker, reworked.

---

### R2-5 (original, superseded as the primary ask but kept as the base)

**Status (2026-11-17): IMPLEMENTED (base of the rework) — gates green (build 0 errors / 339
warnings baseline; tests 359/359).** The detail zone is now a four-row Grid: a Star rendered-preview
zone (min 140px) sits
between the pane row and the bottom zone — a persistent WebView2 in `previewHost` (created
lazily, `_previewGen` guards a slow first init against a later selection), showing the same
side-by-side NEW | BASE page as "Open in browser…" (`BuildPreviewPage` is now flex two-column),
navigated per selection via a temp file:// page (the wizard pattern) with the CSS sidecar copies
cached for the window lifetime and deleted on close (`Preview_Closing`). The raw markup moved to
a non-modal "View raw (debug)…" WPF window (plain WPF — works without the WebView2 runtime); the
old bottom-zone raw panes (`BuildSourceHtmlPanel`) are gone; elements with no source HTML get a
placeholder in the zone with its buttons disabled; WebView2 runtime missing → a read-only
raw fallback in the host. `FitDetailZones` budgets the new 140px zone. Manual case R26 appended
(pending run).

**Problem.** Item 4's preview shows the raw markup as the main content with the rendered view as an
option — backwards. The user wants: the **rendered** side-by-side HTML preview is the **main**
display, ready and visible **immediately** when the element is selected; a **button** optionally opens
the raw text view for debugging only.

**Fix.**

- Make the rendered HTML preview the default/main content in the detail zone: for the selected element,
  render the NEW-side (and BASE-side, where available) HTML live (WebView2, the `ShowHtmlInBrowser`
  `:2165` machinery) and show it immediately — no click-through to a separate window for the main view.
- Add a "View raw (debug)" **button** that opens today's raw-escaped markup (the existing raw panes /
  `BuildPreviewPage` raw section) for debugging only.
- The in-window raw "Source HTML" panes are collapsed/hidden by default (debug affordance) so the
  rendered view is the primary thing seen.

**Acceptance.** Selecting an element immediately shows its rendered (styled, side-by-side) HTML as the
main preview; a button opens the raw markup for debugging; with no `_files` CSS the block still renders
(unstyled but live) and the raw-debug view still works.

**Priority:** P1 — biggest perceived-quality win.

---

### R2-6. Removed elements: default by whether the user edited them

**Status (2026-11-17): IMPLEMENTED — gates green (build 0 errors / 339 warnings baseline; tests
359/359, up from 358 — new `Removed_UserEdited_BecomesConflict`).** Engine split in
`MakeRemovedEntry` (user-edited + dropped → CONFLICT/KeepCurrent; unedited + dropped →
REMOVED/Delete) + `DefaultDecision` mirrors in both `ThreeWayChunkDiffer` and `MergeRunner`; UI
mirror (`DefaultDecisionFor`, `ElementUiState.RemoveFromProject = true`, row label table,
`BuildRemovedControl` copy); tests updated in `ThreeWayChunkDifferTests`, `MergeRunnerTests`,
`LSBReImportEngineTests`; `handoff.md:423-424` updated. Manual case R25 appended (pending run).

**Problem / user intent.** An element present in the original import but **dropped by the new
service** is one `REMOVED` classification (`MakeRemovedEntry` `:375`), defaulting to `KeepCurrent`.
Per the user, the default should depend on whether the user edited it:

- **Unedited + dropped** (the element is the original generated/source content) → default **REMOVE**
  (delete).
- **User-edited + dropped** (in the original, the user has an edited copy, the new service dropped
  it) → default **CONFLICT** (the user must determine the strategy — not auto-kept, not auto-removed).

**Grounding.** `MakeRemovedEntry` `:375-399` currently hard-codes `Classification = REMOVED` (`:383`)
and `Decision = ChunkDecision.KeepCurrent` (`:397`) for all dropped elements. `userEdited` is
detectable: `hasOurs && o.XenonCode != b.XenonCode` (the same `XenonCode` comparison the classifier
uses elsewhere, `:302`). `ChunkDecision.Delete` already exists (`ReImportDiffReport.cs:104`) and
`MergeRunner` handles it.

**Fix (engine + UI + tests).**

- **Engine** (`MakeRemovedEntry`): compute `userEdited = hasOurs && o.XenonCode != b.XenonCode`. If
  `userEdited` → `Classification = CONFLICT`, `Decision = KeepCurrent` (the existing CONFLICT "needs
  review" treatment). If not → `Classification = REMOVED`, `Decision = Delete`. Also update
  `DefaultDecision` `:406-422` so `REMOVED → Delete` (CONFLICT stays `KeepCurrent`) for consistency.
- **UI mirror** `DefaultDecisionFor` `:2571`: `REMOVED → Delete` (CONFLICT unchanged).
- **Row label table** (item 5, `:480-564`): REMOVED now shows a "remove" action (e.g. `− remove`, red);
  user-edited dropped elements are now CONFLICT and show the existing `keep ⚠ review` (amber).
- **Controls**: unedited dropped → `BuildRemovedControl` with the "Remove from project"
  `CheckBox` defaulting **checked** (REMOVE); user-edited dropped → the CONFLICT controls
  (`BuildConflictControls`) with the user choosing the strategy — adopt / keep / hand-merge,
  **plus a "Remove from project" checkbox (R2-6 acceptance: the user picks keep/remove/hand-merge)**.
  The checkbox state lives in `ElementUiState.RemoveFromProject`, whose default is
  per-classification in `StateFor` (REMOVED → true; CONFLICT → false); `SetMode` clears it when
  a content strategy is picked; `MaterializeDecisions` maps CONFLICT + checked →
  `ChunkDecision.Delete` (the engine omits Delete entries); `UpdateDecisionLabel` shows
  "Decision: REMOVE from project" when set.
- **`MaterializeDecisions()`** (`handoff.md:424`): keep the REMOVED → `RemoveFromProject ? Delete :
  KeepCurrent` map; the new default now resolves to `Delete` at the checkbox default.
- **Tests**: update the REMOVED-default assertions — `MergeRunnerTests.cs:255` (was `KeepCurrent`; now
  `Delete` for the unedited case) and add a user-edited-dropped case (now CONFLICT);
  `ThreeWayChunkDifferTests.cs:242, :346, :363, :387`. The test count will shift (was 358/358).

**Acceptance.** An unedited element the new service drops defaults to REMOVE (the merge deletes it); a
user-edited element the new service drops defaults to CONFLICT (the user picks keep/remove/hand-merge);
per-element override is still available in both; the sidebar labels and controls reflect the new
defaults; the REMOVED/CONFLICT test assertions are updated and green; no other classification's default
changes.

**Priority:** P0 — changes merge semantics; do it deliberately with updated tests.

---

## Suggested order

1. **Item 1** (real estate) — everything else reads better once the panes have room.
2. **Item 2a** (context) — one engine call, immediately makes the diff usable.
3. **Item 4** (rendered preview) — biggest quality win; do it before the colored panes so the
   "preview" is the styled one (2b's colors are about the *generated-text* panes, not the source HTML).
4. **Item 2b** (coloring + reference) — the richest interaction work.
5. **Item 5** (default-action bubbles) and **Item 3** (hover previews) — small polish, each shippable
   alone.

**Round 2 order** (each item still independently shippable):

1. **R2-1** (splitter) — the primary layout control; everything reads better with a visible, working
   splitter.
2. **R2-6** (removed-element default) — engine semantics + test updates; P0, do it deliberately while
   the test baseline is fresh (it shifts the 358/358 count).
3. **R2-5** (rendered HTML is the main preview) — biggest perceived-quality win; a separate zone,
   independent of the pane work.
4. **R2-4** (pane scroll + context) — makes the panes scrollable and progressively expandable; lays
   the pane plumbing for R2-2.
5. **R2-2** (intra-line highlighting) — the richest rendering work; builds on R2-4's pane rendering.
6. **R2-3** (magnifying-glass cursor + click) — small polish, shippable alone.

Each item, when implemented, gets: the standing-constraint gates re-run (build 0 errors / 339 warnings
baseline; tests green — **the count shifted after R2-6**: 358 → **359**, which changed the
REMOVED/CONFLICT defaults and their assertions), a manual check in the running app, and a new case
appended to `SlideCreater\Docs\reimport-manual-tests.md` (round-2 cases continue from **R24**).

**Round-2 rework order** (R2-1, R2-3, R2-6 stand; R2-2 / R2-4 / R2-5 reworked), 2026-11-17:

1. **R2-5** (preview actually populated) — the data bridge (`parser.ServiceElements` → NEW-side
   chunks in `PipelineRunner`) is the dependency for everything the user sees in the preview; the
   `LookupBasePreview` fallback and the `RefreshPreview` ordering fixes ride on it. Do it first.
2. **R2-4** (whole-file panes + scroll sync) — needs the `LineDiff.LineMap` engine addition and
   re-renders the pane grid; it also establishes the whole-file rendering path the reworked R2-2
   coloring must work in.
3. **R2-2** (KDiff3-style strong coloring, reference-keyed) — pure rendering + the paired
   `CharDiff` API on top of the existing base; last because it only restyles what R2-4's panes
   already render (both element mode and whole-file mode).

Rework manual cases continue from **R30** (R30 = R2-5, R31 = R2-4, R32 = R2-2).
