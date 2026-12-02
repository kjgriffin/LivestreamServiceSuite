# Feature Implementation Plan — Iterative Re-Import of LSB Services

**Status:** Approved (open questions resolved 2026-11-05)
**Date:** 2026-11-05
**Owner:** (TBD)
**Applies to:** `LutheRun`, `SlideCreater`, `Xenon` (save format), `LutheRunTests`

---

## 1. Overview

Today, importing a Lutheran Service Bulletin (LSB) HTML export into SlideCreater is a **destructive, one-way** operation: `ClickImportService` calls `await NewProject()` first, then runs the LutheRun pipeline and overwrites the project. There is no way to re-run the import when the service HTML changes (hymn added, reading corrected, theme option changed) **without throwing away all manual edits** the user has made to the generated Xenon since the original import.

This feature adds an **iterative re-import** workflow:

1. The original import runs exactly as it does today, **plus** it now records a provenance "snapshot" of what was generated from which source element (stored with the project).
2. The user can later re-import (the same or a revised) LSB HTML. The pipeline re-runs **in parallel/in-memory**, producing fresh Xenon without touching the live project.
3. A **three-way diff** (original generated → current edited project text → new generated) classifies every element chunk and presents the differences in a diff-style UI.
4. The user reviews element-by-element (or in bulk), chooses to **adopt the new generation, keep their edits, or hand-merge**, and the merge is applied to the project with an asset-lifecycle pass and a pre-merge safety backup.

### Goals

- G1. Re-import never silently discards user edits.
- G2. Re-import works for **both** import targets: `main.xenon` and `LSBImport.xenon` (`ImportToNewFile` option).
- G3. Every generated line of Xenon is traceable to its `<LSBElement>` source (provenance), at element-chunk granularity.
- G4. The diff presentation shows *what changed in the source HTML*, *what changed in the options*, and *what changed in the generated Xenon*.
- G5. The core diff/merge engine is **UI-free and unit-testable** (lives in `LutheRun`, tested in `LutheRunTests`).
- G6. Idempotence: re-importing the *same* HTML with the *same* options produces an empty diff (zero changes to adopt).
- G7. Round-trip safety: the merged Xenon still compiles; a failed compile blocks the merge and offers rollback.

### Non-Goals

- NG1. Not a general-purpose version-control system — no per-line history, no branching, no remote sync.
- NG2. Not a diff of the *rendered slides*; we diff the **Xenon source text** (the compiler is deterministic given text + assets + macros).
- NG3. No re-merging of hand-written Xenon that was *never* produced by LutheRun (such chunks are treated as "user-owned, do not touch").
- NG4. No automatic asset *deletion* without explicit user confirmation (orphans are reported, never silently removed).
- NG5. No changes to the LutheRun parsing/serviceification logic itself (we reuse it as-is; only the generator gains provenance emission).
- NG6. Not in scope: re-import of projects that were imported by an *older* app version whose output format differs — v1 assumes the snapshot exists and matches the current generator. (See Open Questions.)

---

## 2. Current-State Analysis

### 2.1 The destructive import flow (what we are replacing)

`SlideCreater\MainWindow.xaml.cs`:

| Line | What happens |
|---|---|
| 1291 | `LSBImportOptions options = new LSBImportOptions();` — a **shared mutable instance** used by every import path |
| 1293 | `ClickImportService` — primary import entry |
| 1295 | `await NewProject();` — **wipes the current project** |
| 1302–1310 | Creates `LSBParser`, assigns `options`, resolves theme macros |
| 1311 | `await parser.ParseHTML(ofd.FileName);` |
| 1312 | `parser.Serviceify(options);` |
| 1318 | `parser.CompileToXenon();` → `parser.XenonText` |
| 1320 | `await parser.LoadWebAssets(_proj.CreateImageAsset);` — writes assets **directly into the project** |
| 1327–1336 | If `options.ImportToNewFile`: `AddXenonFileToProj("LSBImport.xenon", parser.XenonText)` else `_proj.SourceCode = parser.XenonText` + refresh/open editor |
| 1339–1342 | Appends `parser.ExtraFileContents` (common scripts etc.) |
| 2384 | `AddXenonFileToProj` — **skips** the write if the file already exists in `ExtraSourceFiles` |
| 1369 | `ClickImportServiceAdv` → `LSBImportWizardUI` (diagnostic HTML report, `LSBReCompiler.GenerateHTMLReport`) |

Notes:

- `AddXenonFileToProj`'s skip-if-exists guard means today's "re-import into new file" path is also effectively one-shot.
- `SourceEditorTabManager.RefreshAllTextViews()` (`SlideCreater\Controllers\SourceEditorTabManager.cs:100`) is the editor↔project sync point used after import; the merge path must use the same mechanism.
- There is **no undo stack** anywhere in SlideCreater (verified: no `Undo`/`UndoStack` symbols in the project).

### 2.2 Primitives we build on

| Primitive | Location | Reuse |
|---|---|---|
| Per-element generated code | `ParsedLSBElement.XenonCode` (`LutheRun\Parsers\DataModel\ParsedLSBElement.cs:17`) | Natural **chunk boundary** — each element is one diff unit |
| Human-readable provenance | `ParsedLSBElement.Generator` (line 16) | Copied into markers + snapshot |
| Source HTML refs | `ParsedLSBElement.SourceElements` (line 18), `ParentSourceElement` (19) | Snapshot `previewHtml` + source-diff side of UI |
| Element grouping | `ParsedLSBElement.Ancestory` (Guid, line 20) | Inference grouping shown in UI |
| Inference/filtering flags | `AddedByInference` (22), `FilterFromOutput` (21) | UI badges; diff classification context |
| Chunk model (unused by mainline) | `XenonChunkMappedToSource { Source, XenonCode, Generator }` (`LutheRun\Wizard\LSBReCompiler.cs:90`) | Adopt as the base type for our `ImportChunk` record |
| Per-element accumulation | `XenonGenerator.CompileToXenon` (`LutheRun\Generators\XenonGenerator.cs:188`) → `CompileToXenonMappedToSource` (line 212) | Hook point for **marker emission** |
| Asset callback | `LSBParser.LoadWebAssets(Action<Bitmap,string,string,string>)` (`LutheRun\Parsers\LSBParser.cs:647`) — `(bitmap, url, InferedName, group="LSB")` | Parallel re-import stages assets **in memory** instead of into the project |
| Asset naming | e.g. `Hymn_{Caption}_{index}_{elementID}` (`LutheRun\Elements\LSB\LSBElementHymn.cs:188`); `elementID` is a **static auto-increment, reset on each `ParseHTML`** (`LSBParser.cs:45–46, 89`) | Asset identity must be resolved **per chunk text**, not by global name |
| Options model | `LSBImportOptions` (~50 `[BoolSetting]` props, `ServiceThemeLib`, `Filter`, pilot maps) (`LutheRun\Parsers\LSBImportOptions.cs`) | Options **hash + per-setting diff** is a first-class input |
| Save format | `TrustySave` `.trusty.zip` with plain-JSON sidecars (`Xenon\SaveLoad\TrustySave.cs`) | Snapshot stored in-zip under the reserved `xtra/*` namespace, carried by `Project.ExtraMetadata` + an explicit `TrustySave` round-trip (mechanism A, §D3); keys `xtra/lsbimport.json`, `xtra/lsbimport-base.xenon` |
| Diagnostic report | `LSBReCompiler.GenerateHTMLReport` (`LutheRun\Wizard\LSBReCompiler.cs:16`) + `LSBImportWizardUI` | Reused for the "source HTML side" of the re-import UI |

### 2.3 Xenon language facts that make this safe

`Xenon\Compiler\Lexer.cs`:

- `SingleLineComment = "//"` (line 16), block comments `/* … */` (26–27), escaped comment `\/\/` (24).
- `StripComments` (line 185) removes all comments **before tokenization** → any `/// …` marker line is **invisible to the compiler** and cannot change slide output.
- `/// </MANUAL_UPDATE name='…'>` is already a generated-code convention (`Xenon\SaveLoad\TrustySave.cs:422`, `Xenon\Compiler\XMLErrorGenerator.cs:18`, `LutheRun\PrefabBlobs\*.txt`) → `///` markers fit the existing style and don't collide (our markers never start with `</MANUAL_UPDATE`).

Consequence: **provenance markers in the Xenon text are free** — zero compile impact, survive save/load verbatim, and give the diff engine its chunk boundaries *in the live (user-edited) text* without needing a sidecar index.

### 2.4 Concurrency facts

- `LSBParser` keeps per-instance state (`ServiceElements`, `XenonText`, `ExtraFileContents`) → run re-import on a **fresh instance**; it is a pure in-memory pipeline (parse → serviceify → compile → asset fetch), so it can run on a background `Task` while the UI stays responsive.
- `LSBParser.elementID` is a **static** counter shared across all instances. Two concurrent parses (e.g., user starts import while a re-import runs) would interleave IDs. Guard with a lock around the parse→compile sequence (§7, R7).
- `LSBImportOptions` is a shared mutable field in `MainWindow`. The re-import engine must **capture a snapshot copy** of the options at run start (also needed for the options hash) so later UI edits can't change a running pipeline.

---

## 3. Proposed Architecture

```
┌──────────────────────────────────────────────────────────────────────────────┐
│ SlideCreater (WPF)                                                           │
│                                                                              │
│  MainWindow ── "Re-Import LSB Service…" ──► ReImportController (new)         │
│                                              │                               │
│                                              ▼                               │
│                                  LSBReImportEngine (background Task)         │
│                                  ├─ load snapshot (lsbimport.json+base)      │
│                                  ├─ run pipeline (fresh LSBParser instance)  │
│                                  │    ParseHTML → Serviceify → CompileToXenon│
│                                  │    LoadWebAssets → in-memory staging dict │
│                                  └─ emit ReImportResult                      │
│                                              │                               │
│                                              ▼                               │
│                                  ReImportDiffUI (new window)                 │
│                                  ├─ Summary (counts, options diff, HTML diff)│
│                                  ├─ Element list (status cards)              │
│                                  ├─ 3-pane + hunk diff per element           │
│                                  ├─ Asset delta panel                        │
│                                  └─ Apply → MergeRunner                      │
└──────────────────────────────────────────────────────────────────────────────┘
                                    │
┌───────────────────────────────────┼──────────────────────────────────────────┐
│ LutheRun (UI-free, tested)          ▼                                        │
│  Provenance:     XenonMarkerWriter / XenonMarkerParser (new)                 │
│  Identity:       ElementFingerprinter (new)                                 │
│  Snapshot:       ImportSnapshot model + OptionsHasher (new)                  │
│  Diff:           ThreeWayChunkDiffer + ChunkAligner (LCS) (new)              │
│  Merge:          MergePlanner / MergeRunner / AssetDeltaResolver (new)       │
│  Engine:         ReImportResult, PipelineRunner (wraps LSBParser)           │
└──────────────────────────────────────────────────────────────────────────────┘
```

**Rule:** everything left of the `ReImportDiffUI` line is WPF-free and lives in `LutheRun` so `LutheRunTests` can cover it.

### 3.1 Data flow of one re-import

```
source.html (new)                lsbimport.json + lsbimport-base.xenon
      │                                    │
      ▼                                    ▼ (BASE)
[ fresh LSBParser run ]              current project target text (OURS)
      │                                    │
      ▼ (THEIRS)                           │
 new XenonText + staged assets + elements  │
      └──────────────┬─────────────────────┘
                     ▼
        ChunkAligner aligns BASE × OURS × THEIRS by element identity
                     ▼
        ThreeWayChunkDiffer classifies each chunk (§5.5)
                     ▼
        ReImportDiffReport  ──►  UI  ──►  user decisions
                     ▼
        MergeRunner: rebuild text, resolve assets, compile-check,
                     write project + new snapshot, backup + refresh
```

---

## 4. Design Decision Records

### D1 — Provenance markers: `///` comment lines in the Xenon text

> **SUPERSEDED by `element-tracking-v2.plan.md`.** v2 emits no in-source markers (G1 — default output is byte-identical to the legacy goldens). Chunk boundaries come from out-of-band tracking instead: the snapshot's unified `trackedUnits[]` index (`xtra/lsbimport.json`, schema v2) on the BASE side, the run's emission chunks on the NEW side, and the re-anchor engine against the live project files on the CURRENT side. The marker design below is retained for historical reference only; `XenonMarkerWriter`/`XenonMarkerParser` were deleted in element-tracking-v2 Phase E.

Each element chunk is wrapped in a start/end marker pair:

```xenon
/// @lsb-import v1 id="el-0007" type="LSBElementHymn" block="HYMN" order="12" inf="false" src="a1b2c3d4e5f60718" gen="HymnParser; (E) => E has <Caption>"
image "Hymn_491_O Lord_0_7"
#caption ...
/// @lsb-import /v1 id="el-0007"
```

Rules:

- **Marker grammar** (strict, machine-checked): `/// @lsb-import v1` | `/// @lsb-import /v1` followed by space-separated `key="value"` pairs. Keys on start markers: `id` (required), `type`, `block`, `order`, `inf` (inferred), `src` (first 16 hex chars of source-HTML fingerprint), `gen` (Generator string, quote-safe subset). End marker: `id` only.
- `gen` values are sanitized: quotes/newlines replaced; if longer than 120 chars, truncated to a hash. The full string lives in the snapshot, the marker only needs to be *parseable* and *stable*.
- **`/*` and `*/` must be stripped or escaped in every marker attribute value.** W0.1 spike finding: `StripComments` processes block comments *before* single-line comments (`Lexer.cs:185–266`), so a stray `/*` (or `*/`) inside a marker value would open/terminate a block comment and swallow real code that follows. Values are therefore restricted to an ASCII-safe subset: no quotes, no newlines, no `/*`, no `*/`.
- **Non-element regions** (header comment, seasonal `#var` macros, `#scope` open/close, `>>pilot{…}` flight-plan block, `MANUAL_UPDATE` boilerplate) get system region IDs: `sys:header`, `sys:seasonal`, `sys:pilot`, `sys:scope-open`, `sys:scope-close`, `sys:boilerplate:n`. These are diffed as chunks too (usually `UNCHANGED`/`GENERATED_UPDATED`), and a user-edited system region is a **flagged conflict** (see R5).
- Markers are **the source of truth for chunk boundaries in the live text**; the JSON snapshot is an *index* (id → fingerprint → base content hash). If a user manually deletes/edits markers, the parser degrades gracefully: unmarked text is treated as a single user-owned region (`sys:user`), never auto-replaced (§7 R2).
- Marker versioning: `v1` in the marker lets future parsers recognize unknown future versions and skip rather than corrupt.

**Why not an out-of-band line map?** Line numbers in the snapshot rot the moment the user edits; markers ride along with the text, survive copy/paste of chunks, and survive `TrustySave` round-trips for free. The JSON still stores line numbers — but only as a convenience hint for UI jump-to-position.

### D2 — Element identity across runs: fingerprints + alignment

`ElementOrder` is a per-run sequence number (unstable). `Ancestory` is a per-run Guid (unstable). We therefore define a **deterministic fingerprint** per element:

```
fingerprint = sha1(
    type.SimpleName
  + "|" + canonical(caption)          // element type's primary label, lowercased, punctuation-stripped
  + "|" + canonical(subcaption)
  + "|" + canonical(referenceOrTitle) // e.g. "491", "Psalm 23", sermon title
  + "|" + intraTypeIndex              // 0-based index among same-type elements in document order
)
```

`canonical()` = trim, collapse whitespace, lowercase, strip leading/trailing punctuation. The exact attribute set is taken from the element's existing public properties (each `ILSBElement` exposes caption/subcaption/etc.; the fingerprinter uses a small per-type mapping table — ~15 element types).

Identity resolution in the differ:

1. **Exact fingerprint match** between a BASE element and a THEIRS element → same element.
2. **Mismatch fallback:** sequence alignment (LCS over the fingerprint/type key sequence) with a similarity tie-breaker (normalized similarity ≥ 0.7 on chunk text, same `type` → treat as same element, flag `identityGuess=true`).
3. **Unmatched on either side** → `ADDED` (only in THEIRS) or `REMOVED` (only in BASE).

The fingerprint is stored in the snapshot, so identity survives across many re-import generations even as IDs change.

### D3 — Import snapshot: in-zip `xtra/*` entries via `Project.ExtraMetadata` (mechanism A)

**Storage mechanism (decided 2026-11-05, §10.7).** The snapshot rides inside the `.trusty.zip` as reserved `xtra/*` entries, carried by a new `Project.ExtraMetadata: Dictionary<string, string>` (values are base64-encoded byte strings) that `TrustySave` round-trips explicitly:

- `OpenTrustily` enumerates `xtra/*` entries and decodes them into `Project.ExtraMetadata`.
- `SaveTrustily` writes every `Project.ExtraMetadata` entry back as a `xtra/*` zip entry.
- SlideCreater registers exactly two keys: `xtra/lsbimport.json` and `xtra/lsbimport-base.xenon`.

**Why not plain "add a zip entry":**

- `TrustySave.OpenTrustily` reads entries by name only and never enumerates → unknown entries are safe **on load** (verified, R6).
- `TrustySave.SaveTrustily` (`TrustySave.cs:454–455`) creates a **fresh archive** (`FileMode.Create`) → every save would silently destroy in-zip snapshot entries *unless* TrustySave itself round-trips them. Hence the explicit round-trip.
- `Project` is **not** serialized whole — it persists via named entries (`sourcecode.txt`, `bmdconfig.json`, …) — so the `ExtraMetadata` round-trip is an explicit addition, not automatic.

**Blast radius:** `Xenon` is shared (IntegratedPresenter, Presenter, …). The load side is additive (unknown entries are already safe); the save side only writes back entries it read in. Old app builds that don't know about `xtra/*` drop them on save and degrade safely: the project still loads/compiles, and re-import is simply blocked (no snapshot — §10.5).

Keys are namespaced (`xtra/…`) so other future `ExtraMetadata` consumers can add their own entries without collision; SlideCreater owns the two `lsbimport` keys.

**`xtra/lsbimport.json`** (schema v1 — full spec in §6):

```json
{
  "$schema": "lsbimport/1",
  "formatVersion": 1,
  "importedAtUtc": "2026-11-05T14:30:00Z",
  "appVersion": "1.4.2",
  "sourceHtml": { "fileName": "2026-11-02-Sunday.html", "sha256": "…", "sizeBytes": 48211 },
  "options": { "sha256": "…", "settings": { "UseThemedHymns": true, "ImportToNewFile": true, "…": "…" } },
  "targetFile": "LSBImport.xenon",
  "elements": [
    {
      "id": "el-0007",
      "fingerprint": "9f86d081…",
      "type": "LSBElementHymn",
      "blockType": "HYMN",
      "elementOrder": 12,
      "addedByInference": false,
      "filteredFromOutput": false,
      "generator": "HymnParser; (E) => E has <Caption>",
      "sourceHtml": { "sha256": "…", "previewHtml": "<lsb-hymn>…</lsb-hymn>" },
      "baseChunk": { "lineCount": 47, "sha256": "…" },
      "assets": ["Hymn_491_O Lord_0_7", "Hymn_491_O Lord_1_7"]
    }
  ],
  "regions": [
    { "id": "sys:header",  "startLine": 1,  "endLine": 9,  "sha256": "…" },
    { "id": "sys:seasonal","startLine": 10, "endLine": 22, "sha256": "…" },
    { "id": "sys:pilot",   "startLine": 23, "endLine": 61, "sha256": "…" }
  ]
}
```

**`xtra/lsbimport-base.xenon`** — the **exact text** of the target file as generated (BASE side of the 3-way merge). Xenon service files are tens of KB; storing the base verbatim is simple, robust, and makes the merge independent of any reconstruction logic.

Options hash: reflect over `[BoolSetting]` properties (ordered by name) + `ServiceThemeLib`, `ServiceThemeLib_Anthems`, `Filter` settings, `PlannedCameras`; canonical JSON → SHA-256. `Macros` contribute only `count + sha256` (theme macro values are derived from the lib, and hashing the lib name covers them). `Pilot*Map` dictionaries excluded (operational, not generation-affecting — confirm in Phase 1).

### D4 — Parallel re-import engine

`ReImportController` (SlideCreater) orchestrates; `PipelineRunner` (LutheRun) executes:

1. **Guard:** project must contain a valid snapshot for the target file. If none → re-import is unavailable (entry disabled; §10.5 — no re-baseline path); the existing destructive import remains the only option.
2. **Options capture:** copy the shared `LSBImportOptions` (all `[BoolSetting]` props + `Filter` + theme libs) into an immutable `OptionsSnapshot`. UI lets the user toggle a few settings *for this run* before launching; the diff screen shows the options delta vs. the snapshot.
3. **Pipeline run** on a background `Task`, under the `LSBParser` static lock (R7):
   - fresh `LSBParser`; `ParseHTML(newHtmlPath)`; `Serviceify(capturedOptions)`; `CompileToXenon()`;
   - `LoadWebAssets` with a **staging callback**: `(bitmap, url, name, group) => staging[name] = (bitmap, url)` — **no project mutation**.
   - progress events: `Parsing / Serviceifying / Compiling / LoadingAssets(x/y) / Diffing`.
4. **Emit** `ReImportResult { baseText, currentText, newText, baseElements, newElements, stagedAssets, optionsSnapshot, optionsDelta, errors }`.
5. On pipeline failure (bad HTML, download failure): surface the error list; project untouched; user may retry with the previous HTML (still on disk in the snapshot's `fileName` + user file picker).

"Parallel" = concurrent with the user's work and with the live project state; the project is only mutated at the explicit Apply step.

### D5 — Three-way diff classification

Per aligned chunk (element or region), with BASE/OURS/THEIRS text:

| Classification | Condition | Default action |
|---|---|---|
| `UNCHANGED` | B == O == T | nothing |
| `GENERATED_UPDATED` | O == B, T ≠ B | **adopt new** |
| `USER_EDITED` | O ≠ B, T == B | **keep user** |
| `CONFLICT` | O ≠ B, T ≠ B, O ≠ T | **keep user**, show 3-pane/hunk diff, user may adopt new or hand-merge |
| `ADDED` | only in T (no base match) | **adopt** (insert at new position) |
| `REMOVED` | only in B (not in T), user did **not** edit it | **remove from project** (R2-6, 2026-11-17 — user feedback), flagged; user may keep |
| `USER_OWNED` | chunk has no markers (user-added text) | **never touched** |

Line-level: within a chunk, a Myers-style line diff (implement a small diff utility in LutheRun — no new NuGet dependency) produces hunks for display and for **hunk-level** adopt/keep decisions on `CONFLICT`/`GENERATED_UPDATED`. Default granularity is chunk-level; hunk-level is an advanced mode (checkbox "Decide per hunk").

Source-HTML side of the diff (G4): for aligned elements, compare `sourceHtml.previewHtml` (normalized) from base snapshot vs. new run → drives the UI's "why did this change?" column (e.g., "stanza text changed in source", "no source change — generator/options change").

### D6 — Merge-back, assets, safety

`MergeRunner` (LutheRun, pure function of `ReImportDiffReport` + user decisions + staged assets):

1. **Rebuild text** in THEIRS order: for each element, emit the adopted text (new / user / hand-merged) wrapped in **fresh markers** (new `id`s, same fingerprint). Unchanged/kept regions: emit base or current text as decided. User-owned unmarked regions: preserved verbatim at their aligned position (if alignment placed them between elements) — if a user-owned block sits *inside* a replaced chunk, the conflict UI must have offered "keep my block" (hand-merge path).
2. **Asset resolution** (`AssetDeltaResolver`):
   - `referenced(newFinalText)` = asset names extracted from the final text (`#litimage(name)`, `asset=("name", …)`, bare `name;` lines inside chunks, `image "name"`).
   - `added` = referenced − current project names → create from staged bitmaps (same code path as `Project.CreateImageAsset`, group `"LSB"`).
   - `replaced` = referenced ∩ current, content hash differs → replace bitmap, keep `Name`/`Id` so existing references stay valid.
   - `orphans` = current group-`LSB` names − referenced → **report only**; optional "delete N orphan assets" checkbox (explicit confirm; NG4).
3. **Compile check** (G7): run the existing Xenon compile over the merged project text (`XenonBuildService`, already used by SlideCreater). Errors → **abort before writing**, show errors, offer "revert decisions" or "edit manually". **Decision (2026-11-15, user-confirmed, implemented in `839b4b1`):** (a) the 3 pilot camera-preset "CCU Config doesn't contain" Errors (`PilotReportGenerator`) do **NOT** block — the pilot presets are legitimately unconfigured in most projects; `CompileGate.IsExemptPilotPresetError` demotes them to Warnings at triage so the gate passes (the other Error-level diagnostics — e.g. `Pilot Command Invalid Drive Speed (N) [n]` — still block); (b) when the gate DOES block, the user may override and force the apply — `ApplyAsync`'s `confirmOverride` callback (LAST param) is consulted only on block, and a `true` answer **continues the SAME run** to the write + snapshot (deliberately NOT a re-run — a re-run would re-capture the backup AFTER the asset mutation) → status `AppliedGateOverridden` (`Succeeded = true`, `Errors` empty, blocking diagnostics stay in `Gate.Blocking`, one note in `Warnings`); the captured backup remains the undo path either way; null/false/throwing callback → `AbortedCompileGate` exactly as before.
4. **Safety net** (no undo stack exists today): capture a **pre-merge backup** (target file text + `ExtraSourceFiles` snapshot + asset name→path list + `SourceCode` if target is main) into memory *and* to a file beside the project (`<project>.prereimport-backup.zip`) just before applying. Post-merge, expose **"Restore pre-reimport state"** for the session (re-applies backup, `MarkDirty()`). This satisfies the Architecture.md "Undo Support" requirement pragmatically.
5. **Write** to `_proj.SourceCode` (main) or `_proj.ExtraSourceFiles[targetFile]` (new code path that **replaces** existing entries — do not reuse the skip-if-exists `AddXenonFileToProj`); `MarkDirty()`; `RefreshAllTextViews()`; update asset panel; **write the new snapshot** (lsbimport.json + base) so the next re-import diffs against *this* merge.
6. **Post-merge report** window: what changed, orphans, backup location.

---

## 5. UI/UX Specification

### 5.1 Entry point

- New menu item under the existing import area: **"Re-Import LSB Service…"** (enabled only when the current project has a snapshot for its main file or an `LSB*.xenon` extra file).
- Sequence: file picker (pre-filled with snapshot's `sourceHtml.fileName` if on a local path) → options review panel (existing `[BoolSetting]` toggles; **delta vs. last import highlighted**) → **"Run re-import"** → progress bar with stage labels → diff window.
- Existing "Import Service…" (destructive) stays for fresh projects; when a project with a snapshot exists, its click handler offers "This will **discard** your project and edits — use Re-Import instead?" (confirm dialog; preserves today's behavior for explicit use).

### 5.2 Re-import diff window (`LSBReImportDiffUI`)

Layout (three zones):

1. **Summary bar:** `N elements: x unchanged · y updated · z conflicts · a added · r removed` + `options: k changed` + `source HTML: changed|identical (sha)` + buttons: `Apply defaults…` · `Apply selection…` · `Export report (HTML)` · `Cancel`.
2. **Element list (left):** one row per element in new order — status badge, type icon, caption, source-change indicator (✎ source / ⚙ generator / ✓ same). Click → detail. Filter: `All | Conflicts | Updated | Added | Removed`.
3. **Detail (right):**
   - **Headers:** element meta (type, block, inferred?, generator string, source preview HTML rendered via the existing `LSBReCompiler` HTML machinery).
   - **Diff view:** 3-pane (BASE | CURRENT | NEW) with synced scroll, plus a **unified hunk view** with `+/-` coloring and per-hunk adopt/keep checkboxes (advanced mode). For `ADDED`: 2-pane (— | NEW). For `REMOVED`: 2-pane (BASE | —) with "Remove from project" checkbox (default **on** after R2-6 — a user-edited dropped element is a CONFLICT instead, and its controls include the same checkbox, default off). **R2-4 (2026-11-17): the panes are scrollable (bounded Star row), with a progressive context window of ±10 around each change run (header buttons `[-10] value [+10]`); scroll is per-pane rather than synced. **R2-2 (2026-11-17): a modified line is highlighted at character level (only the changed region tinted green, via the pure `CharDiff` engine utility) instead of the whole line; pure add/delete lines keep whole-line coloring.**
   - **Assets delta:** thumbnails of added/changed/removed asset names for this element. **R2-3 (2026-11-17): the flaky 300ms hover preview is gone — hovering a thumbnail shows a magnifying-glass cursor (generated `Cursors\magnifier.cur` WPF resource, `Cursors.Hand` fallback), and clicking opens one shared non-modal preview window (`Owner = this`, 700×560 default, resizable) with the asset name + image; re-click / Esc / X / element switch dismisses it; `?` placeholders get neither.**
   - **Decision controls:** `Adopt new` · `Keep mine` · `Hand-merge…` (opens the hunk view with pre-filled merge buffer) — pre-set per default action in §D5.

### 5.3 Behavior rules

- **Apply** is two-step: `Apply…` shows the compile-check result + final asset delta → `Confirm merge`. Cancel at any point before confirm leaves the project byte-identical.
- After merge: editor tab refreshed, asset panel updated, status bar shows "Re-import applied · backup: … · [Undo re-import]".
- The HTML report export reuses `LSBImportWizardUI`'s rendering (`GenerateHTMLReport`) for offline review.
- Keyboard: `↑/↓` navigate elements, `A` adopt new, `K` keep, `H` hand-merge. (Nice-to-have, Phase 5.)

---

## 6. Data Format Specifications

### 6.1 Marker grammar (normative)

> **SUPERSEDED by `element-tracking-v2.plan.md`.** v2 has no in-source markers, so this grammar is implemented and enforced nowhere; it is retained for historical reference only. The normative v2 data format is the schema-2 snapshot (`$schema lsbimport/2`) with its unified `trackedUnits[]` index — see element-tracking-v2.plan.md §D3/§D6.

```abnf
marker        = start-marker / end-marker
start-marker  = "/// @lsb-import" SP "v1" SP 1*attr
end-marker    = "/// @lsb-import" SP "/v1" SP attr-id
attr          = attr-id / attr-kv
attr-id       = "id" "=" DQUOTE id-value DQUOTE
attr-kv       = key "=" DQUOTE value DQUOTE
key           = %x61-5A ; single-lowercase tokens: type, block, order, inf, src, gen
id-value      = "el-" 4*4HEXDIGIT / "sys:" 1*8(ALPHA / "-")
```

- Parsers must accept trailing whitespace, CRLF/LF, and **ignore** (not fail on) unknown attributes (forward compat).
- A start marker without its matching end marker: the chunk extends to the next start marker or EOF, flagged `malformed` in the report (UI shows a warning chip; never auto-merged).
- Emitters always place markers on their own lines, no leading indentation, ASCII only.
- Attribute values (emitted) are sanitized per §D1: no quotes, no newlines, and **no `/*` or `*/`** (block-comment precedence in `StripComments` makes those tokens dangerous inside a marker line).

### 6.2 `xtra/lsbimport.json` (normative core)

- `formatVersion`: integer; readers must refuse (with a clear message) versions they don't implement.
- `elements[]` order == document order == marker order in `lsbimport-base.xenon`.
- `elements[].id` == marker `id` == `baseChunk` key. `fingerprint` per §D2.
- `regions[]` == system chunks (no `type`); `startLine/endLine` are 1-based inclusive line numbers *in the base file* (UI hint only).
- All hashes: SHA-256 hex lowercase, UTF-8 encoded.
- `previewHtml`: the element's source outer HTML, truncated to 4 KB (display only; `sha256` is the identity signal).
- Files that must **not** be written: when `formatVersion` bumps, old entries are left in place (readers of old versions ignore them).

### 6.3 Options snapshot (for the diff)

`OptionsSnapshot { settings: Dictionary<string,bool> (BoolSetting props, name-ordered), serviceThemeLib, serviceThemeLibAnthems, filter: Dictionary<string,bool>, plannedCameras: Dictionary<string,bool>, macroLibCount }` → `sha256` of its canonical JSON. `optionsDelta` = per-setting `(last, current)` pairs where values differ, precomputed by the engine for the UI.

---

## 7. Risks & Mitigations

| # | Risk | Likelihood | Impact | Mitigation |
|---|---|---|---|---|
| R1 | **Fingerprint mismatch** (caption edited in source HTML, e.g. "O Lord" → "O Lord, our God") breaks element identity → false ADDED+REMOVED | Med | High | LCS alignment + similarity tie-break (§D2); UI labels guessed matches `identityGuess` so user can un-associate; "match manually" escape hatch (Phase 4) |
| R2 | **User deleted/mangled markers** → chunk boundaries lost | Low | High | Marker parser degrades to `sys:user` regions (never auto-replaced); report shows `malformed` warning; merge keeps unmarked text verbatim |
| R3 | **Generator output drift** between app versions (same input → different text) makes BASE≠THEIRS everywhere | Med | Med | Snapshot stores `appVersion`; diff UI shows "generator version differs" banner; defaults unchanged (conflict → keep user) |
| R4 | **Asset name instability** (`elementID` shifts when service composition changes) → orphan/replace misclassification | Med | Med | Asset delta computed from **referenced names in final text** vs. project, not from snapshot lists; replace-by-name keeps `ProjectAsset.Id` stable |
| R5 | **User edits inside a system region** (e.g. hand-tuned pilot camera block) | Med | Med | System regions are diffed like elements; `USER_EDITED`/`CONFLICT` defaults protect them; pilot block gets its own status card |
| R6 | **Old TrustySave readers** choke on new zip entries, or a save silently drops them | Low | Med | Load side verified: `OpenTrustily` reads by name only and ignores unknown entries. Save side: `SaveTrustily` rewrites a fresh archive and would drop `xtra/*` — handled by mechanism A (explicit `ExtraMetadata` round-trip in `TrustySave`, §D3). Old builds degrade to re-import-blocked, not corruption. |
| R7 | **Static `LSBParser.elementID` race** if two pipeline runs overlap | Low | Med | Single global lock around `ParseHTML→CompileToXenon→LoadWebAssets`; re-import engine serializes runs (one at a time per process) |
| R8 | **Web asset download failures** during re-import (hymn images) | Med | Med | Staging reports per-image failures; element marked `assets-degraded`; merge can proceed with existing project assets (name match) — never a hard fail |
| R9 | **Merge produces non-compiling Xenon** (e.g. adopted new chunk references a missing macro) | Low | High | Mandatory compile-check gate before write (§D6.3); rollback = backup restore; no partial writes; (2026-11-15) pilot preset-undefined Errors exempt from blocking (demoted to Warnings); a blocking gate may be user-overridden to force the apply (in-run continuation, not a re-run; the captured backup remains the undo path → `AppliedGateOverridden`) |
| R10 | **Shared `options` object mutated mid-run** (user flips a checkbox in another window) | Low | Low | Immutable `OptionsSnapshot` captured at run start (§D4.2) |
| R11 | **Scope creep** into hand-merge editor | — | Med | v1 hand-merge = hunk adopt/keep only (checkboxes over the diff), not a full editor; full editor explicitly out of scope |

---

## 8. Testing Strategy

### 8.1 Unit tests — `LutheRunTests` (MSTest, existing project)

New fixture set: 2–3 representative LSB HTML files checked in under `LutheRunTests\fixtures\` (a full Sunday service incl. hymns/creeds/sermon; a variant with one hymn added and one reading text changed; a minimal 3-element service). *(No HTML fixtures exist in the repo today — creating them is work item W1.3.)*

| Area | Tests |
|---|---|
| Marker emit/parse | Round-trip: emit → parse → identical chunk set; CRLF/LF; unknown attr ignored; malformed (missing end) → flagged, no crash; `\/` escaped-comment non-collision |
| Fingerprint | Stability across two identical runs; changes exactly when the mapped attribute changes; intra-type index shifts on insertion |
| Alignment | LCS on reordered elements; similarity tie-break; no-false-positive on same-type distinct elements |
| Classifier | All 7 classifications with synthetic B/O/T triples (table-driven) |
| Options hash | Determinism; flips exactly when one `[BoolSetting]` flips; excludes maps per spec |
| Merge | Golden tests: fixture HTML × (same input → empty diff / input+edit → keep user / input+option → adopt) → expected merged text; marker refresh on merge; user-owned region preserved verbatim |
| Assets | Name extraction regex vs. real generated text (`#litimage`, `asset=(…)`, bare `name;`); added/replaced/orphan classification; replace keeps `Id` |
| Engine | Idempotence (G6): import → re-import same HTML+options → `ReImportDiffReport` all-`UNCHANGED`; pipeline failure leaves no project mutation (mock/stub asset callback) |
| Compile gate | Merged text from each golden scenario compiles clean under `Xenon` compiler (reuse existing compiler entry used by SlideCreater); (2026-11-15) the 3 pilot "CCU Config doesn't contain" Errors are exempt → demoted to Warnings → gate passes (contrast: `Pilot Command Invalid Drive Speed (N)` still blocks); `confirmOverride` callback: accept → `AppliedGateOverridden` (write + snapshot ran, `Errors` empty, blocking diagnostics retained in `Gate.Blocking`), decline/throw → `AbortedCompileGate` (a throw is a "no override", never an exception), passing gate → callback never consulted |

### 8.2 Integration / manual (SlideCreater — WPF not unit-tested)

Documented manual matrix (`SlideCreater\Docs\reimport-manual-tests.md`): fresh import → edit 2 hymn captions → re-import revised HTML → verify defaults; conflict hand-merge; orphan asset report; backup restore; `ImportToNewFile=true` and `=false` variants; compile-error rollback; re-import entry disabled on a project with no snapshot (§10.5); options pre-warning shown for element-count-changing settings (§10.3).

### 8.3 Regression

- Existing `LutheRunTests` must stay green (generator changes are additive: marker emission is a new code path selected by an `EmitProvenance` flag defaulting on for imports; legacy behavior available for A/B).
- `XMLErrorGenerator`'s `MANUAL_UPDATE` regex unaffected (marker prefix differs — covered by a dedicated test).

---

## 9. Phased Implementation Plan

Effort: S ≤ 1 dev-day, M ≈ 2–3, L ≈ 4–6 (single experienced dev; UI phases assume WPF familiarity).

### Phase 0 — Foundations (W0–W1)
| ID | Work item | Size | Deps |
|---|---|---|---|
| W0.1 | Spike: `TrustySave` entry handling verified by code review (load ignores unknown entries; save is destructive → mechanism A). Verify `/// @lsb-import` lines pass the compiler untouched in a real build via a `LutheRunTests` spike test (R6) | S | — |
| W0.2 | `LutheRun\ReImport\` folder + types skeleton (`ImportChunk`, `ImportSnapshot`, `ReImportResult`) | S | — |
| W0.3 | Decide marker prefix final form against `MANUAL_UPDATE` tooling; add to both Architecture.md docs | S | W0.1 |
| W1.1 | **`XenonMarkerWriter`** — hook into `XenonGenerator.CompileToXenonMappedToSource` to wrap each element's `XenonCode` + system regions; `EmitProvenance` flag | M | W0.2 |
| W1.2 | **`XenonMarkerParser`** — chunk extraction from arbitrary (possibly user-edited) text, incl. malformed handling (R2) | M | W0.3 |
| W1.3 | Test fixtures: 3 LSB HTML files + expected golden Xenon outputs (via existing pipeline) | M | — |
| W1.4 | Marker emit/parse round-trip + malformed tests | S | W1.1–W1.3 |
| **Exit gate** | Fresh import produces markered text that compiles identically (slide output byte-identical modulo comments) | | |

### Phase 1 — Identity & snapshot (W2)
| ID | Work item | Size | Deps |
|---|---|---|---|
| W2.1 | `ElementFingerprinter` + per-type attribute map | M | W1.1 |
| W2.2 | `OptionsSnapshot`/`OptionsHasher` (reflection over `[BoolSetting]`) + delta computation | S | W0.2 |
| W2.3 | `ImportSnapshot` writer: `xtra/lsbimport.json` + `xtra/lsbimport-base.xenon` via `Project.ExtraMetadata` + `TrustySave` round-trip (touchpoints `Xenon\SlideAssembly\Project.cs`, `Xenon\SaveLoad\TrustySave.cs`); reader with version check | M | W2.1–W2.2 |
| W2.4 | Wire snapshot write into `ClickImportService` (both target modes) | S | W2.3 |
| W2.5 | Tests: fingerprint stability, options hash, snapshot round-trip, idempotence G6 | M | W2.1–W2.4 |
| **Exit gate** | Import → save → load → snapshot intact; re-run pipeline → fingerprint matches 100% on fixture | | |

### Phase 2 — Diff engine (W3)
| ID | Work item | Size | Deps |
|---|---|---|---|
| W3.1 | `ChunkAligner` (fingerprint match → LCS fallback → similarity tie-break) | M | W2.1 |
| W3.2 | `ThreeWayChunkDiffer` (7-class classifier + line-level hunks via small Myers utility) | L | W3.1 |
| W3.3 | `AssetDeltaResolver` (name extraction, added/replaced/orphan) | M | W1.2 |
| W3.4 | `PipelineRunner` (fresh `LSBParser`, static lock R7, in-memory asset staging R8, progress events, options capture R10) | M | W0.2 |
| W3.5 | `ReImportDiffReport` assembly + full engine test suite (classifier table, alignment, golden merges) | M | W3.1–W3.4 |
| **Exit gate** | All §8.1 unit tests green on fixtures; zero WPF dependencies in `LutheRun\ReImport` | | |

### Phase 3 — Merge & safety (W4)
| ID | Work item | Size | Deps |
|---|---|---|---|
| W4.1 | `MergeRunner` (text rebuild in new order, marker refresh, user-owned preservation) | M | W3.2 |
| W4.2 | Project write path: replace-in-`ExtraSourceFiles` semantics, `MarkDirty`, `RefreshAllTextViews` (SlideCreater glue) | S | W4.1 |
| W4.3 | Pre-merge backup + "Restore pre-reimport state" (session-scoped) | M | W4.2 |
| W4.4 | Compile-check gate + rollback path | M | W4.2 |
| W4.5 | Asset apply: add/replace via `Project.CreateImageAsset` path, orphan report only (NG4) | M | W3.3, W4.1 |
| W4.6 | Post-merge snapshot rewrite (next BASE) | S | W4.1 |
| **Exit gate** | End-to-end headless scenario (engine + fake project) passes; compile gate blocks a sabotaged merge; restore returns project byte-identical | | |

### Phase 4 — UI (W5–W6)
| ID | Work item | Size | Deps |
|---|---|---|---|
| W5.1 | `ReImportController` + menu entry (snapshot guard, §10.5) + options-delta review panel with element-count pre-warning (§10.3) + progress | M | W3.4 |
| W5.2 | `LSBReImportDiffUI` shell: summary bar, element list, status badges, filters | M | W5.1 |
| W5.3 | Detail pane: 3-pane synced diff + hunk checkboxes (advanced mode) | L | W5.2 |
| W5.4 | Asset delta panel w/ thumbnails; source-preview HTML pane (reuse `LSBReCompiler`) | M | W5.2 |
| W5.5 | Apply flow: two-step confirm, compile result display, post-merge report, Undo link | M | W4.3–W4.5, W5.2 |
| W5.6 | Manual test matrix execution + fixes | M | W5.5 |
| **Exit gate** | Full manual matrix (§8.2) passes on a real service file, both target modes | | |

### Phase 5 — Polish (W7, optional)
Keyboard navigation, HTML report export, "match manually" for identity guesses (R1), per-hunk hand-merge buffer improvements, settings to tune similarity threshold, telemetry-less diagnostics dump on failure.

**Critical path:** W0.1 → W1.1 → W1.2 → W2.1 → W3.1 → W3.2 → W4.1 → W4.4 → W5.5.
**Parallelizable:** W1.3/W2.2/W3.3 early; UI shell (W5.1–W5.2) can start against a mocked `ReImportDiffReport` once Phase 2 types are frozen.

---

## 10. Decisions (resolved 2026-11-05)

1. **Multi-generation history: no for v1.** The snapshot is overwritten each merge (BASE = last merge). The zip layout leaves the door open for a future history feature (NG1).
2. **User-owned region placement: confirmed.** Unmarked text is preserved verbatim at its aligned position (see §D6.1).
3. **Options that change element *count*: pre-warn.** The options review panel flags "k options changed that add/remove elements" with the setting names before the pipeline launches (added to W5.1 scope).
4. **Replaced asset images: backup-only for v1.** Old bitmaps live only in `<project>.prereimport-backup.zip`; no "restore previous image" action (NG4 spirit).
5. **Old-version projects (no snapshot): re-import is blocked.** The "Re-Import LSB Service…" entry is disabled and the only path is the existing destructive import — **no re-baseline flow is built**. This matches §5.1 (entry enabled only when a snapshot exists) and §D4.1 (guard).
6. **Themed-block changes: confirmed automatic.** The content-based classifier surfaces user-edited themed blocks as `CONFLICT` (not `GENERATED_UPDATED`); the UI adds a "generator/options change" note (see §5.2 detail header).
7. **Snapshot storage: TrustySave `ExtraMetadata` (mechanism A, 2026-11-05).** The snapshot lives in-zip as reserved `xtra/*` entries, carried by a new `Project.ExtraMetadata: Dictionary<string,string>` (base64 values) that `TrustySave` round-trips on load and save (see §D3). Plain "add a zip entry" was rejected because `SaveTrustily` rewrites a fresh archive and would silently drop them; old builds degrade safely to re-import-blocked (§10.5).

---

## Appendix A — File map (planned additions)

| New file | Project | Responsibility |
|---|---|---|
| `ReImport/XenonMarkerWriter.cs` | LutheRun | Emit start/end markers around element + system chunks |
| `ReImport/XenonMarkerParser.cs` | LutheRun | Extract chunks from arbitrary Xenon text (incl. malformed) |
| `ReImport/ElementFingerprinter.cs` | LutheRun | Deterministic cross-run element identity |
| `ReImport/OptionsSnapshot.cs` | LutheRun | `[BoolSetting]` capture, hashing, delta |
| `ReImport/ImportSnapshot.cs` | LutheRun | `xtra/lsbimport.json` + `xtra/lsbimport-base.xenon` read/write (via `Project.ExtraMetadata`) |
| `ReImport/ChunkAligner.cs` | LutheRun | BASE×THEIRS alignment (fingerprint + LCS + similarity) |
| `ReImport/ThreeWayChunkDiffer.cs` | LutheRun | 7-class classification + hunk diff |
| `ReImport/AssetDeltaResolver.cs` | LutheRun | Asset name extraction & add/replace/orphan |
| `ReImport/PipelineRunner.cs` | LutheRun | Parallel pipeline execution + asset staging |
| `ReImport/MergeRunner.cs` | LutheRun | Text rebuild + decisions → final text/asset ops |
| `ReImport/ReImportResult.cs`, `ReImportDiffReport.cs` | LutheRun | DTOs crossing the UI boundary |
| `Project.cs` (modified) | Xenon | New `ExtraMetadata: Dictionary<string,string>` (base64 values) carrying `xtra/*` entries |
| `TrustySave.cs` (modified) | Xenon | `xtra/*` entry round-trip in `OpenTrustily`/`SaveTrustily` (mechanism A) |
| `ReImportController.cs` | SlideCreater | Orchestration, backup, project glue |
| `LSBReImportDiffUI.xaml(.cs)` | SlideCreater | Diff review window |
| `LutheRunTests\ReImport\*.cs` + `fixtures\` | LutheRunTests | §8.1 suite |

## Appendix B — Verified references (for implementers)

- Destructive flow: `SlideCreater\MainWindow.xaml.cs:1293–1344`, shared options at `:1291`, `AddXenonFileToProj` skip-guard at `:2384–2398`
- Editor sync: `SlideCreater\Controllers\SourceEditorTabManager.cs:100` (`RefreshAllTextViews`)
- Pipeline: `LutheRun\Parsers\LSBParser.cs:641–673` (`CompileToXenon`, `LoadWebAssets`, `LoadAssetsForElement`), static `elementID` at `:45–46, 89`
- Generator hook: `LutheRun\Generators\XenonGenerator.cs:188, 212`
- Carrier model: `LutheRun\Parsers\DataModel\ParsedLSBElement.cs`
- Chunk model precedent: `LutheRun\Wizard\LSBReCompiler.cs:90–96`
- Comment safety: `Xenon\Compiler\Lexer.cs:16–27, 185–266`; `MANUAL_UPDATE` convention: `Xenon\SaveLoad\TrustySave.cs:422`, `Xenon\Compiler\XMLErrorGenerator.cs:18`
- Options: `LutheRun\Parsers\LSBImportOptions.cs:10–175`
- Save format: `Xenon\SaveLoad\TrustySave.cs` (`OpenTrustily :31–234` — name-based reads, `new Project(true, false) :33`; `SaveTrustily :445–608` — fresh archive `:454–455`); assets: `Xenon\AssetManagment\ProjectAsset.cs`
- Asset naming: `LutheRun\Elements\LSB\LSBElementHymn.cs:188`
- Docs to update: `LutheRun\Architecture.md`, `SlideCreater\Architecture.md:601–746`
