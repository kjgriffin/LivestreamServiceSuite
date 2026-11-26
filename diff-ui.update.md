# Re-import 3-way diff UI — progress update (W5.3 / W5.4)

Status: **W5.1 + W5.2 + W5.3 + W5.4 complete — all gates green (SlideCreater 0/339 · LutheRun 0/266 · tests 464/464)**
Date: 2026-11-24 · Branch: `re-import` · Repo: `D:\src\LivestreamServiceSuite`

## Objective

Rework the reimport diff window (`LSBReImportDiffUI`) into a kdiff3-style 3-pane
(BASE | CURRENT | NEW) row-triple viewer with per-sub-hunk split + decision cards matching
the locked **Style B** mockup (round 4). Then append the manual test cases and run the final
gate (W5.4).

## Completed

### W5.1 — engine (done, green)
- `LutheRun\ReImport\ThreeWayLineDiff.cs` (758 lines) — pure, no I/O, no new NuGet deps:
  - `Diff(base, current, new) → List<ThreeWayLineRow>` (L171)
  - `GroupHunks(rows, ctx = 3) → List<ThreeWayHunk>` (L207–254): maximal non-Equal runs;
    merges when the gap between runs < 2·ctx; span = outermost changed rows (no context padding)
  - `CanSplit(rows, hunk, splitRow)` (L265): true iff both halves keep ≥ 1 changed row
    (splitRow 0-based = first row of the RIGHT half)
  - `Split(rows, hunk, splitRow) → (Left, Right)` **named tuple** (L285–297); each side trimmed
    to its own changed span; throws on nulls / out-of-range / no-changed-row
  - `DefaultContext = 3`, `MaxDpCells = 4_000_000` (degrades positionally, never throws)
- `ThreeWayStatus`: Equal, ModifiedCurrent, ModifiedNew, ModifiedBoth, Conflict,
  AddedCurrent, AddedNew, AddedBoth, RemovedCurrent, RemovedNew, RemovedBoth.
- `ThreeWayLineRow { Base, Current, New (string|null), Status }` — cells keep their original
  terminator; `null` = absent on that side.
- `ThreeWayHunk { FirstRow, LastRow, HasConflict }` (0-based inclusive).
- Tests: `LutheRunTests\ReImport\ThreeWayLineDiffTests.cs` — **34/34 green**.

### W5.2 — wiring (done, green)
- `LutheRun\ReImport\ThreeWayChunkDiffer.cs` fills `ElementDiff.ThreeWayLines` +
  `ThreeWayHunks` for **every** entry (USER_OWNED → `Diff("", oo, "")` → all AddedCurrent).
- `ElementDiff` DTOs (`ReImportDiffReport.cs` L49–170): `ThreeWayLines` (L102),
  `ThreeWayHunks` (L108), 2-way `Hunk` (L143–170) retained — load-bearing for
  `ComposeHandMerged` + splice.
- Tests: `ThreeWayChunkDifferTests.cs` — **38/38 green**.
- Suite: **LutheRunTests 464/464 green**; SlideCreater build **0 errors / 339 warnings**
  (baseline unchanged).

### W5.3 — recon (complete) · code written & gates green
All WPF edit targets in `SlideCreater\LSBReImportDiffUI.xaml.cs` (5432 lines) have been
re-read **verbatim** across sessions, including this session's passes:
- L90–289: fields, `DecisionMode`, `ReferenceSide` (private window enum), `ElementUiState`
  (L214–227), `WholeSide`, `PaneSpec`, `SyncPane`, `AssetRowInfo`.
- L1195–1454: `BuildDetail` (L1218–1405) + `NoteFor` (L1412–1441).
- L1455–1934: `BuildPanes` (L1445–1546), `RebuildPaneGrid` (L1554–1566), `MakePanes`
  (L1580–1611), `WholeTextFor`, `StoredHintAppliesTo`, `MakePane` (L1668–1840), scroll-sync
  helpers (`TopLineAt`, `OffsetOfLine`, `FirstRealLineAtOrAfter`, `LastRealLine`).
- L1935–2334: `Pane_ScrollChanged`, `PanesFor` (L1973–2016), `ReferenceTextFor`,
  `MakeReferenceCombo` (L2049–2067), `ReferenceCombo_SelectionChanged` (L2069–2090),
  `LineClass`/`PaneLine`/`PaneRow`, **palette L2135–2152** (verbatim incl.
  `ChunkSpanBrush` #FFF1B8 / `ChunkSpanEdgeBrush` #E0B84F), `MergedAgainstReference`
  (L2173–2271), `SplitLines`, `SafeLine`, `AppendCharHighlightedRuns` head.
- L2334–2813: `LineClassBrush`, `ColorsButton_Click`, `MakeColorPicker` (L2383–2479),
  `MakeColorRow`, `BrushToHex`, `TryParseHexColor`, `ApplyDiffColors` (L2574–2582),
  `OmittedText`, `AppendOmittedMarker`, `SpanWindowRows`, `ChangeRunWindowRows`,
  `MakeContextStepButton` (L2715–2728), `PaneContextStep_Click` (L2738–2768),
  `MakeReadOnlyPane` (L2770–2803), `BuildConflictControls` head.
- L2814–3513: `BuildConflictControls` body (L2807–2876), `MakeHunkCard` (L2878–2933),
  `HunkRangeLabel` (L2935–2944), `OnHunkToggled` (L2946–2976), `MakeContextCombo`
  (L2986–3007), `ContextCombo_SelectionChanged` (L3017–3064), `BuildGeneratedControls`
  (L3068–3086), `BuildHandMergePanel` (L3090–3134), `InsertAtCaret`, `BuildAddedControl`,
  `BuildRemovedControl`, `SetMode` (L3196–3246), `UpdateDecisionLabel` (L3248–3312),
  `PrefillHandMerge` (L3314–3327), `MakeDecisionButton` (L3333–3351), `AddDetailSection`,
  `AddDetailChip`, `BuildAssetPanel` head.
- L4746–5035: `StateFor` (L4748–4763), `EffectiveHunks` (L4765–4792), `ActiveHunks`,
  `CountLines`, `ComposeHandMerged`, `DefaultDecisionFor`, `ResetToDefaults`,
  `MaterializeDecisions` (L4941–5016).
- XAML: `LSBReImportDiffUI.xaml` — `panesHost` 3-row grid (L113–119),
  `diffExtrasHost` MaxHeight 420 (L121–124).
- Oracle: `reimport-diff-mockups\round4\r4.js` (L1–949) fully re-verified verbatim;
  `diff.css` + `style-b.html` locked.

## Locked design decisions (W5.3)

### Engine contract
- Reference invariance (spec §3.4): the reference selector **changes coloring only, never the
  hunk list**. Engine `CanSplit`/`Split` (status-based) ≡ mock `splitPoints` (ref-based).
- Context re-run (spec §3.6): Context selector (3/5/10/All) re-runs `GroupHunks`; the UI
  derives effective hunks per render via
  `ThreeWayLineDiff.GroupHunks(entry.ThreeWayLines, currentCtx)` (NOT the stored
  `entry.ThreeWayHunks`), or the manual list when the snapshot key (element, ref, ctx) matches.

### State design (`ElementUiState`, extend L214–227)
Add to the existing `Mode` / `HunkAdopt bool[]` / `HandEdit` / `RemoveFromProject` /
`AddToProject` / `Hunks`:
- `ManualHunks` (`List<ThreeWayHunk>?`, null = defaults)
- `ManualRef` (`ReferenceSide?`) + `ManualCtx` (`int?`) — snapshot key
- `HunkDecisions` (`Dictionary<string, bool>`, key `"{FirstRow}-{LastRow}"` → adopt?)
- `OpenStretches` (`HashSet<string>`, per-element; survives split reset/invalidation)

Element-switch invalidation in `BuildDetail`: when `entry != _currentEntry` (checked BEFORE
the assignment), clear the OLD entry's `ManualHunks`/`ManualRef`/`ManualCtx`/`HunkDecisions`
(keep `OpenStretches`).

### Oracle semantics (r4.js, to be ported)
- `hunkSpans` = maximal changed-row runs, merge gap < 2·ctx.
- `sliceHunk(s,e)` = trimmed changed span in [s,e] or null.
- `splitPoints` = i in [h.s+1, h.e] where both slices non-null.
- `effectiveHunks` = manual if (el,ref,ctx) match, else default.
- `applySplit` splices (left,right) at hunkIdx; `resetSplits` clears manual + adopted +
  rejected (keeps `open`).
- `hunkKey = el.id + ":" + s + "-" + e`.
- Cards: decided = adopted?true : rejected?false : `defaultAdopt = (cls == GENERATED_UPDATED)`.
- buildItems: ALWAYS fold; per-hunk context window `[max(0,s−ctx), min(n−1,e+ctx)]`;
  file-ctx before: hidden top lines FIRST then ctx lines; inter-window gap; tail; after: ctx
  lines first then "below" collapse; grey separators "element begins — {name}" / "element ends".
- emitItem: per-pane running gutters (init {base:0,current:0:new:0}); file-ctx rows bump ALL
  panes, render identical in every pane; gap cell "·" no bump; del cell ghosts ref text,
  gutter = ref line number (ri+1), no self-bump; add/ctx/mod bump own pane; `cellState`:
  both null→gap; pane null→del; ref null→add; pane==ref→ctx; else text equality→ctx/mod;
  `charDiff` n·m>200000→whole text, tie→reference consumed first; mod char-diff base = ref
  row text (or "").
- Compact labels: "7–8, 10" (en-dash, comma-space); changed rows 1-based.
- Hunk header: "HUNK {n} · shown {lo+1}–{hi+1} · changed {compact}"; split buttons
  "⎇ split before {N}" only where `CanSplit`; "reset splits" only when manual matches.

### Palette (diff.css exact, replacing L2135–2152)
- line ctx #FBFCFD / text #374151
- add line #E7F6ED / text #14532D / edge #22C55E / char-mark #D7F0DF
- del line #FDECEC / text #7F1D1D / edge #EF4444 / char-mark #FBE0E0
- mod line #F4F0FB / text #3B2A5A / edge #7C3AED / char-mark #E4D9F7
- hue-blue mod line #EEF4FD / text #1E3A5F / edge #2563EB / char-mark #D8E6FB
- gap #F4F5F7 / text #C3C9D1; sep #C9CCD1
- collapse bg #EEF0F3 / fg #475569
- hunk header bg #2F3540 highlight #FBBF24
- conflict red bottom edge #EF4444 + "⚡" prefix
- Left edge via `Border` `BorderThickness = new Thickness(3,0,0,0)` + edge-color BorderBrush.

### Retire (delete bottom-to-top first, then content-based edits)
- `BuildPanes` body (rewrite in place) · `RebuildPaneGrid` (keep name + in-place-replace
  semantics) · `MakePanes` · `MakePane` · scroll-sync (`_syncPanes`/`_syncLock`/`_syncMaps`,
  `Pane_ScrollChanged`, `TopLineAt`, `OffsetOfLine`, `FirstRealLineAtOrAfter`, `LastRealLine`)
  · `PanesFor` · `ReferenceTextFor` · `LineClass` · `PaneLine` · `PaneRow` ·
  `MergedAgainstReference` · `LineClassBrush` · `ChunkSpanBrush` + `ChunkSpanEdgeBrush`
  (retire amber tint) · `OmittedText` · `AppendOmittedMarker` · `SpanWindowRows` ·
  `ChangeRunWindowRows` · `MakeContextStepButton` · `PaneContextStep_Click` ·
  `_paneContext` + `_paneContextLabel` · `PaneSpec` **AND** `WholeSide` **AND** `SyncPane`
  (orphan trio) · `MakeHunkCard` · `HunkRangeLabel`.

### Keep
- `MakeReadOnlyPane` (also used by source-preview boxes) · `MakeColorPicker` + `MakeColorRow`
  + `BrushToHex` + `TryParseHexColor` · `ApplyDiffColors` (retarget to honor hue toggle) ·
  `ColorsButton_Click` · `MakeReferenceCombo` + `ReferenceCombo_SelectionChanged` (add split
  invalidation) · `_referenceSide` · `AppendCharHighlightedRuns` · `SplitLines` · `SafeLine` ·
  `WholeTextFor` + `StoredHintAppliesTo` · `NoteFor` · `MaterializeDecisions` ·
  `ResetToDefaults` · `DefaultDecisionFor` · `EffectiveHunks` (retarget to 3-way) ·
  `ActiveHunks` · `CountLines` · `ComposeHandMerged` · `BuildHandMergePanel` · `InsertAtCaret`
  · `BuildAddedControl` · `BuildRemovedControl` · `BuildConflictControls` (rewire around
  cards) · `SetMode` · `UpdateDecisionLabel` · `PrefillHandMerge` · `MakeDecisionButton` ·
  `OnHunkToggled` (reimplement around cards) · `BuildGeneratedControls` · `BuildAssetPanel` ·
  preview zone.

> **Deviation from the Keep list (2026-11-25):** `AppendCharHighlightedRuns` was deleted, not
> kept — its only caller (`MakePane`) had already been removed by the rework, and its brushes
> (`AddedCharBrush` / `DeletedCharBrush`) were retired with it. Character-level marks are now
> rendered directly in the partial file's cell builder: add-family marks (#D7F0DF/#166534) for
> Add cells, active-hue mod-marks for Mod-cell Add tokens, del-mark + strikethrough for Del
> tokens.

## W5.3 implementation plan

1. Extend `ElementUiState` with `ManualHunks`, `ManualRef`/`ManualCtx`, `HunkDecisions`,
   `OpenStretches`.
2. New partial file `SlideCreater\LSBReImportDiffUI.ThreeWay.cs` — row-triple viewer,
   item stream (always fold), cell oracle, per-pane gutters, hunk headers with split buttons
   + "reset splits", split via `ThreeWayLineDiff.Split` spliced into manual list,
   split-state invalidation, collapse-row toggle (rebuild item stream from scratch each
   render).
3. Per-(sub-)hunk cards for CONFLICT + GENERATED_UPDATED into `diffExtrasHost` after the
   note; card order = effective 3-way hunk order; `s.Hunks` = derived 2-way `List<Hunk>`;
   `s.HunkAdopt` from decision map with `defaultAdopt = (cls == GENERATED_UPDATED)`;
   toggles → `OnHunkToggled` → `SetMode` mapping.
4. Wire `_hunkCheckboxes` replacement through `BuildDetail` (L1235) and `SetMode`
   else-branch (L3227–3237, must also write the decision map); keep `IsDecidable` working.
5. Context combo 3/5/10/All (replace old items; retire `_paneContext` stepper); reference
   combo = recolor-only but invalidates manual split state.
6. Toolbar in `panesHost` header row: reference select, context combo, changed-chars
   on/off, modified purple/blue toggle, legend, Colors…
7. Grey separator rows ("element begins — {name}" / "element ends") replacing amber tint.
8. `BuildPanes` rewritten in place: toolbar header + `RebuildPaneGrid(entry)` (name kept,
   in-place replace, `Grid.SetRow 1`) + classification notes in row 2 (UNCHANGED /
   USER_EDITED strings preserved verbatim).
9. Delete retired members bottom-to-top first, then content-based edits.
10. Gates.

## Next steps

1. ~~Write `SlideCreater\LSBReImportDiffUI.ThreeWay.cs` (partial).~~ — done.
2. ~~Apply `LSBReImportDiffUI.xaml.cs` edits per the plan above.~~ — done.
3. ~~Run gates; iterate to fix.~~ — done: SlideCreater 0 errors / 339 warnings, LutheRun
   0/266, tests 464/464 (two fixes along the way: hunk numbering is 1-based display order;
   del gutter = the reference side's own ordinal from the row model, not a running counter).
4. W5.4: append the manual cases (spec §6, `reimport-diff-engine-spec.md` L337–364) to
   `SlideCreater\Docs\reimport-manual-tests.md` as case R44; run the final gate. — done (final
   gate re-run green: SlideCreater 0/339, LutheRun 0/266, tests 464/464).

## Gates & baselines

- `SlideCreater`: 0 errors / 339 warnings (unchanged baseline).
- `LutheRun`: 0 errors / 266 warnings.
- `LutheRunTests`: build 0 errors / 427 warnings (pre-existing); **464 tests green**.
- `LutheRun` stays pure — no I/O, no new NuGet deps.
- WPF house style: no XAML bindings, non-modal `Owner = this`, programmatic UI.
- Shell is PowerShell — use `;` (not `&&`) between statements.

## Relevant files

| File | Role |
|---|---|
| `SlideCreater\LSBReImportDiffUI.xaml.cs` | WPF window to rework (5432 lines; all targets captured) |
| `SlideCreater\LSBReImportDiffUI.xaml` | layout (panesHost 3-row grid; diffExtrasHost) |
| `reimport-diff-mockups\round4\r4.js` | behavioral oracle (L1–949 verified) |
| `reimport-diff-mockups\round4\diff.css` + `style-b.html` | locked Style B (palette + classes) |
| `reimport-diff-engine-spec.md` | authoritative spec (§3.4 split L170–221, §3.6 display L259–295, §5 gates, §6 manual cases) |
| `LutheRun\ReImport\ThreeWayLineDiff.cs` | W5.1 engine |
| `LutheRun\ReImport\ThreeWayChunkDiffer.cs` | fills `ThreeWayLines`/`ThreeWayHunks` |
| `LutheRun\ReImport\ReImportDiffReport.cs` | `ElementDiff` DTOs |
| `LutheRunTests\ReImport\ThreeWayLineDiffTests.cs` | 34 green |
| `LutheRunTests\ReImport\ThreeWayChunkDifferTests.cs` | 38 green |
| `SlideCreater\Docs\reimport-manual-tests.md` | W5.4 append target |
| `feature-implementation-plan.md` | canonical feature plan |

## Gotchas

- `ReferenceSide` (L197–203) is a **private WPF enum** in the window — NOT a LutheRun type;
  `ElementUiState.ManualRef` must use it.
- `WholeSide` (L229–235) is referenced only by `PaneSpec`/`SyncPane` → delete all three together.
- `MakeReadOnlyPane` (L2770–2803) serves the source-preview boxes too — keep it.
- CS0136: keep branch locals uniquely named (no method-level local sharing a name with a
  block-scoped local in a nested block).
- r4.js collapse/expand: `state.open` is a Set of keys; expanded "above" renders hidden top
  lines FIRST then ctx lines; toggling a key re-renders the whole viewer (counters recomputed
  from scratch each render) — the WPF port must rebuild the item stream, not patch.
- e1 baseline (0-based) for split verification: `R(0..5)` aligned, `R(6,6,6)` date,
  `R(7,7,7)` time, `R(8,8,8)` ack-lsb, `R(null,9,null)` CCLI, `R(9,10,9)`, `R(10,11,10)`;
  changed rows 6,7,9 → hunk [6,9]; UI "split before 8 / 9 / 10" (no button at 7).
