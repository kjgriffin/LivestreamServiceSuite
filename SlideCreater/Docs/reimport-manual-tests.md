# Re-Import LSB Service — Manual Test Matrix

**Work item:** W5.6 — `feature-implementation-plan.md` row :487 (the "documented manual matrix" deliverable, plan §8.2 row :423); this revision covers **W5.2** (the diff-window shell — plan row :483, spec §5.2) which now sits in the apply flow between the engine run and the two-step confirm.
**Gate role:** Phase 4 exit gate. The WPF glue (`MainWindow.xaml.cs` re-import section + `LSBReImportDiffUI` + `ReImportResultWindow`) has been **built but never executed** — WPF cannot run headless, so this matrix *is* the execution verification. Every case below must PASS (or be SKIPPED with a reason recorded) before Phase 4 closes.
**Written:** 2026-11-14, against the verified code state of that date (all quoted strings taken verbatim from the glue/codec/diff-window/result-window code; revised 2026-11-14 for the W5.2 diff window in the flow).
**Fill in:** the Results log at the bottom. One row per case: PASS / FAIL / SKIP, date, notes (actual strings observed when something differed).

---

## 1. Setup

1. **Build** (from the repo root):
   ```
   dotnet build LSBgenerator.sln
   ```
   Expect **0 errors**. Two pre-existing warnings are known and fine: `CS4014` and `CS0168` (both in `MainWindow.xaml.cs` — the line numbers shift as the glue is refactored; what matters is that these are the **only** `MainWindow.xaml.cs` warnings). **Any other warning from the ReImport/SlideCreater files is a FAIL of the build check.**
2. **Run the app:**
   ```
   dotnet run --project SlideCreater\SlideCreater.csproj
   ```
   (WinExe, `net9.0-windows`; a desktop session is required.)
3. **Fixtures** (hermetic, text-only — no image hymns):
   - `LutheRunTests\ReImport\Fixtures\fixture1-full-service.html`
   - `LutheRunTests\ReImport\Fixtures\fixture2-variant-service.html`
   - `LutheRunTests\ReImport\Fixtures\fixture3-minimal-service.html`
4. **Test workspace:** create a folder, e.g. `C:\reimport-matrix\`, for project files (`File → Save As`) and the pre/post byte-capture copies.
5. **Menus used:**
   - `Import → Import from LSB Service` — the plain import. **Destructive:** it starts a fresh project first (`NewProject()`), discarding the current one.
   - `Import → Re-Import LSB Service…` — the feature under test.
   - `Import → Import Options...` — checkbox list titled **"Import Behaviour"** (top-level import options; includes **`ImportToNewFile`, default ON**).
   - `Import → Filter Elements...` — checkbox list titled **"Filter Import Elements"** (the `Filter.*` element-type toggles: `Liturgy`, `ResponsiveLiturgy`, `SungLiturgy`, `Reading`, `ComplexReading`, `ScriptWrapper`, `Caption`, `Heading`, `Introit`, `Hymn`, `Prefab`, `ExternalPrefab`, `ContentFromUnknown`, `Unknown`, `Acknowledgments`).

### Fixture contents (what the default options import)

| Fixture | Elements after import |
|---|---|
| **fixture1** | opening hymn **"Great Is Thy Faithfulness"** · responsive reading **1 Corinthians 13:1–8** · Nicene Creed (prefab) · sermon caption ("Sermon" / "The Love of God") · closing hymn **"A Mighty Fortress Is Our God"**. (The title/date captions are consumed by `UseCopyTitle`; the `<acknowledgments>` block is filtered out by default.) |
| **fixture2** | Same shape **plus**: reading changed to **Isaiah 55:6–9** (different responsorial text) · **new hymn "Be Thou My Vision" added after the creed** · sermon subcaption changed to **"Seek the Lord"**. Both fixture1 hymns are byte-identical in fixture2. |
| **fixture3** | A minimal 3-element service (not used by the matrix cases; available for ad-hoc checks). |

### What happens after the engine run succeeds (review + apply pipeline)

`diff window (W5.2, non-modal) → Apply defaults… → step-1 confirm (Apply…) → step-2 confirm (Confirm merge) → Merge → Backup (in-memory + zip) → Asset-apply (degrade-only) → Compile gate → Write → Post-merge snapshot`
- The **only** mutation point is `ApplyAsync`; every cancel path (picker, diff window, step 1, step 2) leaves the project untouched.
- The **diff window** is the W5.2 shell: summary bar (element counts / options delta / source-HTML identity), the element list with the `All | Conflicts | Updated | Added | Removed` filter, and the four-button row. `Apply selection…` is **disabled** in v1 (decisions are the classification defaults — per-element decisions arrive with W5.3). `Export report (HTML)` writes a self-contained HTML snapshot of the report and never touches the project.
- The **post-merge snapshot re-baselines BASE to the merged text** (plan §10 decision 1, "BASE = last merge") — this is what R6b verifies.
- Undo = re-apply the captured pre-merge backup (`RestorePreImportState`), then refresh editor tabs + asset panel. Undo does **not** restore replaced image *bytes* — the zip beside the project is the only v1 copy of those (plan §10 decision 4).

---

## 2. Reading conventions

- **Quoted strings are exact.** Compare title, body, icon, and buttons. (Titles/bodies use the typographic em-dash `—` and `·` separators as quoted.)
- **Count caveat (important):** the step-1/result-window element counts count **chunks**, and the chunk stream includes **`sys:*` generator region chunks** as well as the `el-*` element chunks. Do **not** assert exact numbers like "5 unchanged". Assert the *relationships* stated per case (e.g. "edited = 2", "conflicts = 0", "added ≥ 1"). If an unexpected non-zero appears, inspect the entry text: `sys:*` entries are generator-driven and are the usual source of such deltas.
- **Classification reference** (B = snapshot BASE, O = current project text, T = new import; the v1 decision is fixed — there is no per-chunk UI in v1):

  | Situation | Classification | v1 decision |
  |---|---|---|
  | B==O and T==B | UNCHANGED | no-op |
  | B==O and T≠B | GENERATED_UPDATED | adopt new |
  | B≠O and T==B | **USER_EDITED** | **keep current (user edit preserved)** |
  | B≠O and O==T | GENERATED_UPDATED | adopt new (text identical anyway) |
  | B≠O, T≠B, O≠T | CONFLICT | keep current (hand-merge UI deferred — W5.3/W5.4) |
  | no O, T==B | USER_EDITED | keep current |
  | no O, T≠B | CONFLICT | keep current |
  | element only in T | ADDED | adopt new |
  | element only in B/O | REMOVED | keep current (not removed) |
  | any malformed chunk | (forced) | keep current — never auto-merge |

- **Diff window (W5.2)** — title **`Re-Import LSB Service — Diff`**, non-modal, main window stays usable. Appears after the engine run succeeds, **before** any confirm dialog. Contents (all built from the same `ReImportDiffReport` the step-1 dialog and result window use — the numbers must agree across all three):
  - **Summary bar (exact shape):** `{N} elements: {x} unchanged · {y} updated · {z} edited · {c} conflicts · {a} added · {r} removed` (plus ` · {k} user-owned` only when k > 0), then `Options: no changes` or `Options: {k} changed` (one indented `name: previous → current` line per changed setting), then `Source HTML: changed since the import` | `Source HTML: identical to the import` (plus ` (sha <first 12 hex>… → <first 12 hex>…)` when both shas are stored).
  - **Element list:** one row per aligned chunk — element chunks + `sys:*` regions + unmarked user text — in new (THEIRS) document order, then REMOVED, then USER_OWNED. Each row: a classification badge (`UNCHANGED` · `GENERATED_UPDATED` · `USER_EDITED` · `CONFLICT` · `ADDED` · `REMOVED` · `USER_OWNED`), a caption (first non-comment line of the chunk's code, ~60 chars; falls back to the element type, then the id), a meta line (type · block · `inferred` · `malformed (never auto-merged)` · `identity guess`, as present), and the source indicator: **`✓ same`** (UNCHANGED) · **`⚙ generator`** (changed, no source change) · **`✎ source`** (changed, source changed) · **`— user text`** (USER_OWNED). The indicator reflects the *source* state, not the change's cause: a USER_EDITED row whose source HTML is unchanged (the usual case for pure user edits) shows `⚙ generator` with the change-reason `No source change — generator/options change`.
  - **Filter (exact set):** `All` | `Conflicts` | `Updated` | `Added` | `Removed` — Conflicts = CONFLICT rows only; Updated = GENERATED_UPDATED only; Added = ADDED only; Removed = REMOVED only; USER_EDITED and USER_OWNED rows appear under `All` only. A `n of m shown` count sits beside the filter.
  - **Button row (exact labels):** `Apply defaults…` (enabled) · `Apply selection…` (**disabled** — tooltip: `Per-element decisions arrive with W5.3 — v1 applies the classification defaults for every element`) · `Export report (HTML)` · `Cancel`.
  - **`Apply defaults…`** closes the window, then the step-1/step-2 confirms and the apply run. **Cancel / window X / Esc** closes the window and applies nothing — the project stays byte-identical.
  - **`Export report (HTML)`** opens a save dialog (title `Export re-import diff report (HTML)`, default filename `reimport-diff-report.html`, filter `HTML report (*.html)`) and writes a self-contained HTML rendering of the summary, options delta, element table (badge · type · caption · source indicator · change reason) and assets. Success box: title **`Re-Import LSB Service — Report exported`**. Export never modifies the project.
  - **Detail zone (right):** read-only metadata for the selected row (id, type, block, order, inferred, marked, malformed, generator, fingerprint, line range, change reason, v1 decision) plus a note that the 3-pane diff and the asset panel arrive with W5.3 / W5.4.
- **Result window** (non-modal; the main window stays usable): sections appear in this order — status line, then **Errors** (if any), **Elements** (count line + `Source HTML:` line), **Options (N changed)** (if any), **Assets**, **Compile gate** (success runs only), **Backup**, **Warnings** (if any); then the **Undo** / **Close** buttons. Undo is enabled only when a backup was captured; it is invoked at most once and closes the window.
- **Status lines (exact):**
  - `Applied — the merge is in the project`
  - `Not applied — the merge step failed (nothing was modified)`
  - `Not applied — the pre-merge backup could not be captured (nothing was modified)`
  - `Not applied — the compile gate blocked the merge (no partial writes)`
  - `Not applied — the write-back step failed`
  - `Not run`
- **Undo button tooltip:** enabled → `Restore the project to its state before this re-import`; disabled → `No backup was captured for this run — there is nothing to undo`.
- **Backup zip path rule:** `<project file>.prereimport-backup.zip` (e.g. `C:\reimport-matrix\main-mode.xenon.prereimport-backup.zip`).

---

## 3. Cases

> **Track rule:** the plain import is destructive (fresh project first), so each track below starts from a fresh app launch (or an explicit fresh import). Do the cases in the order given: R4's final state is the starting state for R6b and R9.

### R0 — Blocked guard (plan §10.5)

**Precondition:** a project with **no** import snapshot. Easiest: launch the app fresh (no import has been run).
**Steps:** `Import → Re-Import LSB Service…`
**Expect:**
- Dialog title **`Re-Import LSB Service — Blocked`**, warning icon, single **OK** button.
- Body (fresh project):
  > No LSB import snapshot found in the project — re-import is unavailable until the service is imported again with a snapshot-capable build (plan §10.5).
- Nothing else happens: no file picker, no result window, project untouched.
**Negative check (after R13):** once a snapshot *has* been stored, the same menu must **not** show this dialog — it proceeds to the file picker.
**Optional variants** (only if you have a hand-crafted project file): partial/corrupt snapshots produce the codec's own messages, e.g.
- `Project is missing the xtra/lsbimport.json snapshot entry — no previous LSB import is recorded, so re-import is unavailable (plan §10.5).`
- `Project is missing the xtra/lsbimport-base.xenon entry — the snapshot is incomplete and cannot be used for a 3-way merge (plan §D3).`
- `The stored import snapshot has no target file recorded — re-import is blocked (plan §10.5). Run a new import to record one.`

### R1 — Cancel at the file picker

**Precondition:** any state with a stored snapshot (do this *after* an import in R4's track, or right after a fresh import).
**Steps:** `Import → Re-Import LSB Service…` → **Cancel** (or close) the file picker.
**Expect:** nothing happens — no dialogs, no result window, no dirty mark, no `*.prereimport-backup.zip` created.

### R1b — Cancel at the diff window (W5.2)

**Precondition:** same as R1, plus the engine run must succeed (e.g. R4's setup state: fixture1 imported main-file, two caption edits, saved).
**Steps:** `Import → Re-Import LSB Service…` → select `fixture2-variant-service.html` → the **diff window** appears → **verify it** per the §2 conventions (title, summary-bar shape, filter set, button row, badges, indicators) → click **Cancel** (or the window X, or Esc).
**Expect:**
- The window closes. Nothing else: **no** `Apply…`/`Confirm merge` dialogs, no result window, no dirty mark, no `*.prereimport-backup.zip`, editor text byte-identical.
- `Apply selection…` is **disabled** with the quoted tooltip (v1 — decisions are the classification defaults).
- The summary bar's counts **match** the step-1 dialog's counts (same report drives both — do the R2 flow right after and compare).
- Selecting rows refreshes the detail zone; filtering (e.g. `Added`) narrows the list and the `n of m shown` count updates.
- **Export variant (optional):** `Export report (HTML)` → choose a folder → the success box (title `Re-Import LSB Service — Report exported`) appears and the `.html` file opens in a browser showing the summary, the element table with badges + source indicators, and the assets section; the project is untouched; then Cancel the flow.

### R2 — Cancel at step 1 (the Apply confirm)

**Precondition:** R4 setup complete (fixture1 imported in main-file mode, saved).
**Steps:** `Import → Re-Import LSB Service…` → select `fixture2-variant-service.html` → diff window (verify per R1b) → **`Apply defaults…`** → **verify the step-1 dialog** (below) → click **No**.
**Expect:** nothing happens — no result window, project untouched (editor text identical, no dirty mark, no backup zip on disk).
**Step-1 dialog to verify (title `Re-Import LSB Service — Apply…`, question icon, Yes/No):**
```
Elements: N unchanged · M updated · 2 edited · 0 conflicts · K added · 0 removed
Options: no changes
Source HTML: changed since the import
```
with **M ≥ 1** (the changed reading — typically the reading chunk and the sermon caption chunk) and **K ≥ 1** (the added hymn). ("2 edited" = the two hymn captions you edited in R4's setup; see R4 for the exact expected values.)

### R3 — Cancel at step 2 (the Confirm merge)

**Precondition:** same as R2 (re-open the flow).
**Steps:** … → diff window → `Apply defaults…` → step 1 **Yes** → **verify the step-2 dialog** (below) → click **No**.
**Expect:** nothing happens — no result window, project untouched, **no backup zip created** (the backup is captured inside `ApplyAsync`, which never ran).
**Step-2 dialog to verify (title `Re-Import LSB Service — Confirm merge`, warning icon, Yes/No):**
```
The merge is written only after a mandatory compile check; if that check blocks, nothing is written and the project is left as-is.

Assets: 0 added · 0 replaced

A pre-merge backup is captured before the merge. Replaced image bytes are saved in C:\reimport-matrix\main-mode.xenon.prereimport-backup.zip (the only copy in v1).
```
(Your exact project path in the last line; "Assets: 0 added · 0 replaced" for these text-only fixtures.)

### R4 — Happy path, main-file mode (keep-user + adopt + added)

**Setup:**
1. `Import → Import Options...` → **uncheck `ImportToNewFile`** (it defaults ON) → OK.
2. Launch fresh / `Import → Import from LSB Service` → `fixture1-full-service.html`. Verify the service imported (5 elements; the `main.xenon` editor tab opens).
3. `File → Save As` → `C:\reimport-matrix\main-mode.xenon`.
4. In the editor, **edit the two hymn captions**: `Great Is Thy Faithfulness` → `Amazing Grace`, and `A Mighty Fortress Is Our God` → `Holy Holy Holy`. (Any visible caption-text change works; keep it to exactly these two chunks.)
5. `File → Save`.

**Steps:** `Import → Re-Import LSB Service…` → `fixture2-variant-service.html` → **diff window** (verify per R1b — the two edited hymn rows carry the `USER_EDITED` badge and a `⚙ generator` indicator, because their *source* HTML is identical in fixture1/fixture2 — the reason reads `No source change — generator/options change` even though the edit was user-driven; that is the v1 indicator semantics) → **`Apply defaults…`** → **Yes** (step 1) → **Yes** (step 2).

**Step 1 — expect (the numbers must equal the diff window's summary bar — same report):**
- `Elements: N unchanged · M updated · 2 edited · 0 conflicts · K added · 0 removed` — **M ≥ 1, K ≥ 1, conflicts = 0, removed = 0** (count caveat applies to N/M/K).
- `Options: no changes`
- `Source HTML: changed since the import`

**Step 2 — expect:** as in R3 (Assets 0/0; your zip path).

**Result window — expect (in order):**
- Status: `Applied — the merge is in the project` (green).
- Elements: the same count line as step 1 + `Source HTML: changed since the import`.
- Assets: `0 added · 0 replaced`.
- Compile gate: `passed — the candidate compiled to N slides` (N ≥ 1; the exact N is generator-determined).
- Backup: `<your path>.prereimport-backup.zip  (replaced image bytes — the only copy in v1)`.
- Undo button **enabled**, tooltip `Restore the project to its state before this re-import`.
- The window is **non-modal** — the main window is still usable behind it.

**Project content — verify in the editor (the merge is in the project):**
- ✅ **Adopted (GENERATED_UPDATED):** the reading is now **Isaiah 55:6–9** with the responsorial line `All: Seek the Lord while he may be found.`
- ✅ **Adopted:** the sermon subcaption is now `Seek the Lord`.
- ✅ **Added (ADDED):** the new hymn **"Be Thou My Vision"** is present (after the creed).
- ✅ **Preserved (USER_EDITED → keep current):** the two hymn captions you edited are still **`Amazing Grace`** and **`Holy Holy Holy`** — *not* reverted to the fixture captions.
- ✅ The hymn bodies (verses) are unchanged.
- ✅ The zip file exists: `C:\reimport-matrix\main-mode.xenon.prereimport-backup.zip`.

**Cleanup:** none — this state is reused by R6b and R9.

### R5 — Happy path, new-file mode (`LSBImport.xenon`)

**Setup:**
1. `Import → Import Options...` → **check `ImportToNewFile`** (restore the default) → OK.
2. Launch fresh / `Import → Import from LSB Service` → `fixture1-full-service.html`.
3. Verify the project's file tree now contains **`LSBImport.xenon`** (an extra source file — the main file is still the fresh template).
4. `File → Save As` → `C:\reimport-matrix\newfile-mode.xenon`.

**Steps:** `Import → Re-Import LSB Service…` → `fixture2-variant-service.html` → diff window (verify per R1b) → `Apply defaults…` → **Yes** → **Yes**.

**Expect:**
- Diff window: `0 edited` in the summary bar; the `Added` filter shows the "Be Thou My Vision" `ADDED` row.
- Step 1: `Elements: … 0 edited …` (no user edits this time) with M ≥ 1 updated, K ≥ 1 added; `Source HTML: changed since the import`.
- Status `Applied — the merge is in the project`.
- **`LSBImport.xenon`** (the snapshot's recorded target) now carries the merged service: Isaiah 55:6–9 reading, "Be Thou My Vision" present.
- The **main file is unchanged** (still the fresh template — the merge never touched it).
- Backup zip beside `newfile-mode.xenon`.

### R6a — Idempotent re-import (no user edits)

**Setup:** fresh track — `ImportToNewFile` OFF; import `fixture2-variant-service.html`; `File → Save As` → `C:\reimport-matrix\idempotent.xenon`.
**Steps:** immediately `Import → Re-Import LSB Service…` → **the same `fixture2-variant-service.html`** again → diff window → `Apply defaults…`.

**Diff window — expect:** summary bar `… 0 updated · 0 edited · 0 conflicts · 0 added · 0 removed` (the count caveat applies — see below); `Source HTML: identical to the import` (with the ` (sha … → …)` tail, both shas equal); the `Conflicts` / `Added` / `Removed` filters show `0 of N shown`; the `Updated` filter shows only any `sys:*` churn (below).
**Step 1 — expect:**
- `Elements: N unchanged · 0 updated · 0 edited · 0 conflicts · 0 added · 0 removed`
  - *If any non-zero `updated` appears:* inspect the entries — they must be `sys:*` region chunks (generator-driven non-determinism; in the diff window they are `GENERATED_UPDATED` rows with `⚙ generator` indicators). Record which ones; do not treat element (`el-*`) churn as a pass.
- `Source HTML: identical to the import`
**Apply** → `Applied — the merge is in the project`; the project text is substantively unchanged (no element-level diffs).

### R6b — Second re-import after preserved user edits (**verify intended consequence**)

> This is the load-bearing semantic check for the plan §10 decision-1 re-baselining ("BASE = last merge"). It documents a **consequence, not a bug**: a second re-import of the *same* HTML reclassifies previously preserved user edits as GENERATED_UPDATED, so applying **reverts those edits**.

**Precondition:** R4's final state (fixture2 merged, with the two preserved caption edits `Amazing Grace` / `Holy Holy Holy` in the project).
**Steps:** `Import → Re-Import LSB Service…` → `fixture2-variant-service.html` (same file again) → inspect the **diff window** → `Apply defaults…` → inspect step 1.

**Diff window — expect:** the two hymn rows now carry the **`GENERATED_UPDATED`** badge (not USER_EDITED) with `⚙ generator` indicators; the `Updated` filter shows them; the summary bar reads `… updated ≥ 2 · 0 edited …`.
**Step 1 — expect:**
- The two hymn-caption chunks are now counted under **`updated`**, not `edited`: expect `updated ≥ 2` and `edited = 0`.
- `Source HTML: identical to the import`
- **Do not apply** if you want to keep R4's state for R9 — you may stop at the inspection (click **No**). If you do apply, the two captions revert to `Great Is Thy Faithfulness` / `A Mighty Fortress Is Our God` — that is the *documented* v1 behavior.
**Why this happens (for the notes column):** after R4's merge, the snapshot's BASE was re-baselined to the *merged* text (which contains your edits). Against that new BASE, your edit reads as "user untouched", while the fixture text reads as "the generated version changed" → GENERATED_UPDATED → adopt new. The two-step confirm + Undo exist precisely because this class of surprise is expected in v1; the richer conflict/re-merge UX (per-element decisions behind `Apply selection…`) is deferred with W5.3 / W5.4 — the W5.2 review shell is present, but v1 decisions are the classification defaults.

### R7 — Options delta (plan §10.3 pre-warning, v1 display)

> **v1 rule (verified in code, do not treat the absence of the suffix as a failure):** the diff-window / step-1 / result-window "changes the element count" annotation is driven by `OptionChange.AffectsElementCount`, and the live report's delta rows (`ThreeWayChunkDiffer.ComputeOptionsDelta`) all carry it **false**. The flag is set only by the in-memory `OptionsHasher.Diff` path that the deferred review panel (W5.3 / W5.4) will consume. So in v1:
> - diff-window option rows show **without** the `   (changes the element count)` suffix;
> - step-1 body shows `Options: N changed` **without** the ` — these change the element count: …` suffix;
> - result-window option rows show **without** the `   (changes the element count)` suffix.
> If the suffix ever *does* appear, record it — it is a behavior change, not an expectation.

**Setup:** fresh track — `ImportToNewFile` OFF; import `fixture1-full-service.html`; save as `C:\reimport-matrix\options.xenon`.

**Variant A — a top-level option:**
1. `Import → Import Options...` → flip **`UseThemedHymns`** (default ON → OFF) → OK.
2. Re-import the **same `fixture1-full-service.html`** (→ diff window → `Apply defaults…` → Yes → Yes).
**Expect:**
- Diff window summary: `Options: 1 changed` with the indented row **`UseThemedHymns: True → False`**; `Source HTML: identical to the import`.
- Step 1: `Options: 1 changed` (plus the usual lines; `Source HTML: identical to the import`).
- Result window: section `Options (1 changed)` with the row **`UseThemedHymns: True → False`**.
- (Restoring the option and re-importing again should return to `Options: no changes` in all three places.)

**Variant B — a `Filter.*` toggle (the §10.3 element-count family):**
1. Restore `UseThemedHymns` to ON.
2. `Import → Filter Elements...` → flip **`Hymn`** (default ON → OFF) → OK.
3. Re-import `fixture1-full-service.html`.
**Expect:**
- Step 1: `Options: 1 changed` — one **sentinel** row, because `Filter.*` values are not stored per-setting in the snapshot (only the canonical options hash is).
- Result window: `Options (1 changed)` with the row **`OptionsHash: <hash> → <hash>`** (two 64-char lowercase hex strings).
- The element counts in the step-1 line should shift relative to a same-options run (the two hymns drop out of the service) — qualitative check only; the *pre-warning* of that fact is the deferred review panel's job in v1.
**Cleanup:** restore `Hymn` to ON.

### R8 — Unsaved project (in-memory backup + session Undo)

**Setup:**
1. `ImportToNewFile` OFF.
2. Launch fresh → `Import → Import from LSB Service` → `fixture1-full-service.html`.
3. **Do NOT save** (no `File → Save`/`Save As`).

**Steps:** `Import → Re-Import LSB Service…` → `fixture2-variant-service.html` → diff window → `Apply defaults…` → **Yes** → **Yes**.

**Expect:**
- Step 2 body, last line:
  > A pre-merge backup is captured before the merge. The project is unsaved, so the backup is in-memory only (Undo still works this session).
- Result window Backup section: `in-memory only (the project is unsaved) — Undo works for this session`.
- **No** `*.prereimport-backup.zip` on disk (nothing was written).
- Status `Applied — the merge is in the project`; the merge is visible in the editor.
- **Undo** (from the result window) reverts the project within this session (reading back to 1 Corinthians 13:1–8, "Be Thou My Vision" gone).
**Note:** closing the app without saving discards the in-memory backup — that is the documented v1 behavior (plan §10 decision 4), not a failure.

### R9 — Undo restores the project byte-identically

**Precondition:** R4's final state (saved project `C:\reimport-matrix\main-mode.xenon`, two caption edits, fixture2 already merged once is fine — re-run the merge to test the undo path fresh; the simplest is: from R4's *pre-merge* state, or repeat R4's steps 4–5 on a copy).

**Steps:**
1. `copy C:\reimport-matrix\main-mode.xenon C:\reimport-matrix\before.xenon`
2. `Import → Re-Import LSB Service…` → `fixture2-variant-service.html` → diff window → `Apply defaults…` → **Yes** → **Yes** → verify `Applied` and that the merge is present.
3. Click **Undo** in the result window (the window closes after).
4. `File → Save` (overwrites `main-mode.xenon`).
5. ```
   fc /b C:\reimport-matrix\main-mode.xenon C:\reimport-matrix\before.xenon
   ```
**Expect:**
- `fc` reports **no differences** (byte-identical main file — the merged text is fully rolled back).
- The editor shows the pre-merge content, including your `Amazing Grace` / `Holy Holy Holy` captions.
- The zip from the apply is still on disk (Undo does not delete it — it *is* the recovery copy for replaced image bytes).
**Scope note:** text + the asset name→path list are restored; **replaced image bytes are not** (the zip is their only v1 copy) — byte-level asset undo is exercised by R12 where available.

### R10 — Orphaned asset report (report-only, never deleted — NG4)

> **Prerequisite reality:** orphans are only *group-`LSB`* assets no longer referenced. The UI's `Add Assets…` button creates **group "User"** assets — those are *not* orphan-eligible. Group-`LSB` assets are created when an **image hymn** is imported (the staged bitmap is saved as group LSB). The bundled fixtures are text-only, so this case needs a **real LSB service save containing an image hymn**.

**Steps (best-effort):**
1. Import a real LSB HTML whose service includes an **image-based hymn** → verify the image asset appears in the asset panel.
2. Re-import a **variant** of that service where the image hymn is removed (or replaced by a text hymn).
**Expect:**
- Step 2 body: `Assets: 0 added · 0 replaced · 1 orphaned (reported only — not deleted)` (counts per your service).
- Result window Assets line: `… · N orphaned (reported only — not deleted)`.
- The orphaned asset **remains on disk and in the project** — reported, not deleted (NG4: v1 is backup-only).
**Fallback (authoritative coverage if no image-hymn HTML is at hand — cite in the log):**
- `AssetDeltaResolverTests.Resolve_UnreferencedGroupLSB_AsOrphans`
- `AssetApplierTests.Orphans_PassThrough_ReportOnly_ProjectUntouched`

### R11 — Gate-blocked run (no partial writes; backup is the rollback)

> Best-effort: the gate blocks when the merged text references an asset the candidate cannot carry. The realistic manual trigger is an **asset-staging failure** (R8 degradation): an image hymn whose URL cannot be fetched (offline, or a dead link) degrades to a warning, then the gate compiles the candidate referencing the missing asset and blocks.

**Steps (best-effort, needs an image-hymn HTML):**
1. Import a real LSB HTML with an image hymn whose image is fetchable → verify Applied.
2. Make the image URL unfetchable (e.g. go **offline**) and re-import the same HTML.
**Expect:**
- The apply completes to the **gate** and stops there: result-window status
  `Not applied — the compile gate blocked the merge (no partial writes)` (red).
- **Errors** section: a `Missing Asset` line (Error level) **naming the asset** — the verbatim compiler diagnostic.
- **Backup** section: the zip path — the backup was captured *before* the gate, so **Undo is enabled** (rollback path; clicking it restores the pre-merge state).
- The project text is **unchanged** (the write step never ran — no partial writes).
**Fallback (authoritative coverage):** `ReImportApplyTests.GateBlocks_MissingAsset_NoWrite_BackupRetained_R9` — pins `AbortedCompileGate`, the `Missing Asset` diagnostic, `Write == null`, and the intact `SourceCode`.

### R12 — Asset add / replace (replaced image bytes live only in the zip)

> Needs a **real LSB service save with an image hymn** (fixtures are text-only).

**Steps (best-effort):**
1. Import service **A** (hymn with image X) → the asset is **added** (group LSB) — result window `Assets: 1 added · 0 replaced`.
2. Re-import service **B** (same hymn, different image Y).
**Expect:**
- Step 2 body: `Assets: 0 added · 1 replaced` (the name/ID is kept, the bitmap replaced).
- Result window: `Assets` line `0 added · 1 replaced`; status `Applied`.
- The asset file on disk now holds **Y's bytes**.
- **The backup zip contains X's bytes** — extract `<project>.prereimport-backup.zip` and compare the original image against the on-disk asset: they differ, and the zip is the *only* v1 copy of X (plan §10 decision 4; step-2 line: `…(the only copy in v1)`).
**Fallback (authoritative coverage):** `AssetDeltaResolverTests` (staged-bytes hash vs. current-file hash → `Replaced`) and `AssetApplierTests` (apply + R8 degradation: `R8_ReplacedAsset_MissingStagedBitmap_DegradesToWarning_MergeProceeds`).

### R13 — Plain-import regression (snapshot write must not break import)

**Steps:** fresh launch → `Import → Import from LSB Service` → `fixture1-full-service.html` (default options).
**Expect:**
- The import completes and the service is in the project (as it was before the feature existed — visual spot-check of the slides).
- The error report (the app's error-report view over `alllogs`) contains **no** `Import Snapshot Failure` entry. (That entry — `MainWindow.xaml.cs:1401` — is only logged if the snapshot write fails; a failed write degrades the project to re-import-blocked per plan §10.5 but must never break the import.)
- **R0 negative check:** `Import → Re-Import LSB Service…` now proceeds to the file picker (the snapshot is stored) — i.e. re-import is *not* blocked.

---

## 4. Deferred items visible in this matrix (for the log, not failures)

- **Conflict hand-merge (plan §8.2):** the v1 observable is that CONFLICT chunks are **counted** in the diff window's `conflicts` number (and the step-1 line) and **keep-current** is applied (the project's text wins). The W5.2 review shell (summary bar, element list, badges, source indicators, filters, detail zone, HTML report) is **present in this build**; what is still deferred is the per-element decision path behind `Apply selection…`, the 3-pane diff, and the asset panel (W5.3/W5.4). The fixtures are conflict-free, so the matrix asserts `conflicts = 0` in the happy paths.
- **§10.3 element-count pre-warning suffix:** see R7's v1-rule note — the annotation plumbing exists (`AffectsElementCount`, `OptionsHasher.Diff`) but is consumed by the deferred review panel; the step-1 body does not show the suffix in v1.
- **`AbortedBackup` / `AbortedWrite` / `AbortedMerge` status lines:** hard to induce manually (disk full / FS errors). Covered by the `ReImportApplyTests` suite; record as SKIP with that citation if not naturally observed.

---

## 5. Results log

| Case | Result (PASS/FAIL/SKIP) | Date | Notes (actual strings, counts, deviations) |
|---|---|---|---|
| R0 blocked guard | | | |
| R1 cancel at picker | | | |
| R1b cancel at diff window (W5.2) | | | |
| R2 cancel at step 1 | | | |
| R3 cancel at step 2 | | | |
| R4 happy path main-file | | | |
| R5 happy path new-file | | | |
| R6a idempotent re-import | | | |
| R6b second-re-import consequence | | | |
| R7 options delta (A + B) | | | |
| R8 unsaved project | | | |
| R9 undo byte-identical | | | |
| R10 orphan report | | | |
| R11 gate-blocked run | | | |
| R12 asset add/replace | | | |
| R13 plain-import regression | | | |

**Sign-off (Phase 4 exit gate):** all of R0–R9 (incl. R1b) and R13 PASS (R10–R12 PASS or SKIP-with-cited-unit-test) → **Phase 4 CLOSED**.
