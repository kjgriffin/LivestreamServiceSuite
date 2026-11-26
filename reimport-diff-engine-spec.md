# Re-Import 3-Way Diff — Engine Specification (Round 4)

Companion to `reimport-diff-ui-proposals.md` (Round 3, window layout — settled) and
`feature-implementation-plan.md` (§D5 line-diff work item W3.2). This document determines
**what the diff/hunk engine must change** to support a kdiff3/Bitbucket-quality three-way
diff display, and what stays as-is.

## 1. What exists today

| Piece | Location | Role |
|---|---|---|
| `LineDiff` | `LutheRun\ReImport\LineDiff.cs` | LCS DP over **lines**, 2-way (OURS vs NEW), git-style context hunks (`DefaultContext = 3`), byte-exact `CurrentText`/`NewText` slices, `MaxDpCells = 4M` degraded cap, deterministic "old side first" tie-break |
| `CharDiff` | `LutheRun\ReImport\CharDiff.cs` | LCS DP over **characters** within one changed line pair, paired ranges (`ChangedRegionsPaired`), `MaxMergeGap = 3`, same tie-break — already kdiff3/Bitbucket-quality intra-line diffing |
| `LineDiff.MapLines` | `LineDiff.cs` | Monotonic line correspondence for scroll sync (clamped) |
| `ThreeWayChunkDiffer` | `ThreeWayChunkDiffer.cs` | 7-way chunk classification over (BASE, OURS, NEW); **hunks computed 2-way only**: `LineDiff.Diff(hasOurs ? oo : "", to)` — BASE is used for classification, never line-diffed |
| `ElementDiff` / `Hunk` | `ReImportDiffReport.cs` | DTOs the UI binds to; `Hunk` carries the byte-exact slices the hand-merge prefill walks |
| UI pane rendering | `LSBReImportDiffUI.xaml.cs` `MergedAgainstReference` | Each of the 3 panes is an **independent 2-way line diff** against the selected reference pane; Modified lines get `CharDiff` accents; windowing = span or change-run window with non-clickable "… N lines hidden" marker rows; element span tinted **amber** (`ChunkSpanBrush`) |

### The gap

1. **No three-way row alignment.** The same logical change is computed three times (once per
   pane) as three separate 2-way diffs. A conflict — the one case the window exists for — is not
   localized into a single row across the three panes; each pane shows its own edit script.
2. **BASE is never line-diffed.** Classification knows `bo`/`oo`/`to` as byte strings, but the
   hunk list is OURS→NEW only. A "both sides changed the same line differently" line is visible
   only by comparing three independently-computed panes.
3. **Display mechanics predate the requirements.** No clickable "+N" context expanders (today:
   non-clickable marker rows + toolbar `-10`/`+10` context stepping); the element-source vs.
   context distinction is made by **color** (amber tint + amber edge) instead of a neutral
   separator; the Modified color is amber, not the requested purple/blue.

### Determination (answer to "line-level or finer?")

**Line-level three-way alignment as the hunk model, with character-level diffing inside changed
line pairs** — exactly the industry-standard combination kdiff3 and Bitbucket use:

- kdiff3: three columns aligned row-by-row (line granularity), changed lines tinted, intra-line
  highlight of the changed characters, collapsed-context bars.
- Bitbucket: side-by-side line diff, red/green for removed/added, orange/purple for modified with
  word/character-level highlight, "+N" collapsed context rows.

Both are *line* diffing with *intra-line* character highlighting — neither does word- or
token-level line alignment. Our `LineDiff` + `CharDiff` pair already implements the two
primitives (both pure, capped, deterministic); the missing piece is a **three-way row model**
that aligns BASE / CURRENT / NEW together, and hunk/windowing derived from it. No new algorithm
family, no new dependencies.

## 2. Requirements (user-specified, Round 4)

1. kdiff3/Bitbucket-quality 3-way viewer: localized hunks, per-line alignment of BASE/CURRENT/NEW,
   intra-line change highlighting on modified lines.
2. Color semantics: **red = deleted, green = added, purple/blue = modified** (character accent
   inside modified lines).
3. **"+N" expanders** in the line-number gutter that reveal hidden context on click.
4. Element-source code vs. surrounding context distinguished by a **grey horizontal separator
   line, not color**.
5. House rules unchanged: engine pure (no I/O), no new NuGet dependencies, deterministic, WPF
   house style, `dotnet build` 0 errors / 339-warning baseline, tests green.

## 3. New engine piece: `ThreeWayLineDiff`

New file `LutheRun\ReImport\ThreeWayLineDiff.cs`, pure, deterministic, no dependencies.

### 3.1 Row model

```csharp
public enum ThreeWayStatus
{
    Equal,            // all three texts present and identical
    ModifiedCurrent,  // Current differs from Base; New == Base
    ModifiedNew,      // New differs from Base; Current == Base
    ModifiedBoth,     // both sides differ from Base, but Current's line == New's line (same edit)
    Conflict,         // both sides touched the region and the results diverge (a cell may be null)
    AddedCurrent,     // line present only in Current
    AddedNew,         // line present only in New
    AddedBoth,        // both sides added the identical line at the same position
    RemovedCurrent,   // Base line kept by New, deleted by Current
    RemovedNew,       // Base line kept by Current, deleted by New
    RemovedBoth,      // Base line deleted by both sides
}

public sealed class ThreeWayLineRow
{
    public string Base;     // null = absent in BASE
    public string Current;  // null = absent in CURRENT
    public string New;      // null = absent in NEW
    public ThreeWayStatus Status;
}
```

Notes:

- **Absence is `null`, not an empty line.** `LineDiff.SplitLines` treats `null`/`""` as one empty
  line (needed for byte-exact 2-way hunk slices); the three-way model treats `null`/`""` as
  **zero lines** — element absence (ADDED/REMOVED) is a real state and must not produce phantom
  empty-line rows. This is the one deliberate semantic break from `LineDiff.SplitLines`,
  documented here.
- **Intra-line character ranges are computed on demand** by the caller with the existing
  `CharDiff.ChangedRegionsPaired(refLine, paneLine)` (pure, capped). The engine does not
  pre-attach ranges: attaching all three pairings per row would triple memory for large elements,
  and kdiff3/Bitbucket both compute the highlight per displayed row. The row model supplies the
  paired lines; `CharDiff` supplies the ranges. No `CharDiff` changes.
- **Determinism:** the same DP and "old side skipped first" tie-break that `LineDiff`, `CharDiff`
  and `ChunkAligner` already share. Equal inputs → `Equal` rows only. Line-ending-only rewrites
  diff as equal (terminator-insensitive comparison, as `LineDiff`).

### 3.2 Algorithm

Let `B`, `C`, `N` be the line arrays (terminator-insensitive) and `n = B.Count`.

1. `opsC = LCS-ops(B, C)` and `opsN = LCS-ops(B, N)` — the existing `LineDiff` edit scripts
   (EQUAL / DELETE / INSERT), computed with the existing DP and tie-break. **Key invariant:** every
   base line appears exactly once in each script, as EQUAL or DELETE, in base order 1..n. Both
   scripts are therefore walks over the *same* base index sequence; only the INSERT blocks between
   base lines differ.
2. Group each script into **base events**: for base line `b`, one of
   - `kept` (EQUAL),
   - `changed`, replaced by the adjacent INSERT run — an INSERT run attaches to the **immediately
     preceding** DELETE if one exists (the deterministic "old first" tie-break emits D-then-I for a
     replacement), else the INSERT run is a **pure insertion** at that position;
   - `deleted` (DELETE with no attached INSERT run).
   plus a leading INSERT run (before base line 1) and a trailing one (after base line n).
3. Zip-walk the two event lists over base lines 1..n and emit rows (the **decision table**):

   | Current event | New event | Row(s) emitted |
   |---|---|---|
   | kept | kept | `(b, b, b)` `Equal` |
   | kept | changed→[x…] | `(b, b, x1)` `ModifiedNew`; each extra `xi` → `(–, –, xi)` `AddedNew` |
   | changed→[x…] | kept | `(b, x1, b)` `ModifiedCurrent`; extras → `(–, xi, –)` `AddedCurrent` |
   | changed→[x…] | changed→[y…] | if sequences identical: `(b, xi, yi)` `ModifiedBoth` per line; else `(b, xi, yi)` `Conflict` per position (missing side `null`) |
   | kept | deleted | `(b, b, –)` `RemovedNew` |
   | deleted | kept | `(b, –, b)` `RemovedCurrent` |
   | deleted | deleted | `(b, –, –)` `RemovedBoth` |
   | deleted | changed→[x…] | `(b, –, x1)` `Conflict`; extras → `(–, –, xi)` `AddedNew` |
   | changed→[x…] | deleted | `(b, x1, –)` `Conflict`; extras → `(–, xi, –)` `AddedCurrent` |

   Pure INSERT runs at the same position (leading, between base lines, trailing):
   - Current only → `(–, x, –)` `AddedCurrent` per line
   - New only → `(–, –, x)` `AddedNew` per line
   - both, identical sequences → `(–, x, x)` `AddedBoth` per line
   - both, differing → `(–, xi, yi)` `Conflict` per position (missing side `null`)

   The `Conflict` status therefore covers "both changed differently", "one deleted, the other
   changed", and "both inserted different lines at the same position" — every row where both
   sides touched the region and the results diverge. `ModifiedBoth` (both made the *same* change)
   is deliberately **not** a conflict: the chunk classifier already treats `O == T ≠ B` as
   `GENERATED_UPDATED`, and the row model agrees.

### 3.3 Hunk grouping

```csharp
public sealed class ThreeWayHunk
{
    public int FirstRow; // 0-based index into the row list
    public int LastRow;  // inclusive
    public bool HasConflict; // any row in the hunk with Status == Conflict
}

public static List<ThreeWayHunk> GroupHunks(List<ThreeWayLineRow> rows, int contextLines = 3);
```

Same rule as `LineDiff.BuildHunks`: every maximal run of non-`Equal` rows is a change run, padded
with `contextLines` rows on each side (clamped at the row edges); runs closer than `2·context`
merge into one hunk, distant runs stay separate. The hunk list drives the display contract:

- rows inside any hunk → shown (change + context),
- maximal runs of rows outside all hunks → **collapsed stretches** with a hidden-line count —
  the data behind each clickable **"+N" expander**.

### 3.4 User-driven hunk splitting (Round 4.1)

Requirement (user, verbatim): *"We need the ability to handle multiple hunks per diff
element, and the ability to make user defined hunks/further split hunks into smaller ones
for more granular change control."*

Multiple hunks per element already fall out of §3.3 (distant change runs stay separate
hunks). The new capability is **user splitting**: the display may split any hunk into two
independent sub-hunks, repeatedly, down to one changed line per hunk — so "adopt NEW" can
be decided per changed line. The engine supplies the pure validation/trimming primitives:

```csharp
public static bool CanSplit(List<ThreeWayLineRow> rows, ThreeWayHunk hunk, int splitRow);
public static (ThreeWayHunk Left, ThreeWayHunk Right) Split(List<ThreeWayLineRow> rows, ThreeWayHunk hunk, int splitRow);
```

Rules (verified in the Round 4.1 mockup before being locked here):

- `splitRow` is a **0-based row index**; the candidate range is
  `hunk.FirstRow < splitRow <= hunk.LastRow`. In the 1-based UI wording: a
  **"split before N"** button with `N = splitRow + 1`.
- A split is **valid** iff both `[FirstRow, splitRow)` and `[splitRow, LastRow]` contain
  at least one non-`Equal` (changed) row — `CanSplit` is true only then. The UI offers a
  button per valid boundary, so `Split`'s throw path is a guard, not an expected path.
- `Split` **trims each side to its own changed span**:
  `Left = [FirstRow, last changed row in [FirstRow, splitRow))`,
  `Right = [first changed row in [splitRow, LastRow], LastRow]`. The unchanged rows
  between the two trimmed spans leave the hunk and render as the display's `+N` gap.
- Splitting is **progressive**: a sub-hunk is split again with the same rule, down to one
  changed line per hunk (per-line decision granularity).
- **Changedness is reference-invariant:** a row is changed relative to *any* of
  BASE/CURRENT/NEW iff it is non-`Equal` (a row is `Equal` only when all three cells are
  present and identical; otherwise, for whichever cell is the reference, at least one other
  pane differs from it). The engine therefore needs **no reference parameter**; the
  display's reference selector changes coloring only, never the hunk list.
- Errors: `ArgumentOutOfRangeException` for `splitRow` outside `(FirstRow, LastRow]` or an
  invalid split (no changed row on one side); `ArgumentNullException` for nulls — house
  style, consistent with `GroupHunks` throwing on `contextLines < 0`.
- **Split state is a per-element snapshot in the display** (engine stays stateless):
  manual splits + per-hunk decisions are stored per element and **auto-invalidate** on
  element switch or on a (reference, context) change — the display falls back to
  `GroupHunks` defaults. A "reset splits" action restores the defaults and clears the
  decisions.

**Per-(sub-)hunk decision model** (display contract; details in §3.6): decision cards are
per (sub-)hunk, not per element — after a split each sub-hunk carries its own "adopt NEW"
checkbox, so a user can adopt some changed lines of a CONFLICT element and not others.
Stable hunk key for persistence across re-renders:
`elementId + ":" + FirstRow + "-" + LastRow` (a split changes the span, so each sub-hunk
gets a fresh key and a fresh decision). Defaults: `GENERATED_UPDATED` hunks start
**checked** (adopt NEW), `CONFLICT` hunks **unchecked**. `USER_EDITED` / `ADDED` /
`REMOVED` elements keep the element-level action buttons only (no cards).

### 3.5 API surface and wiring

```csharp
public static class ThreeWayLineDiff
{
    public const int DefaultContext = 3;
    public static List<ThreeWayLineRow> Diff(string baseText, string currentText, string newText);
    public static List<ThreeWayHunk> GroupHunks(List<ThreeWayLineRow> rows, int contextLines = DefaultContext);
    public static bool CanSplit(List<ThreeWayLineRow> rows, ThreeWayHunk hunk, int splitRow);
    public static (ThreeWayHunk Left, ThreeWayHunk Right) Split(List<ThreeWayLineRow> rows, ThreeWayHunk hunk, int splitRow);
}
```

- `ReImportDiffReport.ElementDiff` gains (additive, null-tolerant):
  ```csharp
  public List<ThreeWayLineRow> ThreeWayLines { get; set; }
  public List<ThreeWayHunk> ThreeWayHunks { get; set; }
  ```
- `ThreeWayChunkDiffer` fills them for **every** pair/added/removed entry (`bo`, `oo ?? ""`, `to`),
  not only CONFLICT/GENERATED_UPDATED — the display needs USER_EDITED/REMOVED rows too.
  USER_OWNED entries: `Diff("", oo, "")` → all `AddedCurrent`.
- **Unchanged, deliberately:**
  - `LineDiff.Diff(oo, to)` → `ElementDiff.Hunks` (the 2-way OURS→NEW contract). The W4.1
    hand-merge prefill (`ComposeHandMerged`, ui-improvement 2a) and the per-hunk decision cards
    walk `Hunk.CurrentText` / `Hunk.NewText` / `CurrentStartLine` / `CurrentLineCount`; that
    contract is load-bearing and stays byte-exact.
  - `CharDiff` (on-demand intra-line ranges), `LineDiff.MapLines` (scroll sync — see below),
    classification rules, `DefaultDecision`, reasons, options delta.
- **Scroll sync upgrade (display-side):** the row model gives *exact* per-pane line numbers
  (count a pane's non-null cells up to each row), replacing `MapLines`' clamped proportional
  mapping for three-way panes. `MapLines` stays (still used where only two texts exist).
- **Caps:** each LCS pair honors the existing `MaxDpCells` (4M) grid cap. Degradation: the
  capped pair falls back to positional alignment (line i ↔ line i); statuses then derive from
  plain text equality (`Equal` / `Modified*` / `Conflict`), insertions are `Added*` at position.
  Display never blocks or crashes — same contract as `LineDiff`'s whole-body-hunk degradation.

### 3.6 Display contract the model enables (what the UI consumes)

- **Per-pane vs. reference coloring** becomes a pure function of one row and the reference
  ordinal — no per-pane `LineDiff` runs in the UI, and `MergedAgainstReference` retires:
  for pane P against reference R in the same row:
  - P non-null, R non-null: equal → context; differ → **Modified (purple/blue) + `CharDiff` accent**;
  - P non-null, R null → **Added (green)**;
  - P null, R non-null → **Deleted (red)** (ghosted reference text, "−" gutter);
  - both null → blank row.
  Default reference = BASE (kdiff3 convention); the existing reference selector (ui-improvement
  2b) just picks R from {BASE, CURRENT, NEW}.
- **"+N" expanders:** collapsed stretches from §3.3 render as grey marker rows carrying the hidden
  count; clicking one expands just that stretch; a Context selector (±3/±5/±10/all) re-runs
  `GroupHunks` with the chosen window. Replaces the non-clickable `PaneRow { Line = -1 }`
  markers and the `-10`/`+10` toolbar stepping.
- **Grey separator:** in whole-file scope the element span (the chunk's marker range) marks a
  contiguous row range per pane; the UI draws a neutral grey horizontal rule at each span
  boundary and may collapse out-of-span context. **No tint** — the amber `ChunkSpanBrush`
  marking is retired (the "Colors…" picker loses the span color; its 5 diff colors stay).
- **Decision cards are per (sub-)hunk**, not per element (§3.4): CONFLICT and
  GENERATED_UPDATED elements get one card per hunk, each with its own "adopt NEW for this
  hunk" checkbox — after a split each sub-hunk is independent, so a user can adopt some
  changed lines and not others. Checkbox state persists per hunk key
  (`elementId + ":" + FirstRow + "-" + LastRow`); defaults GENERATED_UPDATED **checked**,
  CONFLICT **unchecked**; "reset splits" restores default hunks and clears the decisions;
  element switch or (reference, context) change invalidates the manual split state.
- **Split affordance:** each hunk header bar offers a "split before N" button per valid
  boundary (`CanSplit` true, N = splitRow + 1) plus a "reset splits" button while a manual
  split is active. Splitting re-renders the two trimmed sub-hunks; each renders its **own**
  context window `[max(0, s−ctx), min(n−1, e+ctx)]` — windows of adjacent sub-hunks may
  overlap (a hunk always shows its changed lines), while a true gap between consecutive
  windows collapses to the `+N` expander.
- **Apply semantics (W5.3):** the element-level "Adopt NEW" / "Keep current" buttons apply
  the per-(sub-)hunk decisions — each adopted sub-hunk contributes its NEW-side lines to the
  result, each unadopted one keeps its CURRENT-side lines. The hand-merge prefill
  (`ComposeHandMerged`) keeps walking the 2-way `Hunk` slices as before — the split is a
  display/decision refinement, not a change to the splice contract.

## 4. Tests (`LutheRunTests\ReImport\ThreeWayLineDiffTests.cs`)

Mirrors `LineDiffTests` structure (naming: `<Input>_<Expectation>`):

1. Equal texts → all `Equal` rows, zero hunks; `null`/`null`/`null` and `""` variants → no rows.
2. Line-ending-only rewrite (CRLF↔LF) on any side → `Equal` rows (terminator-insensitive).
3. One status per test, minimal inputs — all 11 `ThreeWayStatus` values, asserting the exact row
   triple (which cells are null) and the status.
4. `ModifiedBoth`: both sides apply the identical edit → `ModifiedBoth`, not `Conflict`.
5. Conflict variants: both changed differently; one deleted + other changed (both orders);
   both inserted different lines at the same position; both inserted identical lines
   (`AddedBoth`).
6. Hunk grouping: two changes closer than `2·context` merge; distant changes separate; context
   padding clamps at the row edges; `contextLines < 0` throws `ArgumentOutOfRangeException`.
7. Degradation: inputs past `MaxDpCells` (e.g. 2500 × 2500 lines) return positional-alignment
   rows without throwing.
8. Reconstruction invariant (property-style, a handful of fixtures): concatenating each pane's
   non-null row cells in row order reproduces that pane's input text (modulo terminators) — for
   all three panes, across fixtures 1–4 of the existing `ReImport` suite if convenient.
9. `ThreeWayChunkDiffer` wiring: each classification produces the expected row statuses
   (UPDATED → `ModifiedNew` rows; USER_EDITED → `ModifiedCurrent`; CONFLICT → ≥1 `Conflict`;
   ADDED → all `AddedNew`; REMOVED unedited → `RemovedNew`; REMOVED user-edited → `Conflict`).
10. Splitting (§3.4): `CanSplit` true exactly for boundaries where both halves keep ≥ 1
    changed row; `Split` trims each side to its own changed span (middle unchanged rows
    dropped from both); progressive split (sub-hunk split again) reaches one changed row per
    hunk; `HasConflict` is correct per sub-hunk; `splitRow` outside `(FirstRow, LastRow]` or
    an invalid split throws `ArgumentOutOfRangeException`; nulls throw `ArgumentNullException`.

## 5. Phasing and gates

| Work item | Scope | Gate |
|---|---|---|
| **W5.1** | `ThreeWayLineDiff` (rows + decision table + caps + split API §3.4) + tests §1–§5, §7, §10 | `dotnet test LutheRunTests --no-build` green |
| **W5.2** | `GroupHunks` + `ElementDiff.ThreeWayLines/ThreeWayHunks` + differ wiring + tests §6, §8, §9 | build 0 errors / 339 warnings; tests green |
| **W5.3** | UI rework per §3.6 in the **chosen** prototype style (Round 4 Style B mockup): row-triple rendering, purple/blue Modified palette, "+N" expanders, grey separator, hunk headers with split-before-N / reset-splits buttons, per-(sub-)hunk decision cards, retirement of `MergedAgainstReference` + amber span tint + R3-1 markers | build/tests green; manual cases below |
| **W5.4** | Manual test cases appended to `SlideCreater\Docs\reimport-manual-tests.md` (see §6) + final gate run | as above |

No engine work is blocked on UI choice: W5.1/W5.2 are display-agnostic. W5.3 implements
whichever of the Round 4 prototypes (`reimport-diff-mockups\round4\`) the user selects.

## 6. Manual test cases to append (W5.4)

- Updated element: NEW pane shows the modified lines purple (or blue) with only the changed
  characters accented; BASE and CURRENT panes plain at those rows.
- Edited element: CURRENT pane purple on the user's line; NEW pane plain.
- Conflict element: both panes purple on the divergent lines; the deleted-vs-modified line
  shows red ("−") on the deleting pane and purple on the other.
- Both-sides-inserted-different-lines: both panes show their own inserted line (conflict row),
  base pane blank.
- Context: default ±3 hides distant context behind grey "+N" rows; clicking a "+N" row reveals
  exactly that stretch; Context ±10 widens the window; Expand all shows the whole file.
- Multiple hunks: an element with ≥ 2 distant change regions renders independent hunk headers,
  each with its own context window and (for CONFLICT/GENERATED_UPDATED) its own decision card.
- Split a hunk: conflict element hunk "lines 7–8, 10" → header offers split-before 8, 9, 10
  (no button for 7 — the left half would be empty); "split before 10" → HUNK 1 (7–8) + HUNK 2
  (10), each with its own card; check HUNK 1's card only → only the date/time lines are adopted
  while the CCLI addition is kept current.
- Progressive split: HUNK 1 (7–8) → "split before 8" → three single-line hunks (7 / 8 / 10);
  every hunk shows its own changed line with its own context window; no line renders twice.
- Split invalidation/reset: switch element and back → splits gone (default hunking restored);
  change reference or context while a split is active → split discarded, hunks re-grouped;
  "reset splits" restores the default hunk and clears the card decisions.
- Whole-file scope: grey horizontal rules at the element span boundary, no amber tint anywhere;
  out-of-span context collapsed; in-span rows never collapsed.
- Colors… picker: Modified swatch accepts `#RRGGBB`; purple and blue both render distinctly
  from the green added / red deleted tints.
- Hand-merge prefill (CONFLICT): unchanged from W3.x — hunk cards still splice
  `Hunk.CurrentText`/`NewText` correctly (regression).

## 7. Open questions for the user (resolved by picking a prototype)

1. Three-pane (kdiff3) vs. two-pane side-by-side (Bitbucket) as the primary view — both are in
   the Round 4 mockups; the row model serves either.
2. Default Modified hue: purple (default) vs. blue — toggle in both mockups.
3. Whole-file scope on or off by default (element scope is the safer default — the window is
   per-element today).
