# Re-Import — Multi-File (Multi-Compile) Projects & Aux Files (Panels)

Date: 2026-11-28 · Status: **DECIDED** — all open questions confirmed with the owner (Q1–Q7, see Decisions table); ready for Phase A. No implementation started.
Companion to `diff-conflict.ui.plan.md` (rounds 5/6, branch `re-import`) and `feature-implementation-plan.md`.

## The problem (user observation)

> "If I import a service that uses panels, and edit a panel file, I don't see that reflected."

A project whose service was imported with sub-panels is a **multi-file (multi-compile) project**:
`main.xenon` (`Project.SourceCode`) plus generated **aux files** in `Project.ExtraSourceFiles` —
today the panel definitions (`LSBImport-Panels.xenon`, or several web-fetched panel files when
`OverrideRunWithSubPanelsToUseOnlineVersions` is on). `XenonCompiler.MultiCompile` compiles every
file together (shared preprocessor defs, Xenon\Compiler\XenonCompiler.cs:153+), so the files are one
unit at compile time.

The re-import feature, however, is **single-file end to end** — aux files are invisible at every
stage, which is why panel edits never surface:

| Stage | Today (verified) | Gap |
|---|---|---|
| Generation | `Serviceifier.AddExtraElements` (LutheRun\Serviceifier.cs:264-290) adds an `ExternalPrefab` with `AuxFile=true, AuxFileSrc="LSBImport-Panels.xenon"`; `ExternalPrefab.XenonAutoGen` writes it to `ExtraFiles[AuxFileSrc]` and emits nothing into the main text (LutheRun\Elements\ExternalPrefab.cs:94-98). Online mode fetches several panel files from a web ResourceMap (LutheRun\Generators\XenonGenerator.cs:150-200) | — (generation is fine) |
| Fresh import | `ClickImportService` writes the main text **and** every `parser.ExtraFileContents` entry (SlideCreater\MainWindow.xaml.cs:1347-1362); the snapshot stores only the MAIN target's BASE text (`xtra/lsbimport-base.xenon`) + element index | No aux-file BASE recorded → no three-way possible later |
| Pipeline run | `PipelineRunner.RunAsync` captures only `parser.XenonText` into `result.NewText` (LutheRun\ReImport\PipelineRunner.cs:143); **`parser.ExtraFileContents` is dropped** | NEW-side aux files never reach the diff |
| Engine call | `LSBReImportEngine.RunAsync(sourceHtmlPath, currentText /* one file */, …)`; caller passes `_proj.SourceCode` or one extra key (`ResolveTargetText`, MainWindow.xaml.cs:1760-1773) | No CURRENT-side aux texts supplied |
| Diff | `ThreeWayChunkDiffer.Diff(result, snapshot)` — one text → flat element list (LutheRun\ReImport\ThreeWayChunkDiffer.cs:66) | No per-file diff; panel edits produce no entry at all |
| UI | `_allEntries.AddRange(_report.Elements)` — a single flat list (SlideCreater\LSBReImportDiffUI.xaml.cs:420); round-5 three-way viewer + merge pane are per-entry | Nothing to show for aux files even if the engine produced them |
| Apply | `ReImportApply.ApplyAsync(project, report, targetFile /* one */, …)` → merge one text → backup (already captures main text + full copy of EVERY extra file — `PreImportBackup.ExtraSourceFiles`, LutheRun\ReImport\PreImportBackup.cs:134) → gate (already compiles ALL files — `CompileGate.BuildCandidate` copies every extra into the candidate, CompileGate.cs:309-328) → write ONE file (`ProjectWriter.Write`) → post-merge snapshot of the main text only | Panel files are never written or deleted by an apply; user edits silently survive (or silently diverge from what a fresh import would generate). Backup and gate sides are already multi-file-ready — only merge/write/snapshot are single-target. |

Consequences: (a) panel-file edits are invisible and untracked — the reported symptom;
(b) NEW-side panel changes (online-version drift, `RunWithSubPanels` toggled off/on) never reach the
project — panels quietly stay stale; (c) no conflict detection when both sides changed.

## Goal

Make re-import operate on the **whole file set** of a multi-compile project: every aux file gets a
BASE / CURRENT / NEW three-way treatment with classification, decisions, merge, apply, backup and
undo — while single-file projects behave byte-identically to today (regression gate).

## What this is NOT

- No changes to panel **generation** (`Serviceifier`/`XenonGenerator`) or to `MultiCompile`.
- No chunking/marker support inside aux files in v1: panel blobs carry no `/// @lsb-import` markers,
  so each aux file is diffed as a **whole-file unit** (see Q1).
- No asset-delta changes (panel files reference no assets) and no options-delta changes
  (`RunWithSubPanels` / `OverrideRunWithSubPanelsToUseOnlineVersions` are already `[BoolSetting]`s in
  the options delta — they are exactly the settings that change the aux-file set, so the review panel
  already pre-warns).

## Design (all decisions confirmed with the owner, 2026-11-28 — see Decisions table below)

### D1 — Unit of re-import is a file set

A run produces **main text + N aux texts**; each file has three sides:

- **BASE** = the file's generated text at import time, stored in the snapshot (new).
- **CURRENT** = `Project.SourceCode` / `Project.ExtraSourceFiles[name]` — caller-supplied, as today.
- **NEW** = this run's `parser.XenonText` / `parser.ExtraFileContents[name]`.

The engine stays project-blind: the SlideCreater glue passes CURRENT-side aux texts exactly like it
passes `currentText` today (engine never reads the project — standing constraint).

### D2 — Aux files are whole-file pseudo-element entries

Each aux file becomes one `ElementDiff` in the existing flat report, with a synthetic chunk
(`Id = "aux:<name>"`, type `"auxfile"`) whose Base/Current/New texts are the **whole file texts**.
Everything downstream is then unchanged machinery: classification (D3), 2-way hunks + three-way row
model (`LineDiff` / `ThreeWayLineDiff` over whole-file lines), round-5 per-hunk picks, merge-result
pane, materialization. The diff-conflict UI needs **no new controls** — only file grouping (Phase D).

### D3 — Classification matrix for aux files (mirrors element rules)

| BASE | CURRENT | NEW | Class | Default | Notes |
|---|---|---|---|---|---|
| = O | = B | = T | UNCHANGED | duplicate | never written |
| = O | = B | ≠ B | GENERATED_UPDATED | adopt NEW | online panel drift, option change |
| ≠ B | ≠ B | = B | USER_EDITED | keep CURRENT | **the reported case** — user edited panels, generation unchanged |
| ≠ B | ≠ B | ≠ B (O≠T) | CONFLICT | 3-way resolve | round-5 UI over whole-file hunks |
| — | — | present | ADDED | adopt NEW | new panel file (option enabled / new online resource) |
| present | present | — | REMOVED | **delete** (user may keep) | no longer generated by this run; shown like a merge option, marked deleted on the NEW side. Gate blocks deletion while main still references the file. Exception: run carries the online-fetch-failed warning → default KEEP + reason string (D8 rail 1). |
| — | present only | — | USER_OWNED | never touched | hand-added aux file the import never generated |

`ChangeReason` strings: "panel definitions changed between runs" / "user edited panel file" /
"new panel file in this run" / "no longer generated by this run" /
"online panel fetch failed — kept by default; delete if intentional".

**Old-snapshot degradation (Q2, decided):** snapshots written before this feature have no aux BASE
entries. A file present in CURRENT+NEW with **no recorded BASE** is classified USER_EDITED
(default keep) with `ChangeReason` = "no base recorded for this file — showing new vs current only".
This is safe (never adopts NEW over user text without a decision) and **self-healing**: the post-merge
snapshot records the applied texts as the new BASE, so the next run has a true three-way. Files
present in NEW with no BASE classify ADDED as usual.

### D4 — Snapshot schema v2 (additive, FormatVersion stays 1)

`ImportSnapshot` gains `List<SnapshotAuxFile> AuxFiles { Name, Sha256, LineCount }` (JSON index,
mirroring `elements[].baseChunk`). Each aux file's BASE text is stored verbatim in a companion zip
entry **`xtra/lsbimport-aux/<name>`** — the exact mechanism of today's main BASE text
(`ImportSnapshotCodec.Encode`, LutheRun\ReImport\ImportSnapshotCodec.cs:149-160). Additive fields
decode to defaults (the `FullHtml` precedent, plan §6.2), so **old readers ignore new entries and new
readers degrade per D3** — no version bump, no re-import block. Fresh imports start recording aux BASE
texts immediately (`WriteImportSnapshot` passes `parser.ExtraFileContents`).

### D5 — Engine surface (all UI-free, never-throw)

- `ReImportResult`: + `Dictionary<string,string> NewAuxFiles` (NEW side; empty when the run produces
  none), + `Dictionary<string,string> CurrentAuxFiles` (caller-supplied OURS side), +
  `List<string> Warnings` (e.g. "online panel fetch failed — N files missing").
- `PipelineRunner.RunAsync`: capture `parser.ExtraFileContents` into the result after the run; add a
  warning when online mode was requested but zero files landed (network failure) so REMOVED rows are
  explainable in the UI.
- `LSBReImportEngine.RunAsync`: + optional `Dictionary<string,string> currentAuxFiles = null`
  parameter (null → empty); fills `result.CurrentAuxFiles`. Existing callers unchanged.
- `ThreeWayChunkDiffer.Diff`: after the element pass, a **file pass** over
  union(BASE names, CURRENT names, NEW names) producing D2/D3 entries; report gains per-entry
  `FileName` (main entries carry the target file name) so the UI can group. Summary counters gain
  aux-file counts (folded into totals for the apply summary).

### D6 — Apply generalization (merge → backup → gate → write → snapshot, same order)

- **Merge**: `MergeRunner.Merge` gains per-file outcomes: `Dictionary<string,string> MergedFiles`
  (file name → merged text; main entry = today's single-text merge, byte-identical when no aux
  entries exist — regression gate) + `List<string> DeletedFiles`. Whole-file entries materialize
  trivially from their decision (AdoptNew→NEW, KeepCurrent/USER_EDITED default→CURRENT,
  HandMerged→`HandMergedText`, Delete→deleted). Only files whose outcome differs from CURRENT are
  written — unchanged files are never touched (byte-exactness + no spurious dirty marks).
- **Backup**: **no change needed** — `PreImportBackupCodec.Capture(project, targetFile)` already
  snapshots the main text AND a full copy of every extra file (`PreImportBackup.ExtraSourceFiles`,
  PreImportBackup.cs:134), and `Restore` re-applies both in place (Clear + refill). A deleted aux key
  is undone automatically because capture runs before the write. The zip manifest round-trips the same
  data, so manual recovery covers multi-file applies too. Only note: with several affected files the
  backup's single `TargetFile`/`IsMain` fields become nominal (informational — restore ignores them);
  pass the main file as the nominal target in that case.
- **Gate**: `CompileGate.BuildCandidate(project, targetFile, mergedText)` gains a multi-file overload
  `(project, Dictionary<string,string> overrides, List<string> deletions)` — candidate compiles main +
  every extra file exactly as post-write (the gate already compiles all files; this just lets the
  write side feed it several files). Single-target method delegates to it. **This is the cross-file
  consistency net**: deleting/renaming a panel file that `main.xenon` still references fails the
  compile and blocks the apply (R9), with the existing gate-override escape hatch.
- **Write**: keep `ProjectWriter.Write(project, targetFile, text)` per file; add a batch helper
  returning aggregate + per-file results; deletion = remove the `ExtraSourceFiles` key (main is never
  deletable).
- **Post-merge snapshot**: records aux BASE entries for every aux file present in the post-merge
  project state (applied text when written, current text otherwise) — this is what makes D3's
  degradation self-heal. Element index still built from the merged main text only.
- `ReImportApply.ApplyAsync`: the single `targetFile` parameter becomes the set of affected files
  derived from report decisions; the old single-target path delegates (existing tests stay green).

### D7 — UI (Phase D)

- **Grouping**: the element list groups entries by `FileName` with section headers ("main.xenon",
  "LSBImport-Panels.xenon", …); aux rows show the file name + classification badge instead of an
  element id. A file filter combo is a cheap add if lists get long (Q3).
- **Detail pane**: unchanged — round-5 three-way viewer, per-hunk picks, merge-result pane and
  editing all operate on the entry's `ThreeWayLines`, which for aux entries span the whole file.
  Per-class decision controls mirror the element ones: ADDED include-by-default (user may exclude) /
   REMOVED delete-by-default with an explicit keep-or-delete choice (keep-by-default only when the run
   carries the fetch-failed warning, D8 rail 1) / GENERATED_UPDATED adopt-NEW default / CONFLICT hunk
   picks + merge edit / USER_EDITED preview.
- **Apply summary** (`BuildApplySummary`): adds a "Files:" line ("main.xenon unchanged ·
  LSBImport-Panels.xenon updated"); confirm summary notes files to be written/deleted; the post-merge
  report window lists written + deleted files (from the batch write result).

### D8 — Safety rails

1. **Panel fetch failure** (online mode, network down): NEW has no aux files → existing panel files
   classify REMOVED. The default is *delete* (D3), EXCEPT when the run carries the online-fetch-failed
   warning (D5): then the default flips to *keep in project* with ChangeReason "online panel fetch
   failed — kept by default; delete if intentional" — a network blip must not silently drop
   user-edited panels. In either case, deleting while main still references the file is blocked by
   the gate (rail 2).
2. **Cross-file consistency**: compile-time references between main and panel files are enforced by
   the existing multi-file compile gate — no new engine surface needed.
3. **Idempotence (G6 extended)**: apply twice → second report shows zero changed elements AND zero
   changed aux files.
4. **Byte-exactness**: unchanged files are never written; main-file merge output is byte-identical to
   today when the project has no aux entries (regression gate on every phase).

## Standing constraints (apply to every phase)

Same as `diff-conflict.ui.plan.md`: zero new build warnings (`dotnet build SlideCreater\SlideCreater.csproj
--no-incremental` → 0 errors, 339 pre-existing); engine stays pure/UI-free/never-throw (no WPF in
`LutheRun\ReImport\`); house style; gates per phase = build + `dotnet test LutheRunTests\LutheRunTests.csproj`
(currently 403/403, expected to GROW as phases add engine tests) + a manual pass with cases appended to
`SlideCreater\Docs\reimport-manual-tests.md`. **Manual cases start at R55** (round-6 ended at R54).

## Phases

### Phase A — Engine data model (headless, unit-testable first)

- `ImportSnapshot.AuxFiles` + codec: encode/decode of `xtra/lsbimport-aux/<name>` entries;
  round-trip tests; old-snapshot decode → empty list.
- `ReImportResult.NewAuxFiles / CurrentAuxFiles / Warnings`; `PipelineRunner` captures
  `parser.ExtraFileContents` + online-fetch-failure warning; `LSBReImportEngine.RunAsync` new optional
  parameter (existing call sites unchanged).
- Fresh-import glue: `WriteImportSnapshot` records aux BASE texts into the snapshot.

**Acceptance.** Snapshot round-trip with N aux files is byte-stable; a v1-era snapshot decodes to an
empty aux list without error; pipeline result carries the run's aux files (test fixture HTML that
exercises `RunWithSubPanels`); engine call with no aux files behaves exactly as today. Build/tests green.

### Phase B — Differ file pass + report shape

- File pass in `ThreeWayChunkDiffer.Diff` per D2/D3: synthetic whole-file entries, classification
  matrix (all seven classes), `ChangeReason`, old-snapshot degradation note; `ElementDiff.FileName`;
  aux counters on the report.
- Main-text path untouched when no aux files exist anywhere (regression).

**Acceptance.** Unit tests over the full D3 matrix with whole-file texts (including the
no-BASE-degradation rows); a run whose only delta is an edited panel file produces exactly one
USER_EDITED aux entry and zero element changes; report shape stable for single-file projects.

### Phase C — Apply generalization

- `MergeRunner` per-file outcomes (`MergedFiles`/`DeletedFiles`) with the main-entry regression gate;
  **backup unchanged** (Capture already snapshots all extra files, Restore re-applies in place — add a
  test proving a deleted aux key is undone); `CompileGate` multi-file candidate overload; batch write
  helper incl. deletion; post-merge snapshot aux BASE recording; `ReImportApply.ApplyAsync`
  affected-files surface (old single-target path delegates).

**Acceptance.** Single-file apply is byte-identical to today's behavior (existing tests + a new
byte-comparison test); multi-file apply writes only changed files, deletes per decision, and undo
restores every affected file incl. deletions; gate blocks a panel deletion that main still references;
idempotence: apply → re-run → zero deltas.

### Phase D — UI grouping + summaries (manual pass R55+)

- File-grouped element list with section headers; aux rows labeled by file name; detail pane unchanged
  (round-5 machinery over whole-file entries); apply/confirm summary "Files:" line; post-merge report
  window lists written/deleted files.

**Acceptance.** Manual cases R55–R60 below pass in the running app (R60 is testable from Phase B); single-file projects show no new grouping chrome beyond one implicit
main section (or none, if zero aux entries — keep today's look).

## Decisions (confirmed with the owner, 2026-11-28)

| # | Question | Decision |
|---|----------|----------|
| Q1 | Whole-file granularity vs chunking panel files with markers? | **Whole-file for v1** (D2): no generator changes; round-5 hunk machinery already gives line-level resolution. Chunked aux files would need marker support in the generators — a separate, later feature. |
| Q2 | Old-snapshot degradation default when an aux file has no recorded BASE? | **USER_EDITED / keep-current + explanatory note** (D3) — safe and self-healing via the post-merge snapshot. Alternative: block re-import for that file only (rejected: too harsh, mirrors §10.5's "safe degradation" philosophy). |
| Q3 | UI grouping style? | **Section headers in the existing list** (cheapest, preserves round-5 layout); a file filter combo if lists get long; per-file tabs rejected for v1 (loses cross-file overview + apply-in-one-shot flow). |
| Q4 | ADDED aux files included by default? | **Yes** — mirrors element ADDED; the user can exclude. Excluding a panel file that main references is caught by the gate at apply time. |
| Q5 | Terminology: "aux files" vs "panel files"? | Engine/UI say **"aux file"** (generic over any `ExtraSourceFiles` entry an import generates — future generators may add more); "panels" in user-facing notes where specific. |
| Q6 | REMOVED aux default action (file no longer generated this run)? | **Delete by default, with an explicit keep-or-delete choice** — the entry is shown like a merge option and marked as deleted on the NEW side. The compile gate still blocks deletion while main references the file. Exception per Q7. |
| Q7 | REMOVED default when the absence is caused by an online fetch failure? | **Keep-by-default only in that case** — one boolean check on the D5 run warning ("online panel fetch failed"); protects user-edited panels from a network blip while honoring delete-by-default everywhere else. ChangeReason: "online panel fetch failed — kept by default; delete if intentional". |

## Manual test cases (implementation order)

- **R55 = Phase A/B visibility.** Import a service with `RunWithSubPanels` → project gains
  `LSBImport-Panels.xenon`. Edit the panel file by hand. Re-import the same HTML + options → the
  diff window shows one USER_EDITED aux-file entry (default keep-current); apply writes nothing for
  it; the edit survives byte-identical. *(The reported symptom, fixed.)*
- **R56 = Phase B/C conflict.** With an edited panel file present, re-import with a changed online
  version / option → CONFLICT aux entry; resolve via round-5 UI (per-hunk picks over whole-file
  hunks, merge-result pane); apply writes only the panel file.
- **R57 = Phase C removal + gate.** Re-import with `RunWithSubPanels` off → REMOVED aux entry,
  default DELETE; choose keep instead → the file survives byte-identical; choose delete while main still
  references panels → compile gate blocks
  (override path works); after removing dependent elements, delete succeeds and the file is gone.
- **R58 = Phase A/C degradation.** Strip `auxFiles` from a stored snapshot's JSON (simulate v1-era) →
  re-import shows keep-default + "no base recorded" note; after apply, the second run classifies the
  panel file UNCHANGED (baseline established).
- **R59 = Phase C idempotence.** Apply a multi-file merge, then immediately re-run with identical
  inputs → zero changed elements and zero changed aux files.
- **R60 = Phase A/B fetch-failure rail (Q7).** Online mode with the network down → run warning shown;
  REMOVED aux entries default to KEEP with reason "online panel fetch failed — kept by default";
  restore the network and re-import → the same files classify normally again (no residual keep-forcing).

## Suggested order

1. **Phase A** — data model first: headless, unit-testable, de-risks everything (mirrors round-5's
   "pure state + composition first" ordering).
2. **Phase B** — the file pass: pure differ work over existing utilities; UI still shows nothing new.
3. **Phase C** — apply generalization with the single-file regression gate as the safety net.
4. **Phase D** — UI grouping last, once engine behavior is stable and manually verified end to end.

## Interaction with `diff-conflict.ui.plan.md`

That plan's round-5/6 work (per-hunk picks, merge-result pane, canonical gutters) is **per-entry and
entry-agnostic** — it works on aux-file entries without modification; this plan adds file-scoped
entries and multi-file apply underneath it. Round-5 Phases A–D are committed on branch `re-import`
(Phase E materialization in flight); Phase D of THIS plan assumes round-5's state is complete. The
"engine stays untouched" constraint was scoped to that UI rework — this plan deliberately adds engine
surface (result fields, file pass, apply generalization), all UI-free and never-throw per house style.
