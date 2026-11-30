# Re-Import Diff — Immediate UI Fix Plan (Round 6)

Date: 2026-11-27 · Status: **PROPOSED** — six user-reported gripes from the round-5 playthrough, to be fixed in place.
Scope: `SlideCreater\LSBReImportDiffUI.xaml(.cs)` + `LSBReImportDiffUI.ThreeWay.cs` (+ `.MergePane.cs` only for F2's header sync).
The engine (`LutheRun\ReImport\`) stays **untouched** — every item below is UI-side.

This plan follows `diff-conflict.ui.plan.md`. Round-5 status at HEAD (`1d6da36`): Phases A–D committed; **Phase E
(materialization/apply) still pending**, its manual case R49 reserved per the round-5 plan. This plan does not re-open
any round-5 decision except where explicitly marked **SPEC CHANGE** (F3, F4).

## Standing constraints (apply to every phase)

- **Zero new build warnings.** Gate: `dotnet build SlideCreater\SlideCreater.csproj --no-incremental` → 0 errors,
  warning count unchanged from current HEAD.
- **Engine stays pure/UI-free/never-throws.** No WPF in `LutheRun\ReImport\`; no engine surface changes at all this round.
- **House style:** WPF built programmatically (no XAML bindings), non-modal windows `Owner = this`.
- **WPF can't run headless.** Gates per phase: the build above + `dotnet test LutheRunTests\LutheRunTests.csproj`
  green (unchanged — no engine work), plus a manual pass in the running app with its case appended to
  `SlideCreater\Docs\reimport-manual-tests.md`. **This round's cases start at R50** (R49 stays reserved for round-5
  Phase E materialization per the round-5 plan; reclaim it only if that case was never written).

---

## F1 — Context control: replace the dropdown with [±N] [−10] [+10] [Whole file]

**Gripe:** "The context selection line isn't granular. Having a button to load the whole file is great, but we also
want a button that incrementally expands the context by 10 lines per click. With those in place we can get rid of the
dropdown." *(Confirmed: a [−10] shrink button comes along too — without it an expanded view would stay expanded for
the whole session, since context is window-level.)*

**Today.** `MakeContextCombo()` (`LSBReImportDiffUI.xaml.cs:2086`) builds a ComboBox with fixed values
`3 / 5 / 10 / All`; `ContextCombo_SelectionChanged` (line 2117) invalidates the current entry's manual splits and
rebuilds the detail; `_suppressContextEvent` (line 115) guards the rebuild path.

**Change.**

1. In `BuildPanes`' header row (lines 1454–1462), replace `MakeContextCombo()` with a new `MakeContextControls()`:
   - a read-only value label showing the current window — `±3`, `±13`, … or `All`;
   - a **[−10]** button: `SetContext(_contextLines - 10)`; disabled when `_contextLines <= LineDiff.DefaultContext`
     (the engine's own hunk context is the floor — starting at 3 and stepping by ±10, 3 is the minimum reachable);
   - a **[+10 lines]** button: `SetContext(_contextLines + 10)`; disabled when `_contextLines == AllContextLines`;
   - a **[Whole file]** button: `SetContext(AllContextLines)`; disabled when already at whole-file.
2. Extract the shared body of `ContextCombo_SelectionChanged` into `SetContext(int ctx)`: set `_contextLines`,
   invalidate the current entry's snapshot (`s.ManualHunks = null; s.ManualRef = null; s.ManualCtx = null`) and call
   `BuildDetail(entry)`. All three buttons route through it — split-invalidation semantics are unchanged (picks
   survive, they're span-keyed).
3. Delete: `MakeContextCombo`, `ContextCombo_SelectionChanged`, `_suppressContextEvent` (all uses at lines 115, 2119,
   2158–2160) and the combo-restore plumbing that existed only for it.
4. Keep the initial default `_contextLines = LineDiff.DefaultContext` (= 3 — **confirmed**; so the first render matches
   the engine's own hunks exactly, comment at lines 109–110). Stepping then runs 3 → 13 → 23 → … and back down via [−10].
5. Style all three buttons with the F5 flat toolbar-button helper (F5 lands before F1 in the suggested order).

**Acceptance.** No context dropdown anywhere in the window; the label always shows the effective window; each [+10 lines]
click adds exactly 10 and re-renders in place, each [−10] click subtracts exactly 10 (disabled at the floor of 3);
[Whole file] reveals all file-context stretches at once; +10/Whole-file disabled (not hidden) at whole-file; changing
context still invalidates manual splits for the current element only, picks survive, and the window-level value persists
across element switches (as today).

**Manual case: R53.**

---

## F2 — BUG: three-way panes need horizontal scrolling (text is cut off)

**Gripe:** "The 3 way diff panes need horizontal scrolling. The text is cutoff and I can't see it."

**Today.** `MakeThreeWayViewer` (`LSBReImportDiffUI.ThreeWay.cs:404–411`) wraps the item host in a ScrollViewer with
`HorizontalScrollBarVisibility = Disabled`; every item grid uses three **star** columns, and cell text blocks use
`TextWrapping.Wrap` (line 1376 for data rows, line 659 for file-context rows) — so long lines wrap or clip instead of
scrolling.

**Change.**

1. **Compute per-pane content widths once per render.** For each pane `p`, take the max natural width over all rendered
   rows of that cell's text (Consolas 11 is monospace, so measure with `FormattedText` over prefix + line text — or
   char-count × advance). Pane column width = gutter (48px) + max content + ~8px padding; floor each pane at ~160px so
   an empty side still shows its gutter. Total viewer width = sum of the three.
2. **Shared pixel columns.** Replace the star columns in `AppendRowTriple`'s grid (lines 1259–1262) and
   `AppendFileCtxRow`'s grid (lines 638–642) with explicit pixel widths from that computed array — every item uses the
   same three widths, so panes stay aligned by construction. Set cell text blocks to `TextWrapping.NoWrap`.
3. **Full-width items** (`AppendSeparatorRow`, `AppendCollapseRow`, `AppendHunkHeaderRow`) get an explicit
   `Width = total` so their bars span exactly the three panes; set the host StackPanel's `Width = total` so the
   #E6E8EB gap background extends under all content.
4. **Enable horizontal scrolling:** body ScrollViewer → `HorizontalScrollBarVisibility = Auto` (line 407).
5. **Sticky pane headers.** The BASE / CURRENT / NEW header row (lines 338–397) currently sits outside the body
   ScrollViewer, so it would not follow a horizontal scroll. Wrap it in its own horizontal-only ScrollViewer and mirror
   `HorizontalOffset` from the body's `ScrollChanged` (re-entrancy guard; vertical stays pinned). Same pattern as the
   old R31 cross-pane sync.

*Performance note:* width computation is O(rows × 3) measurements per render — fine for thousands of rows; if it ever
matters, cache measured widths in a `Dictionary<string, double>` keyed by line text (most lines repeat across panes).
*Non-goal (v1):* stretching the three columns to fill surplus window width when content is narrower than the viewport —
left-aligned at natural width is acceptable; revisit if it feels empty.

**REVISED after first implementation (user feedback, 2026-11-30).** The original design sized panes to their content in
ONE shared horizontal scroll — which pushed whole panes off-screen when lines were long. User requirement: *"the default
width for each [pane] should be 1/3 of the view so I can see all 3 side by side; horizontal scrolling then needs to work
so I can scroll, all while still keeping the 3 panes in view at all times."* The implemented design instead:

1. **Equal star columns.** Each pane gets exactly 1/3 of the viewer width (star columns) — all three always visible at
   every window size; no content-width measurement (`MeasurePaneWidths` et al. deleted).
2. **Per-pane horizontal scrolling.** Consecutive line rows are buffered per pane and flushed as a "line block" — a 3-star
   grid whose cells are each pane's own horizontal `ScrollViewer` over that pane's cell stack. Scrolling one pane never
   moves the others; all three stay in view at all times.
3. **Full-width chrome stays shared.** Separators / collapse bars / hunk headers go straight into the shared vertical flow
   at full viewport width (they flush any pending line run first) — they span all three panes and never scroll away from
   their lines.
4. **Row alignment by uniform heights.** Every cell gets a uniform explicit height (`MeasureLineHeight()` + 2.5 for
   CONFLICT mod bottom edges), so the independent per-pane stacks can't drift out of row alignment; vertical scrolling is
   one shared ScrollViewer (horizontal disabled).
5. **Uniform bands.** Each cell binds `MinWidth` to its own pane's `ViewportWidth` (FindAncestor binding) so short lines
   still fill the full 1/3 band — the familiar uniform look.
6. **Static headers.** Pane headers are fixed star columns above their panes; the old header/body offset-mirroring code is
   gone (panes no longer move as a whole).

**REVISED #2 after user feedback (2026-11-30).** The per-block scrollbars produced "a bunch" of unlinked bars. User
requirement: *"I'd rather just have 1 set of horizontal scroll bars... we'd ideally tie the scroll between all 3 panes,
so I'm seeing the same character range from each line."* Implemented on top of revision #1 (no other changes):

7. **One visible scrollbar row.** Per-run display widths are measured while rows are buffered (`MeasurePaneText`,
   Consolas 11 — `PanePrefix`/`PaneDisplayText` re-added for this). The line block with the widest content across all
   three panes is the "master": its three per-pane viewers keep `Auto` bars (one visible row, one bar per pane); every
   other per-pane viewer is set to `Hidden` — still programmatically scrollable.
8. **Linked horizontal scrolling.** ALL per-pane viewers are linked via bidirectional `ScrollChanged` with a shared
   re-entrancy guard: dragging any visible bar sets every viewer's `HorizontalOffset`, each clamped to its own max, so
   all three panes show the same character range and shorter lines never lose content (scrolling back always shows whole
   lines). The 0.5px offset threshold plus the guard makes the link feedback-safe in either dispatch order.

**Acceptance (revised).** All three panes visible side by side at every size; long lines never wrap; exactly ONE row of
linked scrollbars (under the widest line block) drives all three panes to the same character range, with shorter panes
clamping without losing content; rows stay line-aligned across panes under any combination of vertical/horizontal
scrolling; headers always above their panes; full-width items span all three panes; vertical scrolling and all existing
interactions (right-click split, pick segments, collapse toggles) unchanged.

**Manual case: R50.**

---

## F3 — Default comparison reference is CURRENT, not BASE *(SPEC CHANGE)*

**Gripe:** "The default comparison should always be from CURRENT not BASE."

**Today.** `private ReferenceSide _referenceSide = ReferenceSide.Base;` (`LSBReImportDiffUI.xaml.cs:122`). The
reference side keys the coloring (spec §3.4), positions the REF badge, sets the char-mark base text
(`ThreeWay.cs:266/295`), and determines which side's text unresolved merge lines display
(`MergePane.cs:391`).

**Change.** One line: initializer → `ReferenceSide.Current`. Everything else derives automatically —
`MakeReferenceCombo` restores from the field, the REF badge moves to the CURRENT pane header, char marks compute
against CURRENT rows, and CONFLICT hunks' unresolved lines show CURRENT's text (consistent with their KeepCurrent
apply default). The value stays window-level (persists across element switches), exactly as today.

**Unaffected:** `LocateFileContext`'s side priority (NEW > CURRENT > BASE) is about file-context location, not the
reference coloring — leave it. Hunk grouping is reference-invariant by spec — no change.

**Acceptance.** On window open the Reference combo reads **CURRENT**, the REF badge sits above the CURRENT pane, and a
CONFLICT's unresolved lines show CURRENT text; switching to BASE / NEW still re-keys coloring in place with picks
surviving (span-keyed); engine untouched.

**Manual case: R51.**

---

## F4 — Per-element selections persist across element switches + per-element "Reset all" *(SPEC CHANGE)*

**Gripe:** "We need to track the state of user's selections for each element. If I break up hunks into smaller ones and
choose how to handle merges, these should persist when I switch between elements — so I can go back and change them, or
when ready apply my selection and complete the import. An optional reset-all button per element would let users get
back to a fresh state."

**Today.** `BuildDetail` (`LSBReImportDiffUI.xaml.cs:1189–1204`) **discards** the outgoing element's user-driven split
state and per-hunk picks when leaving it ("the mock's manual snapshot + pick set are per-viewed-element"). `Mode`,
`RemoveFromProject`, `AddToProject` and `OpenStretches` already persist in `_uiState[entry]`.

**Spec change (supersedes the W5.3 discard-on-leave comment at lines 1191–1193):** selections are **persistent per
window session**, keyed by element, so a user can work through many elements and then [Apply selection…] once. Round-5
decisions D4/D6/D7 are unaffected — only the persistence scope changes; note it in the round-5 plan doc when updating
comments.

**Change.**

1. **Remove the discard block** in `BuildDetail` (lines 1194–1204) and update its comment. Re-entry already restores
   everything from `_uiState[entry]`: manual splits via the snapshot check (`ThreeWay.cs:856`), hunk-header picks, and
   the merge pane — no other wiring needed. Reference/context changes still invalidate the *current* entry's splits as
   today (snapshot semantics unchanged).
2. **Dirty check:** add `ElementUiState.IsDirty(ElementDiff entry)` — true when any field differs from fresh defaults:
   `Mode != Auto`, `RemoveFromProject != (cls == REMOVED)`, `!AddToProject`, `ManualHunks != null`, non-empty
   `HunkPicks` or `HunkLineEdits`.
3. **Reset button (confirmed: decision-bar row):** a small ghost "↺ Reset" button appended to `decisionBar` after the
   per-classification control rows (`BuildConflictControls` line 2073, `BuildGeneratedControls`, `BuildAddedControl`,
   `BuildRemovedControl`, `BuildUserEditedControls`), visible **only when dirty**, tooltip *"Reset this element — clear
   picks, splits and edits back to defaults."* The bar always exists for every classification (it carries the status
   label even where no buttons are added — UNCHANGED / USER_OWNED), so the placement is uniform; those two can only be
   dirty via hunk-header picks, in which case the button sits next to the status label. On click: restore every
   `ElementUiState` field to fresh defaults (Mode=Auto; RemoveFromProject per classification; AddToProject=true;
   ManualHunks/ManualRef/ManualCtx=null; HunkPicks=null; HunkLineEdits cleared; OpenStretches cleared) and re-run
   `BuildDetail(entry)`. Other elements' state is untouched.
4. **Apply flow unchanged:** `MaterializeDecisions` (line 3867+) already iterates *all* entries reading `_uiState`, so
   persistent state is exactly what [Apply selection…] needs; D6's unresolved-hunk warning still applies per element at
   apply time.

**Acceptance.** Pick versions and split hunks on element A, switch to B and back → picks and splits intact (merge pane
re-derives identically); [Apply selection…] materializes every element's persistent state; the ↺ Reset on the decision
bar row appears only when dirty, clears that one element completely (including merge-line edits), re-renders fresh, and
leaves other elements' selections alone.

**Manual case: R54.**

---

## F5 — Restyle the default WPF buttons/tabs to match the window's modern look

**Gripe:** "These old fashioned WPF buttons/tab controls suck ass! Make them pretty and match the style of the rest of
the re-import UI."

**Today.** Only `MakeDecisionButton`'s primary variant has custom styling (blue #1E66C7 fill). Everything else is
default WPF Aero chrome: the bottom bar [Apply defaults…] / [Apply selection…] / [Export report (HTML)] / [Cancel]
(`LSBReImportDiffUI.xaml:28–38`), `Order:` [Grouped]/[Source order] (lines 65–70), the toolbar toggles
([changed chars], [modified hue], [Colors…]), the Preview-tab buttons, and the `mainTabs` tab headers. The window's own
modern vocabulary — flat pills/chips with rounded corners, colored status badges, blue primary — is what "the rest of
the re-import UI" means here.

**Change.** Introduce shared style helpers (programmatic, house style) and apply them at every creation site:

1. **Palette constants:** flat button bg `#FFFFFF`, border `#CBD5E1`, hover `#F0F4F8`, pressed `#E2E8F0`; primary fill
   `#1E66C7` (hover `#1A5CB0`) with white text; ghost = transparent bg, `#6B7280` text.
2. **Button helpers:** `MakeFlatButton(text, onClick)` and `MakePrimaryButton(text, onClick)` — rounded corners (4–6px),
   padding 8×4, font size 11, hover/pressed feedback via a ControlTemplate with triggers (or MouseEnter/Leave/Down/Up
   background swaps). Refactor `MakeDecisionButton` onto the same helpers.
3. **Apply to:** bottom bar — [Apply selection…] = primary blue (the main action), [Apply defaults…] /
   [Export report (HTML)] = flat secondary, [Cancel] = ghost; `Order:` buttons = flat, keeping the bold-when-active
   behavior (or a segmented look: active = white fill + border, inactive = transparent gray text); toolbar toggles and
   [Colors…] = flat; Preview-tab buttons = flat. F1's new context buttons use these helpers directly.
4. **Tabs:** `mainTabs.ItemContainerStyle` — a flat template replacing the default trapezoid chrome: selected tab =
   white background, bold `#1F2937` text, 1px `#CBD5E1` border with rounded top corners; unselected = transparent bg,
   `#6B7280` text. Content area stays borderless (`BorderThickness="0"` already set).
5. **Combo + checkboxes (confirmed in scope this round):** flat template for the Reference combo — white fill, 1px
   `#CBD5E1` border, rounded corners, hover `#F0F4F8`, a simple chevron glyph instead of the Aero arrow; and flat
   decision-bar checkboxes ([Remove from project], [Add to project]) — square indicator with an accent check when
   checked (`#1E66C7`), no Aero gradient box. Both via `ItemContainerStyle`/template helpers in house style, applied at
   the creation sites (`MakeReferenceCombo`, the checkbox builders inside `Build*Controls`).

**Acceptance.** No default Aero gradient buttons, trapezoid tabs, combo chrome or check boxes visible anywhere in the
window; hover/pressed feedback on every restyled control; [Apply selection…] is visually dominant; all existing click
behavior unchanged; build clean.

**Manual case: R52 (visual pass over every tab and both sort modes).**

---

## F6 — Details-tab asset list: 3-column sortable view, sorted by action

**Gripe:** "The details tab should sort assets by action (removed/added) — the interleaved option isn't great. Put it in
a nice list view with 3 columns: icon/preview, name, action (add/remove), and allow sorting by name and action."

**Today.** `BuildAssetPanel` (`LSBReImportDiffUI.xaml.cs:2474`) appends a flat StackPanel of rows
[thumbnail | name | long status text] sorted **by name only**, so added/dropped entries interleave; row layout in
`MakeAssetRow` (line 2583); colors via `StatusBrush` (line 2889).

**Change.**

1. Extend `AssetRowInfo` with an action enum `{ Added, Dropped, Replaced, Unchanged }` plus a sort rank. Default order:
   **Dropped first** (the risky ones — no longer referenced), then Added, Replaced, Unchanged; within a group, name
   ascending. *One-line change if you'd rather have added-first.*
2. Replace the row loop with a table-like list in `detailsPanel`:
   - **Header row:** [icon column ~48px | Name (star) | Action (~170px)] where **Name** and **Action** are clickable —
     clicking toggles that key's direction (▲/▼ shown on the active header); re-sorting rebuilds the rows in place
     (no data binding, house style).
   - **Rows:** [icon/preview 28×28 | name | short colored action label]. The icon keeps the existing `ThumbImageFor` +
     hover-magnifier + click-to-preview behavior (R29); the Action cell shows a bold short label (Added / Dropped /
     Replaced / Unchanged) in the existing `StatusBrush` colors, with the long reason ("new asset", "no longer
     referenced", "content changed") moved to a row tooltip.
3. Keep the "N assets referenced by this element:" title above the list; keep the no-assets → no-section behavior (S3).

**Acceptance.** The Details tab shows a column-headed table; the default view groups by action with no interleaving;
clicking **Name** sorts alphabetically and toggles direction, clicking **Action** re-groups; thumbnails still hover-
magnify and click-preview; replaced/unchanged rows present with their labels and colors.

**Manual case: R55.**

---

## Suggested order

1. **F2** — the horizontal-scroll bug first (it's a defect, not a feature). → manual case **R50**
2. **F3** — one-line default change; trivial to verify alongside F2's pass. → **R51**
3. **F5** — style foundation next, so the new controls added by F1/F4 are born styled. → **R52**
4. **F1** — context control swap (uses F5 helpers). → **R53**
5. **F4** — persistence + reset button (the spec change; biggest behavioral delta). → **R54**
6. **F6** — asset list rework, independent of the rest. → **R55**

Each phase ships with the standing-constraint gates re-run and its manual case appended to
`SlideCreater\Docs\reimport-manual-tests.md`. F3/F4 are spec changes: update the W5.3 comment at lines 1191–1193 and
note both in `diff-conflict.ui.plan.md` when the round is committed.
