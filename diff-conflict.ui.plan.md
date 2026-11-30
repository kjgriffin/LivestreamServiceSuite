# Re-Import Diff — Conflict Resolution Rework (Round 5)

Date: 2026-11-25 · rev 2: 2026-11-26 (user playthrough feedback #1–#4 incorporated into the mockups and this plan)
Status: **DECIDED** — user has played both variants, chosen **Variant A**, and answered all open questions Q1–Q7
(see below); the design is locked as embodied in the rev-2 mockups. **No implementation started** — begin Phase A on
go-ahead.
Scope: `SlideCreater\LSBReImportDiffUI.xaml(.cs)` + `LSBReImportDiffUI.ThreeWay.cs` (the W5.3 round-4 3-way viewer).
The engine (`LutheRun\ReImport\`) is expected to stay **untouched**: the merge product is composed UI-side into
`ElementDiff.HandMergedText`, which `MergeRunner` already writes verbatim in its `HandMerged` path — no new engine
surface is needed for any item below.

**Working-tree note:** the round-4 (W5.3 Style B) rework and the R3/R4 fix rounds are on branch `re-import`. Confirm
what is committed before starting, so each phase's diff stays reviewable.

## Standing constraints (apply to every phase)

- **Zero new build warnings.** Gate: `dotnet build SlideCreater\SlideCreater.csproj --no-incremental` → 0 errors,
  **339 warnings = pre-existing baseline**.
- **Engine stays pure/UI-free/never-throws.** No WPF in `LutheRun\ReImport\`. UI may call the existing pure utilities
  (`ThreeWayLineDiff.{GroupHunks,Split,CanSplit}`, `CharDiff.ChangedRegionsPaired`, `XenonMarkerParser.TryFindSpan`).
- **House style:** WPF built programmatically (no XAML bindings), non-modal windows `Owner = this`.
- **WPF can't run headless.** Gates per phase: the build above + `dotnet test LutheRunTests\LutheRunTests.csproj`
  (**currently 403/403** — expected to stay; no engine changes planned), plus a manual pass in the running app with a
  new case appended to `SlideCreater\Docs\reimport-manual-tests.md`. **Round-5 cases start at R45.**

---

## Background — what exists today (round 4 / W5.3)

The conflict-resolution surface for a CONFLICT (or GENERATED_UPDATED) element is:

1. **Three-pane row-triple viewer** (`LSBReImportDiffUI.ThreeWay.cs`): BASE | CURRENT | NEW, line-aligned by
   construction; hunk headers with `⎇ split before N` buttons (engine `ThreeWayLineDiff.CanSplit`/`Split`,
   reference-invariant); per-snapshot manual hunk list (`ElementUiState.ManualHunks`).
2. **Per-hunk decision cards** (`RebuildHunkCards` / `MakeThreeWayCard`): one card per effective hunk with an
   **"adopt NEW for this hunk" checkbox** — a binary NEW-vs-CURRENT choice, keyed by row span in
   `ElementUiState.HunkDecisions`.
3. **Mode derivation**: all-on → `AdoptNew`, mixed → `HandMerged`, none → `KeepCurrent` (`OnHunkToggled`). The whole-
   element decision bar buttons ([Adopt NEW] [Keep current] [Hand-merge…]) write the same state in bulk.
4. **Hand-merge editor** (`BuildHandMergePanel`): a plain unstyled `TextBox`, pre-filled by
   `ComposeHandMerged` — which walks the 2-way `Hunk`s and splices **CURRENT/NEW text only** (BASE is never an input),
   plus "Paste CURRENT" / "Paste NEW" buttons. The composed string becomes `ElementDiff.HandMergedText`.

## Problems (user feedback + analysis)

1. **Hunk selection feels disconnected.** The decision cards live *below* the panes as separate checkboxes; there is no
   visual link between a card and its hunk, and toggling one silently re-derives the whole-element mode (all/mixed/none),
   which is hard to predict. The user: "I don't like / it doesn't work how selecting individual hunks works."
2. **Only two of three versions are reachable.** A hunk can be adopted from NEW or kept at CURRENT — there is no way to
   take a hunk (or line) from **BASE**. Any conflict where the snapshot has the right text forces a hand edit.
3. **The merge product is invisible until Hand-merge mode, and then it's unstyled.** There is no live view of what the
   merged element will actually contain; `ComposeHandMerged`'s output only appears in a plain text box with paste
   buttons. No per-line provenance (which version each line came from), no marking of what is still unresolved, and no
   way to see dropped lines. The user: "I don't like … how we display/show the resulting merge product."
4. **Hand editing is clumsy.** A raw `TextBox` with paste buttons; edits are unstyled, lose all diff context, and the
   prefill ignores BASE entirely. The user: "the hand edit stuff isn't great either."
5. **Splitting requires hunting for numbered buttons** in each hunk header; there is no way to point at a specific line
   and split there.

## New requirements (user, 2026-11-25)

- **R5-1 — Right-click split.** Right-clicking a line inside a hunk opens a context menu that splits the hunk at that
  line ("split before / after this line"), using the same engine validity rules as today (`CanSplit`: both halves must
  keep ≥ 1 changed row). The existing header `⎇ split before N` buttons **stay alongside right-click** (Q5, decided).
  **After a split, the two sub-hunks partition exactly at that line** — e.g. splitting a hunk covering lines 5–8 before
  line 7 gives HUNK 1 = lines 5–6 and HUNK 2 = lines 7–8; no overlapping context windows (rev-2 feedback #2).
- **R5-2 — Per-hunk version pick.** For each hunk, choose which of the **three** versions (BASE / CURRENT / NEW) feeds
  that hunk into the merged product. Replaces the binary "adopt NEW" checkbox. Clicking the active segment clears the
  decision back to *unresolved*. Picks are keyed by row span (survive re-grouping); on a split, both sub-hunks inherit
  the parent's explicit pick (D3).
- **R5-3 — Live merge-product display.** A single-column view of the composed element text that updates live as picks /
  splits / edits change:
  - each line shows **which version it came from** (origin tag + edge color);
  - lines inside hunks with no pick yet are marked **unresolved** (red ⚡, showing the reference-side text);
  - lines absent in the picked version render struck-through as **dropped**;
  - the display is **editable**: clicking a line lets you edit it; edited lines get a new **user-modified** style and
    win over the hunk pick. This replaces the old hand-merge `TextBox` (confirmed). Edits are **multi-line** — Enter adds
    a new line within the edit instead of committing (rev-2 feedback #3). **Changing a hunk's version clears the edits
    inside that hunk** (they re-derive from the new pick); clearing a pick back to unresolved keeps them (Q6, decided).
  - The pane is **always visible, for every element class** — it always shows what applying will write into the project:
    UNCHANGED duplicates the element; ADDED shows NEW's content (struck-through when excluded); REMOVED shows the
    deleted text struck-through (amber when kept in the project); USER_EDITED / USER_OWNED show CURRENT's content with
    changed lines amber. Per-hunk picks and editing apply to CONFLICT / GENERATED_UPDATED only (rev-2 feedback #1).
- **R5-4 — Consistent line numbers.** Every line number shown anywhere — row gutters, hunk headers ("shown/changed"),
  split buttons, right-click menu items — is the same canonical aligned-row number, and stays correct when Context ±
  changes (rev-2 feedback #4). File-context lines carry no element line number.

## Design decisions (locked via user playthrough, 2026-11-26)

| # | Decision | Proposal |
|---|----------|----------|
| D1 | **Pick semantics.** A pick applies to the *whole* hunk: every changed row in it takes its line from the picked version. Line-level granularity comes from splitting (down to one changed line per hunk), not from per-line picks. | as mocked |
| D2 | **Dropped lines.** If the picked version has no line at a row (e.g. picking BASE for a user-added line), that line is *dropped* from the product — shown struck-through in the merge display, counted in the hunk header ("1 dropped"). Not treated as unresolved: it is the explicit consequence of the pick. | **confirmed** (Q3) |
| D3 | **Inheritance on split.** Splitting a hunk with an explicit pick gives both sub-hunks that same pick (so you can then flip one half to another version). A hunk at its classification default starts undecided after a split, as today. | confirmed via playthrough |
| D4 | **Defaults.** CONFLICT: every hunk starts *unresolved* (no implicit pick) — the user must decide each. GENERATED_UPDATED: every hunk defaults to NEW (implicit; shown decided in green). Matches today's classification defaults. | as mocked |
| D5 | **Decision bar.** [Adopt NEW] / [Keep current] become *bulk-pick* actions (set the pick on every effective hunk). "Hand-merge…" is removed — the merge display is always visible and editable, so there is no separate hand-merge mode. "Remove from project" (CONFLICT) stays as-is and still wins over content picks. | confirmed via playthrough |
| D6 | **Apply gating (Q4, decided).** "Apply selection…" with unresolved hunks shows a **warning dialog** listing the N unresolved lines and what will happen to each (the hunk's classification default), then applies if confirmed — nothing is silent. The decision label + merge header badge show the live unresolved count at all times. | **confirmed** (Q4) |
| D7 | **Materialization.** An element materializes as `ChunkDecision.HandMerged` + composed text whenever (a) any hunk pick differs from the classification default, or (b) any line was user-edited — even if all picks are NEW/CURRENT (the composition is the single source of truth). If every hunk resolves to NEW with no edits → `AdoptNew`; all CURRENT, no edits → `KeepCurrent` (simplest decision wins). | confirmed via playthrough |
| D8 | **Scope.** The **MERGE RESULT pane applies to every element class** (always visible; read-only preview for non-decidable ones, per R5-3). Per-hunk picks and line editing apply to CONFLICT / GENERATED_UPDATED only. Whole-element decisions on the other classes (ADDED exclude, REMOVED keep, USER_EDITED adopt-NEW) live-update the pane — **carried into the app** as mocked. | **confirmed** (Q7) |
| D9 | **Palette.** Merge-line origin colors: BASE = slate, CURRENT = amber, NEW = violet, user-modified = gold (✎), unresolved = red (⚡). Distinct from the diff palette by role; tunable via the existing "Colors…" picker in a later pass if wanted. | confirmed via playthrough (hues tunable later) |
| D10 | **Composition source.** The merge product is composed UI-side over the 3-way row model (`entry.ThreeWayLines`): walk rows in order; outside hunks → the (identical) line; inside a hunk → picked version's cell, or the user edit if present. Terminators are preserved from the chosen side's cells (the row model carries them), so `HandMergedText` stays byte-exact per the reconstruction invariant (engine spec §4.8). | as mocked |
| D11 | **Split partitioning.** After a split, consecutive hunk context windows are clamped to be disjoint: when two hunks' ±ctx windows would overlap (which happens exactly after a split), the shared boundary is placed at the midpoint of the overlap. Each sub-hunk therefore contains only its own changed rows plus whatever context fits on its outer side — splitting lines 5–8 before line 7 renders HUNK 1 = …–6, HUNK 2 = 7–…. The mockup implements this in `buildItems5`; WPF needs the equivalent window computation (Phase B). | as mocked rev 2 |
| D12 | **Multi-line hand edits.** A merge-line edit may span multiple lines: Enter inserts a new line within the edit (no commit-on-Enter); the stored text keeps its newlines and is composed verbatim into `HandMergedText`. "Revert this line" restores the single picked/unresolved line. WPF approach: per-line editable surface that accepts multi-line content (e.g. a `TextBox` with `AcceptsReturn`, or a per-paragraph styled editor) — decide during Phase D; the mockup defines behavior, not control. | confirmed via playthrough |
| D13 | **Canonical row numbering.** All line numbers in the UI use the aligned-row index + 1 (reference-invariant): gutters show it on every pane cell that has a line ("·" for gaps), hunk headers / split buttons / context menus already do. This replaces round-4's per-pane running counters, which shifted when Context ± changed how many file-context lines were visible — the root cause of feedback #4. **Note:** this also fixes a latent inconsistency in today's WPF gutters (same counter scheme); adopt it in Phase D. | as mocked rev 2 |
| D14 | **Edit invalidation on pick change.** Changing a hunk's version pick (per-hunk or bulk) clears every line edit inside that hunk — those lines re-derive from the new pick, keeping the pick the single source of truth for unedited rows. Clearing a pick back to *unresolved* keeps edits; splitting does not clear them (sub-hunks inherit the parent's pick). The mockup implements this in `setPick`/`bulkPick`. | **confirmed** (Q6) |

## User decisions (from playing the rev-2 mockups, 2026-11-26) — all questions closed

1. **Q1 — Layout.** **Variant A** (merge product as an independent full-height right-side pane with its own scroll,
   always showing the complete product document). Variant B remains available for comparison; a hybrid (A on wide
   windows) is still possible later if wanted.
2. **Q2 — Pick control placement.** **In the hunk header bar** (as mocked), next to the status pill.
3. **Q3 — Dropped lines.** **Struck-through ghost display is fine** (D2 confirmed): dropping is the explicit, visible
   consequence of the pick; no unresolved state for gaps.
4. **Q4 — Apply with unresolved conflicts.** **Warning dialog, then apply defaults**: "Apply selection…" lists the N
   unresolved lines and what will happen to each (classification default per hunk), then applies if confirmed (D6).
5. **Q5 — Header split buttons.** **Keep them alongside right-click** (as mocked); right-click is the precision path,
   header buttons stay as the quick path.
6. **Q6 — User edits vs picks.** **Changing a hunk's version pick clears the edits inside that hunk** (they re-derive
   from the new pick; D14). Clearing a pick back to unresolved keeps edits; explicit revert via right-click still works.
7. **Q7 — Scope (D8).** The MERGE RESULT pane appears for *all* element classes, and the per-class decision wiring
   (ADDED exclude / REMOVED keep / USER_EDITED adopt-NEW live-updating the pane) is **carried into the app**.

## Mockups (play these before any implementation)

Location: `reimport-diff-mockups\round5\` — open in a browser, no server needed.

- **`index.html`** — landing page with links to both variants and the "things to try" list.
- **`variant-a-4th-pane.html`** — Q1 option A (**chosen**): 3-pane viewer on the left, **MERGE RESULT** as an
  independent full-height right pane with its own scroll (drag handle to resize) — always showing the complete product
  document; pick control + status pill stay in the hunk headers.
- **`variant-b-bottom-panel.html`** — Q1 option B: the 3-pane viewer on top, a full-width resizable **MERGE RESULT**
  editor below (drag the handle).

Both variants share one core (`r5.js`) implementing R5-1…R5-4 exactly as specified above (rev 2: universal merge pane,
partitioned split windows, multi-line edits, canonical line numbers; plus D14 edit-invalidation on pick change), over the
round-4 row model and sample data — plus
one new fixture element, `#scope(sermon-notes)` (CONFLICT with **two separate hunks**: a title line where all three
versions differ, and a reference line only CURRENT has), to exercise independent per-hunk picks.

**Things to try in either variant:**

1. Select **sys:header** (conflict). The merge result starts fully red ⚡ (unresolved). Pick **NEW** on HUNK 1 → the
   date/time lines turn violet; the user-added CCLI line becomes struck-through *dropped* (not in NEW).
2. **Right-click the CCLI line** inside the hunk → "Split hunk before this line" → two hunks that **partition exactly at
   that line**: HUNK 1 contains only lines …–9, HUNK 2 only lines 10–… (no overlapping context). Pick **NEW** on the
   first, **CUR** on the second → date/time from the new run *and* the CCLI line kept. (The sub-hunks inherited NEW from
   the parent — flip one to see D3.)
3. Right-click a line where splitting is invalid (e.g. the first changed line of a 1-line hunk) → menu items disabled
   with an explanation tooltip.
4. **Click any merge-result line and type** → it turns gold ✎ (user-modified) and wins over the pick; press **Enter**
   mid-edit to make it multi-line (D12); right-click it → "Revert this line". Then change that hunk's version — your
   edit is cleared and re-derives from the new pick (D14).
5. Select **#scope(sermon-notes)**: two independent hunks — title from CUR, reference from NEW (watch the dropped ghost),
   or resolve each differently.
6. Select **#scope(upnext-hymn)** (updated): hunks pre-decided to NEW (green ✓); flip one hunk to BASE/CURRENT and watch
   the merge result update live; [Adopt NEW] / [Keep current] bulk-pick all hunks.
7. **Click through every other class** — the MERGE RESULT pane is always visible: #reading(Isaiah 53) (added, violet),
   #scope(Sermon) (removed, struck-through; try [Keep in project]), #texthymn(When I Survey) (edited; try [Adopt NEW] and
   watch your edit get dropped), #scope(amenity) (unchanged — duplicated).
8. Toggle **Reference** (BASE/CURRENT/NEW) — coloring changes, picks and the merge product do not (reference-invariant).
9. Change **Context ±** — splits invalidate as today (per-snapshot), picks survive (keyed by row span), and the split
   menu's line numbers stay correct at every level (D13).

## Implementation plan

All phases are UI-side over existing engine utilities; each phase ships with the standing-constraint gates re-run, a
manual pass in the running app, and its manual-test case(s) appended to `reimport-manual-tests.md` (R45+).

### Phase A — Decision state model (foundation)

- Replace `ElementUiState.HunkDecisions` (`Dictionary<string,bool>`) with **per-hunk version picks**:
  `ElementUiState.HunkPicks` — a `Dictionary<string, HunkPick>` where `HunkPick { Base, Current, New }` and the key stays
  the row span (`"{FirstRow}-{LastRow}"`, reference-invariant). Add `ElementUiState.HunkLineEdits`:
  `Dictionary<int, string>` (row index → user text) for merge-display edits.
- Keep `ManualHunks`/`ManualRef`/`ManualCtx` and the per-snapshot invalidation exactly as-is; extend `ApplySplit` to
  inherit an explicit parent pick into both sub-hunks (D3).
- Retire: `DecisionMode.HandMerged`, `_handMergePanel`/`_handMergeEditor`, `PrefillHandMerge`, `ComposeHandMerged`,
  the hunk-card strip (`RebuildHunkCards`/`MakeThreeWayCard`), and the all/mixed/none mode derivation in
  `OnHunkToggled`. (Keep `DecisionMode.Auto/AdoptNew/KeepCurrent` only as *derived* outcomes for materialization — see E.)
- New pure helper (UI-side, unit-testable): **`ComposeMergeProduct(entry, picks, edits)`** → the merged element text per
  D10 (walk `entry.ThreeWayLines`; outside hunks → identical line; inside → picked side's cell incl. terminator, or the
  edit). Plus a companion that returns the per-line provenance list used by the display (kind: ctx / from-base /
  from-current / from-new / user / unresolved / dropped + text) so the pane and the composer share one computation.

**Acceptance.** Unit tests for `ComposeMergeProduct` over the row model (all pick combinations, edits winning, dropped
lines, terminator preservation — reconstruction invariant). Build/tests green; window still opens with the old controls
temporarily intact (phases B–D swap them in).

### Phase B — Right-click split menu (R5-1)

- In `AppendRowTriple`, attach a right-click (`MouseRightButtonUp` / `ContextMenu`) handler to each row grid that finds
  the effective hunk containing the row and shows a WPF `ContextMenu` with **"Split hunk before line N"** /
  **"Split hunk after line N"**, enabled per `ThreeWayLineDiff.CanSplit` (both halves keep ≥ 1 changed row); disabled
  items carry an explanatory tooltip. Rows outside any hunk show one disabled item ("Not inside a change hunk").
- Keep the header `⎇ split before N` buttons unless Q5 says retire them.
- **Partitioned windows (D11):** after a split, clamp consecutive hunk context windows so they never overlap — place the
  shared boundary at the midpoint of any overlap, so each sub-hunk shows only its own changed rows plus whatever context
  fits on its outer side. The mockup's `buildItems5` is the reference implementation.

**Acceptance.** Right-clicking any line in a hunk offers both splits where valid; splitting re-renders with two sub-hunks
that **partition exactly at the split line** (no row shown under both), inherited picks (D3); invalid boundaries are
disabled with tooltips; header buttons still work identically.

### Phase C — Per-hunk pick controls in hunk headers (R5-2)

- In `AppendHunkHeaderRow`, add a **segmented BASE / CUR / NEW control** (three small toggle buttons, house style) plus a
  status pill: red "⚡ unresolved" when no effective pick, green "✓ from X" otherwise. Clicking the active segment clears
  the decision (D4 defaults apply).
- Wire picks through a single handler that writes the span-keyed pick into `ElementUiState.HunkPicks` and re-renders
  viewer + merge display in place (the existing `RerenderViewer` pattern). **D14:** setting a concrete version on a hunk
  also deletes every `HunkLineEdits` entry whose row falls inside that hunk's span (bulk picks do the same per hunk);
  clearing to unresolved and splitting leave edits alone.
- Decision bar (D5): [Adopt NEW] / [Keep current] become bulk-pick actions over all effective hunks; remove "Hand-merge…";
  keep the CONFLICT "Remove from project" checkbox with its existing precedence. Update `UpdateDecisionLabel` to report
  the live unresolved count ("⚡ N unresolved lines — pick a version per hunk, or edit the merge result directly").

**Acceptance.** Each hunk header shows its pick state; picking updates the pill and (Phase D) the merge display live;
clicking the active segment returns the hunk to unresolved; bulk buttons set every effective hunk; **changing a hunk's
version clears edits inside it, clearing keeps them (D14)**; picks survive context changes (span keys) and invalidate
with splits per snapshot as today.

### Phase D — Live merge-product display (R5-3, R5-4)

- New pane built from the shared provenance computation (Phase A): one line per aligned row, each rendered with its origin
  style (D9 palette: BASE slate / CURRENT amber / NEW violet edges + B/C/N gutter tags), unresolved lines red ⚡ showing
  reference-side text, dropped lines struck-through ghosts, user-edited lines gold ✎. Product line numbers in the gutter
  (dropped lines show "·").
- **Always visible for every element class** (R5-3/D8): CONFLICT / GENERATED_UPDATED get picks + editing; ADDED shows NEW's
  content (struck-through when excluded); REMOVED shows CURRENT's content struck-through (amber when kept); USER_EDITED /
  USER_OWNED show CURRENT with changed lines amber; UNCHANGED duplicates the element. Per-class decision buttons
  (ADDED exclude, REMOVED keep, USER_EDITED adopt-NEW) live-update the pane per D8 (confirmed).
- **Layout per Q1 — Variant A:** an independent full-height right-side pane next to the 3-pane viewer (its own
  `ScrollViewer`, drag handle to resize) — it always shows the *complete* product document, not just the rows visible in
  the folded source view. The bottom-panel variant stays available as a fallback if A proves cramped on narrow windows.
- **Editable lines (multi-line, D12):** each line is an editable text surface that preserves its styling while editing and
  commits to `HunkLineEdits[rowIndex]` on change (restyling in place — no caret-killing rebuild). Edits may span multiple
  lines: Enter inserts a new line within the edit instead of committing; stored text keeps its newlines. WPF approach:
  per-line `TextBox` with `AcceptsReturn` styled to look like the display row, or a `RichTextBox` with per-paragraph
  styles — decide during implementation; the mockup defines behavior, not control. Right-click menu on merge lines:
  "Revert this line" (clears the edit) + "Copy line text".
- **Canonical row numbering (D13):** source-pane gutters show the aligned-row index + 1 on every cell that has a line
  ("·" for gaps); file-context rows carry no element number. This replaces the current per-pane running counters, which
  shift when Context ± changes how many context lines are visible — and makes the split menu's "line N" always match what
  is on screen.
- Pane header badge: live unresolved count (red) / "✓ resolved" (green), plus the per-class outcome text ("will be
  added", "will be removed", …). It updates live while typing in an edit — patched in place from the same input handler,
  no rebuild (caret-safe); the element header status line does the same. Legend row with the origin swatches.

**Acceptance.** Every pick/split/edit change updates the display immediately; provenance colors match the picks;
unresolved hunks are visibly marked line-by-line and in the badge; editing a line restyles it gold without losing the
caret or the other lines' styling, **Enter adds a line within the edit**; reverting restores the picked text; dropped
lines are visible as ghosts; every element class shows its apply-result pane; gutter/menu/header numbers agree at every
context level.

### Phase E — Materialization + retirement of the old flow (D5/D7)

- `MaterializeDecisions`: for CONFLICT / GENERATED_UPDATED, derive the outcome from picks + edits:
  - any edit or non-default pick → `ChunkDecision.HandMerged` with `HandMergedText = ComposeMergeProduct(…)`;
  - all hunks NEW (no edits) → `AdoptNew`; all CURRENT (no edits) → `KeepCurrent`;
  - CONFLICT + "Remove from project" still wins (`Delete`).
- Remove the retired controls/state from Phase A once B–D are in (hunk cards, hand-merge panel, mode derivation); update
  the classification notes and any help strings that mention "adopt NEW for this hunk".
- Apply gating per D6 (Q4): with unresolved hunks, show a warning dialog listing each unresolved line and what will be
  applied to it (the hunk's classification default), then apply on confirm.

**Acceptance.** Applying a mixed-pick element writes exactly the composed text into the project (byte-exact vs the merge
display, terminators included); all-NEW elements apply as plain `AdoptNew`; unresolved-hunk behavior matches Q4; no
references to the retired controls remain (grep clean).

## Suggested order

1. **Phase A** — pure state + composition first: it is unit-testable headlessly and de-risks everything else.
2. **Phase B** — right-click split: small, self-contained, reuses `ApplySplit`.
3. **Phase C** — pick controls: needs A's state; no display dependency yet (pills only).
4. **Phase D** — the merge display: the biggest piece; consumes A's provenance + B/C's interactions.
5. **Phase E** — materialization and cleanup once the display is stable, so Apply can be verified end-to-end against it.

Manual-test cases (in implementation order): **R45 = Phase A composition (via apply results)**, **R46 = Phase B right-click
split**, **R47 = Phase C picks + bulk actions**, **R48 = Phase D live merge display + editing**, **R49 = Phase E
materialization/apply** — exact numbering follows the final phase order.

## Round 6 spec changes (noted at round-6 commit, 2026-11-27)

Two W5.3-era behaviors were changed by round 6 (`diff-conflict.ui.fix-plan.md`); both are UI-only and leave the engine
untouched:

- **F3 — default reference side is CURRENT (was BASE).** The window now opens with `_referenceSide =
  ReferenceSide.Current`: the project's own text starts as the REF badge, and pane coloring / merge-pane provenance
  derive from it. Everything else derives from this one initializer (combo restore, coloring); `LocateFileContext`
  priority and hunk grouping are untouched. Manual case **R51**.
- **F4 — per-element selections persist across element switches (was discard-on-leave).** W5.3's "leaving an element
  discards its user-driven split state and per-hunk picks" is superseded: selections are persistent per window session,
  keyed by element (`_uiState[entry]`), so a user can work through many elements and then [Apply selection…] once —
  which `MaterializeDecisions` already supports (it iterates all entries). Re-entry restores everything from state;
  reference/context changes still invalidate the *current* entry's splits as before. A ghost "↺ Reset" button on the
  decision bar (visible only while the element is dirty) clears one element back to fresh defaults. Round-5 decisions
  D4/D6/D7 are unaffected — only the persistence scope changed. Manual case **R54**.
