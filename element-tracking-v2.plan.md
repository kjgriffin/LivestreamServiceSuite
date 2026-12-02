# Element Tracking v2 — Out-of-Band Per-Element Provenance (No In-Source Markers)

Date: 2026-12-01 · Status: **DECIDED** — all open questions confirmed with the owner (Q1–Q5, see Decisions table); ready for Phase A. No implementation started.
Companion to `feature-implementation-plan.md` (§D1/§6.1 superseded by this plan), `reimport-multifile.plan.md` (aux-file entries unified into the tracking index), and `reimport-diff-engine-spec.md` / `diff-conflict.ui.plan.md` (hunk machinery unchanged).

## The problem (owner observation)

> "Currently we're doing that with in-source comments identifying element start/end boundaries. This was acceptable as a first pass, to get something working, but I don't think we can ship like this. End users are likely to accidentally delete these lines, and will be confused by them. They also just clutter the source code without adding much value to operators."

The `/// @lsb-import v1` marker pairs (`XenonMarkerWriter`, emitted by
`XenonGenerator.CompileToXenon` when `options.EmitProvenance` is on — default true,
`LutheRun\Generators\XenonGenerator.cs:213-229`) are the current source of truth for chunk
boundaries in the live text. They must be replaced by **hidden project metadata** that stores,
per element, its identity/generator information and the file + line range it generated — with a
strategy that survives user edits to the source files.

**Key fact (owner-confirmed):** re-import v1 was never released. There are no shipped projects in
the wild carrying markers or formatVersion-1 snapshots. **No backward compatibility or migration
tooling is required** — marker support is dropped outright, and any dev/test project with a v1
snapshot simply gets a fresh (destructive) import to start clean.

## Goal

Track per-element generated code entirely out-of-band:

- G1. Generated source files contain **no tracking lines of any kind** — byte-identical to the
  legacy `EmitProvenance=false` output (the existing golden tests become the default contract).
- G2. Every functional property the markers provided is preserved (inventory in §Current state):
  per-element CURRENT-side location, user-owned region detection, byte-exact merge / idempotence
  (G6), NEW-side element extraction, snapshot index building, UI span location.
- G3. Tracking survives arbitrary user edits: insertions, deletions, in-place edits, and even
  cut-and-paste moves of whole elements — with safe degradation (never auto-adopt over text the
  tracker cannot account for).
- G4. The tracking index is **unified across all generated files**: main-target elements + system
  regions are per-line units; aux files (panel definitions) are whole-file tracked units in the
  same index — no separate "aux pass" in the engine. User edits inside an aux file resolve to
  line-level hunks via the existing `ThreeWayLineDiff`/`GroupHunks` machinery (changes far apart
  become separate hunks automatically).

## What this is NOT

- No per-element structure *inside* aux files: their content is either a single static embedded
  blob (`LutheRun\PrefabBlobs\AllSubPanels.txt`, via `ExternalPrefabGenerator.PrepareBlob`,
  `Serviceifier.AddExtraElements` at `LutheRun\Serviceifier.cs:264-290`) or externally web-fetched
  text (`XenonGenerator.GetExtraSourceFilesAsync`, `XenonGenerator.cs:150-197`). There is no
  element-wise content we generate to attribute — the aux file itself is the unit.
- No migration of v1 projects (never released — see above).
- No changes to panel generation, online fetching, or `MultiCompile`.
- No multi-generation history (plan §10 decision 1 stands: the snapshot is overwritten each merge).

## Current state — what the markers do today (functional inventory)

| # | Function | Where | v2 replacement |
|---|----------|-------|----------------|
| F1 | Per-element boundaries in live text: split user-edited file into marked chunks + unmarked spans; find each element's CURRENT copy by marker id | `XenonMarkerParser.Parse` → `ThreeWayChunkDiffer.cs:119`, `TryGetOurs` (`:848-863`) | Re-anchor engine (§D3): BASE↔CURRENT line alignment maps each unit's stored BASE range to its current region |
| F2 | User-owned regions (unmarked text) preserved verbatim through merges | parser unmarked spans → `MergeRunner.cs:192-238` slot splicing | Pure-insertion runs + the complement of tracked ranges in BASE (§D3) |
| F3 | Cross-run identity (id/fingerprint carried in markers, joined to snapshot) | marker `src` attr; `ChunkAligner`, `PostMergeSnapshot.ResolveStoredMarkup` | Unchanged — identity already lives in the index; markers were only a copy |
| F4 | Byte-exact merge / idempotence: kept bodies emitted as verbatim spans (incl. markers); all-defaults merge of unchanged project = identity | `MergeRunner.Emit/ReWrap` (`:417-520`) | Verbatim slices from CURRENT via the alignment mapping; no re-wrapping at all (§D5) |
| F5 | NEW-side element extraction + warning-free marker-parse gate | `PipelineRunner.cs:168-182, 209-211` (parse marked new text), `ParseChunks` (`:508-516`) for BASE side | Emission chunk list exposed by the generator (§D2) — no text parsing anywhere |
| F6 | Snapshot index building from marked text (fresh import + post-merge rewrite) | `ImportSnapshotBuilder.cs:84`, `PostMergeSnapshot.cs:153-181` | Index built directly from emission chunks / merge construction with exact line geometry (§D2) |
| F7 | UI span location: jump-to-position, whole-file span tinting | `XenonMarkerParser.TryFindSpan` → `LSBReImportDiffUI.ThreeWay.cs:579-624` | Per-side line ranges carried on the report entries (§D4/§D7) — exact, no text scanning |

**Why plain stored line numbers were rejected originally (and why v2 is different).**
`feature-implementation-plan.md` §D1 dismissed out-of-band line maps because "line numbers in the
snapshot rot the moment the user edits." That objection applies to storing *current-file* line
numbers. v2 stores ranges **only against the BASE file** — which we store verbatim and never edit,
so the stored geometry can never rot. Current positions are always *derived fresh* by aligning
BASE↔CURRENT at re-import time; the alignment absorbs every user edit (insertions shift lines,
deletions drop them, moves are caught by the relocation fallback).

## Decisions (confirmed with the owner, 2026-12-01)

| # | Question | Decision |
|---|----------|----------|
| Q1 | Where does the tracking metadata live? | **Extend the existing hidden snapshot** (`xtra/lsbimport.json` in the project zip). Since v1 was never released, the schema is redesigned cleanly as **formatVersion 2** with a unified `trackedUnits[]` array — no additive-compat shims. |
| Q2 | Strategy for handling user edits? | **Alignment-based re-anchoring + relocation fallback**: line-align BASE↔CURRENT and map each unit's stored BASE range to its current region; pure insertion runs become user-owned regions; a unit that appears deleted gets a content-anchor search elsewhere in the file before being classified REMOVED (handles cut-and-paste moves), flagged `relocated`. |
| Q3 | Legacy projects with markers? | **Drop support entirely.** v1 was never released — no migration, no dual-mode. Dev/test projects with v1 snapshots are re-imported fresh. `XenonMarkerWriter`/`XenonMarkerParser` and all marker tests are deleted. |
| Q4 | Fate of `EmitProvenance`? | **Remove entirely** (`LSBImportOptions.cs:115-122`). The generator always emits clean text. One-time options-delta noise from the stale key in dev snapshots is suppressed by a stale-key rule (§D6). |
| Q5 | Scope of tracking? | **Main target file per-element; aux files as whole-file tracked units** in the same unified index (the "aux generation" step is the unit's element). No per-element granularity inside aux blobs (none exists to track); user edits inside aux files resolve via existing line-level hunks. |

## Design

### D1 — Unified tracking index (snapshot schema v2)

**Storage layout — unchanged mechanism, no new zip keys.** The snapshot rides in the
`.trusty.zip` as reserved `xtra/*` entries carried by `Project.ExtraMetadata` with explicit
`TrustySave` round-trip (mechanism A, original plan §D3/§10.7):

- `xtra/lsbimport.json` — the index (schema v2 below).
- `xtra/lsbimport-base.xenon` — main target BASE text, verbatim (unchanged role).
- `xtra/lsbimport-aux/<name>` — one companion entry per aux file, its BASE text verbatim
  (existing `ImportSnapshot.ExtraMetadataKeyAuxPrefix`, `ImportSnapshot.cs:33`).

**Schema v2.** One unified array of tracked units; element-only fields are absent for the other
kinds. Units are ordered by file (target file first, then aux files name-sorted) and within a
file by `startLine`:

```json
{
  "$schema": "lsbimport/2",
  "formatVersion": 2,
  "importedAtUtc": "…", "appVersion": "…",
  "sourceHtml": { "fileName": "…", "sha256": "…", "sizeBytes": 48211 },
  "options": { "sha256": "…", "settings": { } },
  "targetFile": "LSBImport.xenon",
  "trackedUnits": [
    {
      "id": "el-0007",
      "kind": "element",
      "file": "LSBImport.xenon",
      "startLine": 12, "endLine": 58,
      "lineCount": 47,
      "sha256": "…",
      "fingerprint": "9f86d081…(full sha1 hex)",
      "type": "LSBElementHymn", "blockType": "HYMN",
      "elementOrder": 12, "addedByInference": false,
      "generator": "HymnParser; (E) => E has <Caption>",
      "sourceHtml": { "sha256": "…", "previewHtml": "…", "fullHtml": "…" },
      "assets": ["Hymn_491_O Lord_0_7"]
    },
    { "id": "sys:header", "kind": "region", "file": "LSBImport.xenon",
      "startLine": 1, "endLine": 9, "lineCount": 9, "sha256": "…" },
    { "id": "aux:LSBImport-Panels.xenon", "kind": "auxfile",
      "file": "LSBImport-Panels.xenon", "startLine": 1, "endLine": 312,
      "lineCount": 312, "sha256": "…" }
  ]
}
```

Field semantics:

- `id` — same conventions as today's marker ids (`el-XXXX`, `sys:*`, and `aux:<name>` for whole-file
  units — the id shape the differ already uses for aux entries, `ThreeWayChunkDiffer.MakeAuxFileEntry`).
- `kind` — `element` | `region` | `auxfile`.
- `file` — which file the range is in (target file name for main units; the aux file's own name).
- `startLine`/`endLine` — 1-based inclusive, **in that file as it was at BASE time**. For
  `auxfile` units this is always `1..lineCount` (whole file).
- `sha256` — SHA-256 hex lowercase of the unit's **exact body slice** in its BASE file: characters
  from the first char of `startLine` through the end of `endLine` including that line's terminator
  when present (`auxfile`: the whole companion text). Same hash convention as plan §6.2.
- Element-only fields — exactly today's `SnapshotElement` data (fingerprint, type, blockType,
  elementOrder, addedByInference, generator, sourceHtml{sha256, previewHtml, fullHtml}, assets);
  `filteredFromOutput` drops out (el-units are by definition emitted).

**Bodies are NOT stored per unit.** The verbatim BASE files already contain every body; storing
copies would double the payload and create a second source of truth. Ranges + hashes suffice —
the owner's "source code lines/files it produced" is exactly `(file, startLine..endLine)`.

**Integrity check (replaces the malformed-marker safety concept).** When the snapshot is read
(`ImportSnapshotCodec.TryReadFromProject`), every unit is verified against its BASE file: slice
hash matches `sha256`, ranges are in order and non-overlapping within each file, aux companion
entries exist for every `auxfile` unit. Any failure → snapshot invalid → re-import blocked with a
clear message (the §10.5 guard path). Since we control every write of the index, this is a
belt-and-braces rail, not an expected path.

**Why ranges never rot.** They describe immutable BASE files only. The CURRENT file's geometry is
always recomputed (§D3); nothing in the index ever points at live text.

### D2 — Emission side: no markers, chunks exposed directly

- **Generator always emits clean text.** `XenonGenerator.CompileToXenon` drops the
  `EmitProvenance` branch (`:218-229`) and unconditionally concatenates chunk bodies — byte-for-byte
  today's `EmitProvenance=false` output. The existing golden byte-exactness tests
  (`LutheRunTests\ReImport\LSBImportSmokeTests.cs`, the "legacy must contain no markers" contract)
  are repointed at the new default and become the regression gate for every phase.
- **Expose the ordered emission chunk list.** `CompileToXenonMappedToSource` already builds the
  authoritative `List<EmissionChunk>` (`XenonGenerator.cs:235-413, 420+`: Id, Content, Type, Block,
  Order, Inferred, Src, Gen). A public read-only projection of that list (id/type/block/order/
  inferred/src/gen + exact body) is returned alongside the text (out-param or `LSBParser` property;
  `LSBParser.CompileToXenon`, `LutheRun\Parsers\LSBParser.cs:645-649`). This is the single source of
  truth for NEW-side chunks — **no text parsing anywhere in v2**.
- **NEW-side line ranges** are computed by cumulative body lengths (each body's line count is known
  exactly) — needed for report/UI span hints on the NEW side.
- **PipelineRunner rewiring:** `NewElements` built from the chunk list + the existing
  `BridgeSourceElements` join (`:244-308`, unchanged logic, keyed by 16-hex src as today);
  `BaseElements` built from the index's units + BASE-text slices (replaces
  `ParseChunks(BaseText)`, `:115`); the warning-free marker-parse gate (`:168-182`) is replaced by a
  cheap consistency check — concatenation of emission bodies == `NewText`.
- **Fresh-import index building.** `ImportSnapshotBuilder.Build` takes the chunk list (plus
  `serviceElements` for element-only data, as today) instead of marked text: units in document
  order with exact geometry; the existing `auxFileContents` parameter becomes `kind=auxfile` units.
  The re-fingerprinting join (`IndexElementsBySource`, `:164-198`) is unchanged.
- **Post-merge index.** `PostMergeSnapshot.Write` stops parsing merged text (`:153-181`): the merge
  *constructed* the output, so it knows every unit's exact line range in the new file — the v2
  index is written directly from that construction (hashes computed over the emitted slices). The
  R6 carry-forward of stored source markup (`ResolveStoredMarkup`, `:434-475`) and the aux
  carry-forward/overlay/delete logic (`:183-249`) are unchanged in substance; their output shape is
  v2 units.

### D3 — Re-anchor engine (the core of edit handling)

Two new pure, UI-free, never-throw utilities in `LutheRun\ReImport`:

**`LineMapping`** — the BASE↔CURRENT line correspondence. Built from the existing LCS machinery
(`LineDiff`'s edit script over lines, terminator-insensitive comparison, same "old side first"
tie-break and 4M-cell cap with positional-alignment degradation). Output: for every BASE line its
fate in CURRENT — `kept → current line k`, `changed → replacement run [k..m]`, or `deleted` — plus
the **pure insertion runs** of CURRENT (insertion blocks attached to no preceding deletion), each
with its position relative to the surrounding base lines. Deterministic; capped inputs degrade and
are flagged (see degradation matrix, §D8).

**`ElementTracker.Reanchor(index, baseFiles, currentFiles)`** — resolves every tracked unit against
the live project files:

1. **Main-file element/region units.** For a unit with BASE range `[s..e]`: collect the fates of
   its base lines; its **current region** = min..max over all mapped CURRENT lines, plus pure
   insertion runs strictly *between* two of its own mapped lines (edits inside the element). Status:
   `exact` when the current slice's hash equals the stored `sha256`, else `edited`. A unit with
   zero mapped lines is **absent at its expected position** → step 3.
2. **User-owned runs.** Two sources, both become USER_OWNED entries exactly as today:
   - *new* user text — pure insertion runs not absorbed into any unit's current region (text the
     user added between elements);
   - *baseline* user text — CURRENT lines whose aligned BASE line falls **outside every tracked
     unit's range**. This is what makes tracking self-perpetuating: after a merge, spliced-in
     user-owned lines live in the new BASE between unit ranges; on the next run they align exactly
     and are recognized as baseline user text, not as part of any element. (In v1 this role was
     played by "unmarked spans"; here it is the complement of tracked ranges.)
   - **Boundary rule:** an insertion run sitting between one unit's last mapped line and the next
     unit's first mapped line belongs to *no* unit — it is user-owned. (v1 parity note: with markers,
     such a line was part of the preceding element only if typed above its end marker; v2 makes this
     deterministic. Consequence on adopt-new: a note appended at an element's very edge now survives
     as user-owned text instead of being replaced — strictly safer than v1.)
3. **Relocation fallback (moved elements).** For each absent unit, derive anchors from its BASE
   body: first non-blank line `F`, last non-blank line `L`, plus the stored hash and line count.
   Scan CURRENT for occurrences of `F` (capped scan — e.g. first 50 hits); a candidate window is an
   occurrence where `L` also occurs within a plausible distance (≤ ~3× base line count lines later)
   and the window's similarity to the BASE body (reusing `ChunkAligner.TextSimilarity`, Dice bigrams,
   `ChunkAligner.cs:297-305`) is ≥ **0.9** — deliberately stricter than the aligner's 0.7 identity
   threshold, because relocation is a stronger claim. Best candidate wins (highest similarity, then
   nearest to the expected BASE position); ties on identical duplicate content are broken by
   proximity. Found → current region = that window, status `relocated` (flagged — see §D4). Not
   found → status `absent`. Degenerate anchors (empty/single-line bodies) fall back to a contiguous
   exact-body search; failure degrades to `absent`.
4. **Auxfile units.** No alignment: the unit is present iff its file exists in the project's current
   state; `exact`/`edited` by whole-file hash against the companion BASE text. (The differ's three
   sides for aux files are otherwise exactly today's D3 matrix from `reimport-multifile.plan.md`.)

**Output:** per unit — current region `(startLine, endLine)` in its file + verbatim body slice,
status (`exact` | `edited` | `relocated` | `absent`), plus the ordered user-owned runs. This is the
OURS-side input to the differ (§D4) and the merge's keep-body source (§D5).

### D4 — Differ rewiring (classification unchanged, OURS side re-sourced)

- **OURS lookup** replaces marker parsing: `TryGetOurs` (`ThreeWayChunkDiffer.cs:848-863`) becomes a
  resolution lookup by unit id against the re-anchor output; the element's CURRENT body is its
  current-region slice. The seven-class table, the deleted-chunk rules (no OURS + T==B → USER_EDITED
  keep-deletion; no OURS + T≠B → CONFLICT), `DefaultDecision`, reasons, and options delta are all
  unchanged (`:355-410`).
- **`relocated` units** classify by text exactly like any other (a pure move with T==B is UNCHANGED;
  an edited move is USER_EDITED/CONFLICT) — the flag adds a UI note ("element was moved in your
  project") and, per §D5, its edits survive keep-current. Position on apply always follows NEW
  document order (existing v1 semantic: re-import normalizes structure to the new service).
- **`absent` units** → REMOVED/CONFLICT per the existing deleted-chunk rules — identical outcomes to
  today when a user deletes an element, now reached without markers.
- **USER_OWNED entries** come from §D3's user-owned runs (baseline + new), same entry shape as
  today (`:195-226`).
- **Auxfile units unified.** The separate "aux file pass" (`AddAuxFileEntries`, `:505-550`) is folded
  into the main unit loop: every tracked unit — element, region, or auxfile — resolves its three
  sides uniformly (BASE from index/companion text, CURRENT from project state, NEW from the run) and
  classifies under one matrix. For `auxfile` units the matrix is exactly today's D3 table from
  `reimport-multifile.plan.md` (including Q2 no-BASE degradation and Q7 fetch-failed keep-default);
  whole-file `ThreeWayLineDiff` rows + `GroupHunks` give line-level hunks wherever user edits are —
  changes far apart in a panel file automatically become separate hunks, satisfying the owner's
  requirement to split/diff subsequent aux-file edits.
- **Report gains per-side line ranges** (additive `ElementDiff` fields: base/current/new
  start/end lines; absent side = 0/0). BASE from the index, CURRENT from re-anchor, NEW from the
  chunk-list geometry (§D2). This replaces `TryFindSpan` for all UI span work (§D7) and is strictly
  better than today (exact ranges without rescanning text).

### D5 — Merge rewiring (no markers in or out)

- **Bodies:** `AdoptNew` → the NEW chunk body verbatim, taken directly from the emission list (no
  span lookup at all); `KeepCurrent`/`Default` → the current-region slice verbatim from CURRENT
  (byte-exact by construction — the alignment mapping points at exact character offsets, using the
  same terminator-aware slicing convention as `LineDiff`'s byte-exact hunk slices); `HandMerged` →
  the user's text verbatim; `Delete` → omitted. **The `ReWrap` path (`MergeRunner.cs:495-520`) is
  deleted** — nothing is ever re-wrapped in v2.
- **Placement:** report order (NEW document order, pairs + ADDED interleaved, then REMOVED) exactly
  as today; a user's element *move* is normalized to the new service order on apply (v1 semantic,
  preserved), while edits inside moved elements survive via keep-current.
- **User-owned splicing:** same slot algorithm as today (`SlotOfNearestAnchor`, `:626-668`) — each
  user-owned run is anchored after the nearest preceding surviving unit, else before the nearest
  following one, else appended with a warning; relative order within a slot preserved. Anchor
  positions now come from re-anchor resolutions instead of parser spans.
- **Idempotence (G6) argument:** for an unchanged project every unit resolves `exact`, there are no
  new user-owned runs, and NEW document order == BASE order — the merge emits each current-region
  slice verbatim in file order, i.e. the output is byte-identical to CURRENT. Pinned by a
  dedicated test (replacing today's marker-based G6 suite).
- **Post-merge index:** written from the merge's own construction (§D2) — exact geometry + hashes for
  every emitted unit in every file; aux units from `MergedFiles`/`DeletedFiles` as today. The next
  run's re-anchor then treats spliced-in user-owned lines as baseline user text (§D3 step 2), so
  tracking self-perpetuates across generations with no stored user-owned state.

### D6 — Options: removing `EmitProvenance` cleanly

- Delete the property (`LSBImportOptions.cs:115-122`) and its `[BoolSetting]` registration; update
  the `OptionsHasher` doc note (`LutheRun\ReImport\OptionsHasher.cs:35`).
- **Stale-key rule:** `ComputeOptionsDelta` (`ThreeWayChunkDiffer.cs:274-331`) ignores snapshot
  setting keys that no longer exist on the current `LSBImportOptions` type (treated as unchanged,
  not a delta row). This suppresses the one-time "EmitProvenance disappeared" noise for dev
  snapshots and future-proofs any option removal.

### D7 — UI changes (small)

- **Span location:** whole-file span tinting / jump-to-position (`LSBReImportDiffUI.ThreeWay.cs:579-624`)
  reads the report's per-side line ranges (§D4) instead of `XenonMarkerParser.TryFindSpan`; the
  stored-hint fallback (`StoredHintAppliesTo`) is retired — ranges are exact on every side.
- **Status chips:** new badges for `relocated` ("moved in your project") and tracking-degraded units
  (§D8); aux rows unchanged (whole-file hunk UI already resolves edits inside panel files).
- No new controls; no layout changes.

### D8 — Safety rails & degradation matrix

| Failure mode | Behavior |
|---|----------|
| No snapshot / unsupported formatVersion | Re-import blocked, entry disabled (§10.5, unchanged) |
| Corrupt index (hash/range/companion mismatch at read) | Re-import blocked with a clear message — never guessed |
| `LineMapping` cap exceeded (pathological file sizes) | Positional-alignment fallback; every unit flagged **tracking-degraded**; all defaults forced to KeepCurrent (mirror of v1's "never auto-merge malformed" rule); report shows a banner |
| Unit absent, relocation failed | REMOVED / CONFLICT per existing deleted-chunk rules — same safe outcomes as today |
| Relocated unit | Classified by text; UI badge; never auto-adopted when the only evidence is the relocation guess (default KeepCurrent unless T==B and O==B) |
| User replaced the whole file with unrelated content | All units absent, no relocations → all REMOVED/CONFLICT + everything else user-owned; defaults keep the user's text — nothing auto-adopted over unrecognizable content |
| Aux online-fetch failure | Unchanged Q7 rail: run warning → REMOVED aux files keep-by-default (`PipelineRunner.WarningOnlinePanelFetchFailed`) |
| Cross-file consistency (deleting a panel file main still references) | Unchanged: multi-file compile gate blocks, override available (reimport-multifile D8 rail 2) |

## Deletions (Q3/Q4 — no compatibility required)

- `LutheRun\ReImport\XenonMarkerWriter.cs`, `LutheRun\ReImport\XenonMarkerParser.cs` and their tests
  (`LutheRunTests\ReImport\XenonMarkerParserTests.cs`; marker assertions in `LSBImportSmokeTests`).
- `EmitProvenance` property + generator branch (§D6).
- Marker-parse gate in `PipelineRunner` (replaced by the concatenation consistency check);
  `MergeRunner.ReWrap`; marker parsing in `ImportSnapshotBuilder`/`PostMergeSnapshot`;
  `TryFindSpan` usage in the diff UI.
- Docs: mark `feature-implementation-plan.md` §D1/§6.1 superseded; update
  `LutheRun\Architecture.md` / `SlideCreater\Architecture.md` re-import sections.

## Risks & mitigations

| # | Risk | Likelihood | Impact | Mitigation |
|---|------|-----------|--------|------------|
| T1 | Element moved by cut-and-paste; LCS maps its lines as deleted+inserted instead of a move | Med | Med | Relocation fallback (§D3 step 3) with strict 0.9 threshold + proximity tie-break; worst case degrades to today's REMOVED+ADDED pair the user re-associates — never data loss |
| T2 | Heavily edited element (most lines changed) maps few/no lines | Med | Low | Few mapped lines → `edited` region over what survived (USER_EDITED/CONFLICT as usual); zero mapped + no relocation → absent rules; defaults always keep user text |
| T3 | Duplicate identical elements (same hymn twice) confuse relocation | Low | Low | Identity is fingerprint-based (intra-type index), not text-based; relocation breaks ties by proximity to expected position; capped scan |
| T4 | Boundary-insertion semantics differ from v1 at element edges (notes typed "inside" the last line now classify user-owned) | Certain (by design) | Low | Documented (§D3 step 2); strictly safer on adopt-new (the note survives instead of being replaced) |
| T5 | Alignment cap degradation on huge files makes regions approximate | Very low | Med | tracking-degraded flag forces KeepCurrent defaults + banner; service files are tens of KB, far under the 4M-cell cap |
| T6 | Index and BASE file diverge (hand-edited zip) | Very low | Low | Read-time integrity check blocks re-import with a clear message (§D1) |
| T7 | Performance: extra BASE↔CURRENT LCS per run | Low | Low | One line-LCS over the target file (same cost class as today's three marker parses + existing diffs); capped; runs on background task already |

## Testing strategy

**Unit (`LutheRunTests\ReImport`)** — new suite for the re-anchor engine, table-driven:

- `LineMapping`: kept/changed/deleted fates; pure-insertion run positions; CRLF/LF terminator
  insensitivity; cap degradation to positional alignment (flagged).
- `ElementTracker.Reanchor` scenarios (each asserts regions, statuses, user-owned runs): unchanged
  file; edit inside an element; insertion between elements (user-owned); whole-element deletion;
  pure move (relocated, UNCHANGED classification downstream); edited move; heavy rewrite → absent;
  duplicate identical elements; boundary-insertion attribution rule; baseline user text after a
  prior merge (self-perpetuation); auxfile present/edited/deleted.
- Schema v2: encode/decode round-trip byte-stable; integrity check rejects hash mismatch, overlapping
  ranges, missing aux companion; old formatVersion rejected by the guard.
- Differ parity: the seven-class table re-pinned with OURS sourced from resolutions (including
  relocated/absent rows); options-delta stale-key rule.
- Merge: idempotence G6 through the v2 path (all-defaults merge of unchanged project = identity,
  byte-exact); keep-current preserves an edited moved element; user-owned runs spliced at correct
  slots; post-merge index geometry verified against the emitted text.
- Existing suites: marker tests deleted; golden byte-exactness repointed at the new default (clean
  text == old `EmitProvenance=false` bytes); idempotence/classifier/aux-file tests adapted to v2
  inputs.

**Manual (`SlideCreater\Docs\reimport-manual-tests.md`, cases start at R63 — verify current max):**

- **R63 = clean import.** Fresh import → target file contains no `/// @lsb-import` lines anywhere;
  compiles identically to the legacy unmarked output.
- **R64 = edit tracking.** Edit one hymn element by hand → re-import shows it USER_EDITED with the
  span tinted at its (possibly shifted) position; apply keep-current preserves the edit byte-exact.
- **R65 = move tracking.** Cut an element and paste it later in the file → no false REMOVED+ADDED
  pair; entry carries the "moved" badge; edits inside it survive keep-current; structure follows the
  new service order on apply.
- **R66 = user-owned text.** Insert free lines between two elements → USER_OWNED entry; survives a
  merge that adopts NEW for both neighbors, verbatim at its position.
- **R67 = aux-file edits (owner requirement).** Edit/insert sections in `LSBImport-Panels.xenon`
  (far apart) → one whole-file aux entry whose changes render as separate hunks; per-hunk picks work
  over the panel file (existing R55 behavior, now via unified tracking).
- **R68 = idempotence.** Apply all defaults on an unchanged project → second run shows zero changed
  units and zero user-owned deltas.
- **R69 = degradation.** Sabotage: replace a whole element with unrelated text → CONFLICT/REMOVED
  rows, keep-defaults preserve the user's content; corrupt the snapshot zip entry → re-import
  blocked with a clear message.

## Phases

### Phase A — Emission side + schema v2 (headless first)

- Schema v2 (`trackedUnits[]`) in `ImportSnapshot`/codec: encode/decode, integrity check, guard
  update; formatVersion = 2.
- Generator: drop the marker branch (always clean); expose the emission chunk list through
  `LSBParser`; `PipelineRunner` builds NewElements/BaseElements from chunks + index; consistency
  check replaces the marker gate.
- `ImportSnapshotBuilder` from chunk list (+ aux units); `PostMergeSnapshot` writes exact geometry
  from merge construction (R6 carry-forward unchanged).
- Options: remove `EmitProvenance`; stale-key delta rule.

**Acceptance.** Fresh import produces text byte-identical to the old `EmitProvenance=false` golden
outputs and a v2 index whose every unit verifies against its BASE file; save→load round-trip is
byte-stable; a formatVersion-1 snapshot is rejected by the guard. Build/tests green (marker tests
removed in this phase).

### Phase B — Re-anchor engine + differ rewiring

- `LineMapping` + `ElementTracker.Reanchor` (§D3) with the full scenario suite.
- `ThreeWayChunkDiffer`: OURS side from resolutions; relocated/absent handling; aux units folded
  into the unified loop (today's D3 matrix preserved); per-side line ranges on report entries.

**Acceptance.** Table-driven scenarios green; classification parity with v1 for equivalent inputs
(same B/O/T texts → same classes, including deleted-chunk and Q7 rows); a run whose only delta is
an edited panel file still produces exactly one USER_EDITED aux entry (R55 regression).

### Phase C — Merge rewiring + post-merge index

- `MergeRunner`: verbatim slices from resolutions/emission list; `ReWrap` deleted; user-owned slot
  splicing on re-anchor positions; relocated placement semantics.
- Post-merge v2 index write from merge construction (Phase A's writer, now fed by the merge).

**Acceptance.** Idempotence G6 byte-exact through the v2 path; keep-current preserves an edited moved
element; user-owned runs survive a full adopt-new merge verbatim at their slots; single-file and
multi-file applies write only changed files (existing regression gates hold); undo restores every
affected file.

### Phase D — UI + manual pass (R63+)

- Span tinting/jump-to-position from report ranges (`TryFindSpan` retired); relocated/degraded
  badges; aux rows unchanged.
- Manual cases R63–R69 executed in the running app.

**Acceptance.** All R63+ cases pass; no marker references remain anywhere in `SlideCreater`;
single-file projects show identical diff chrome to today (no new controls).

### Phase E — Deletions & docs

- Delete `XenonMarkerWriter`/`XenonMarkerParser` + remaining marker tests/docs references.
- Mark original plan §D1/§6.1 superseded; update both Architecture.md re-import sections.

**Acceptance.** Zero build warnings beyond the 339 baseline; full test suite green; no `@lsb-import`
string remains in any source file or generated output.

## Standing constraints (apply to every phase)

Same as `reimport-multifile.plan.md`: zero new build warnings (`dotnet build SlideCreater\SlideCreater.csproj
--no-incremental` → 0 errors, 339 pre-existing); engine stays pure/UI-free/never-throw (no WPF in
`LutheRun\ReImport\`); house style; gates per phase = build + `dotnet test LutheRunTests\LutheRunTests.csproj`
(green baseline at phase start — 403/403 as of 2026-11-28, expected to grow with the new suites) + a
manual pass with cases appended to `SlideCreater\Docs\reimport-manual-tests.md`.

## Suggested order

A → B → C → D → E, mirroring the established "pure state first" ordering: Phase A makes fresh
imports clean and testable headless; Phase B is pure differ work over existing utilities; Phase C
has the idempotence gate as its safety net; UI last, once engine behavior is manually verified end to
end.
