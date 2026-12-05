# Re-Import LSB Service — Manual Test Matrix

**Work item:** W5.6 — `feature-implementation-plan.md` row :487 (the "documented manual matrix" deliverable, plan §8.2 row :423); this revision covers **W5.2–W5.4** — the diff-window shell (plan row :483, spec §5.2), the detail pane with the 3-pane diff + per-hunk / per-element decisions (plan row :484, W5.3), and the asset delta panel + source-HTML preview (plan row :485, W5.4) — which now sit in the apply flow between the engine run and the two-step confirm. The W5.1 progress status (plan row :482) also landed (see R16); the W5.1 options-delta review panel (§10.3) remains deferred (see R7's v1-rule note).
**Gate role:** Phase 4 exit gate. The WPF glue (`MainWindow.xaml.cs` re-import section + `LSBReImportDiffUI` + `ReImportResultWindow`) has been **built but never executed** — WPF cannot run headless, so this matrix *is* the execution verification. Every case below must PASS (or be SKIPPED with a reason recorded) before Phase 4 closes.
**Written:** 2026-11-14, against the verified code state of that date (all quoted strings taken verbatim from the glue/codec/diff-window/result-window code; revised 2026-11-14 for the W5.2 diff window in the flow; revised 2026-11-25 for the W5.3 Round-4 Style B viewer rework — case R44).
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

`diff window (W5.2–W5.4, non-modal) → Apply defaults… | Apply selection… → step-1 confirm (Apply…) → step-2 confirm (Confirm merge) → Merge → Backup (in-memory + zip) → Asset-apply (degrade-only) → Compile gate → Write → Post-merge snapshot`
- The **only** mutation point is `ApplyAsync`; every cancel path (picker, diff window, step 1, step 2) leaves the project untouched.
- The **diff window** is the W5.2–W5.4 shell: summary bar (element counts / options delta / source-HTML identity), the element list with the `All | Conflicts | Updated | Added | Removed` filter, the detail pane (3-pane diff, per-element / per-hunk decisions — W5.3, asset panel + source-HTML preview — W5.4), and the four-button row. `Apply defaults…` applies the classification defaults for every element; `Apply selection…` applies the per-element decisions you chose in the detail pane (W5.3). `Export report (HTML)` writes a self-contained HTML snapshot of the report and never touches the project.
- While the engine runs (before the diff window appears), the status bar walks through the phase labels `Re-import: Parsing…` → `Serviceifying…` → `Compiling…` → `LoadingAssets…` (W5.1 progress; see R16).
- The **post-merge snapshot re-baselines BASE to the merged text** (plan §10 decision 1, "BASE = last merge") — this is what R6b verifies.
- Undo = re-apply the captured pre-merge backup (`RestorePreImportState`), then refresh editor tabs + asset panel. Undo does **not** restore replaced image *bytes* — the zip beside the project is the only v1 copy of those (plan §10 decision 4).

---

## 2. Reading conventions

- **Quoted strings are exact.** Compare title, body, icon, and buttons. (Titles/bodies use the typographic em-dash `—` and `·` separators as quoted.)
- **Count caveat (important):** the step-1/result-window element counts count **chunks**, and the chunk stream includes **`sys:*` generator region chunks** as well as the `el-*` element chunks. Do **not** assert exact numbers like "5 unchanged". Assert the *relationships* stated per case (e.g. "edited = 2", "conflicts = 0", "added ≥ 1"). If an unexpected non-zero appears, inspect the entry text: `sys:*` entries are generator-driven and are the usual source of such deltas.
- **Classification reference** (B = snapshot BASE, O = current project text, T = new import; the third column is the **default** — what `Apply defaults…` applies and what the detail pane shows in its initial `Auto` state. Since W5.3, the user can change the per-element decision in the detail pane and apply it with `Apply selection…`):

  | Situation | Classification | default decision |
  |---|---|---|
  | B==O and T==B | UNCHANGED | no-op (display only — no decision controls) |
  | B==O and T≠B | GENERATED_UPDATED | adopt new (changeable: Adopt NEW / Keep current / Hand-merge…) |
  | B≠O and T==B | **USER_EDITED** | **keep current (user edit preserved)** (display only — no decision controls) |
  | B≠O and O==T | GENERATED_UPDATED | adopt new (text identical anyway) |
  | B≠O, T≠B, O≠T | CONFLICT | keep current (changeable: per-hunk checkboxes, Adopt all / Keep all, Hand-merge… — W5.3) |
  | no O, T==B | USER_EDITED | keep current |
  | no O, T≠B | CONFLICT | keep current |
  | element only in T | ADDED | adopt new (changeable: `Add to project` checkbox, checked by default — uncheck to exclude) |
  | element only in B/O | REMOVED | keep current (not removed) (changeable: `Remove from project` checkbox, unchecked by default) |
  | unmarked user text | USER_OWNED | never changed (display only — no decision controls) |
  | any malformed chunk | (forced) | keep current — never auto-merged; if the user forces Adopt NEW on a malformed chunk the engine falls back to Keep Current (the detail pane shows the ⚠ MALFORMED chip) |

- **Diff window (W5.2)** — title **`Re-Import LSB Service — Diff`**, non-modal, main window stays usable. Appears after the engine run succeeds, **before** any confirm dialog. Contents (all built from the same `ReImportDiffReport` the step-1 dialog and result window use — the numbers must agree across all three):
  - **Summary bar (exact shape):** `{N} elements: {x} unchanged · {y} updated · {z} edited · {c} conflicts · {a} added · {r} removed` (plus ` · {k} user-owned` only when k > 0), then `Options: no changes` or `Options: {k} changed` (one indented `name: previous → current` line per changed setting), then `Source HTML: changed since the import` | `Source HTML: identical to the import` (plus ` (sha <first 12 hex>… → <first 12 hex>…)` when both shas are stored).
  - **Element list:** one row per aligned chunk — element chunks + `sys:*` regions + unmarked user text — in new (THEIRS) document order, then REMOVED, then USER_OWNED. Each row: a classification badge (`UNCHANGED` · `GENERATED_UPDATED` · `USER_EDITED` · `CONFLICT` · `ADDED` · `REMOVED` · `USER_OWNED`), a caption (first non-comment line of the chunk's code, ~60 chars; falls back to the element type, then the id), a meta line (type · block · `inferred` · `malformed (never auto-merged)` · `identity guess`, as present), and the source indicator: **`✓ same`** (UNCHANGED) · **`⚙ generator`** (changed, no source change) · **`✎ source`** (changed, source changed) · **`— user text`** (USER_OWNED). The indicator reflects the *source* state, not the change's cause: a USER_EDITED row whose source HTML is unchanged (the usual case for pure user edits) shows `⚙ generator` with the change-reason `No source change — generator/options change`.
  - **Filter (exact set):** `All` | `Conflicts` | `Updated` | `Added` | `Removed` — Conflicts = CONFLICT rows only; Updated = GENERATED_UPDATED only; Added = ADDED only; Removed = REMOVED only; USER_EDITED and USER_OWNED rows appear under `All` only. A `n of m shown` count sits beside the filter.
  - **Button row (exact labels):** `Apply defaults…` · `Apply selection…` · `Export report (HTML)` · `Cancel` — all four enabled (W5.3 landed: `Apply selection…` is no longer disabled).
  - **`Apply defaults…`** first **discards any per-element decisions** you made in the detail pane (every element resets to its classification default — `Auto`), then closes the window, then the step-1/step-2 confirms and the apply run. **`Apply selection…`** (W5.3) materializes the decisions as currently set in the detail pane — `Auto` elements resolve to their classification defaults, the rest to what you chose (Adopt NEW / Keep current / Hand-merged / add-exclude / remove-keep) — then closes the window and runs the same two-step confirm. Either button can be used at most once; both apply through `ReImportApplyFlow` (the only mutation point is `ApplyAsync`).
  - **Cancel / window X / Esc** closes the window and applies nothing — the project stays byte-identical.
  - **`Export report (HTML)`** opens a save dialog (title `Export re-import diff report (HTML)`, default filename `reimport-diff-report.html`, filter `HTML report (*.html)`) and writes a self-contained HTML rendering of the summary, options delta, element table (badge · type · caption · source indicator · change reason) and assets. Success box: title **`Re-Import LSB Service — Report exported`**. Export never modifies the project.
  - **Detail zone (right, W5.3 / W5.4):** rebuilds when a row is selected. In order:
    1. **Classification** (bold), then chips when present: `⚠ MALFORMED — never auto-merged (plan §7 R2); if you choose Adopt NEW, the engine forces Keep Current` (malformed chunks) and `identity resolved by the fallback alignment (a guess — verify this is the right element)` (identity-guess rows).
    2. **Metadata** (id · type · block · order · inferred · marked · malformed · generator · fingerprint · lines `start–end`), plus `change reason` when the entry has one.
    3. **Live decision label** (bold, blue) — updates as you change decisions without rebuilding the pane. Exact texts: `Decision: ADOPT NEW — the new text replaces this element` · `Decision: KEEP CURRENT — your version stays` · `Decision: HAND-MERGED — the text you edited is used verbatim` · `Decision: {AdoptNew|KeepCurrent} (classification default — change it with the controls below)` (Auto state) · ADDED: `Decision: ADD to project (the new element is adopted)` / `Decision: EXCLUDE — the new element will not be added` · REMOVED: `Decision: REMOVE from project` / `Decision: KEEP in project (the element stays as-is)` · UNCHANGED/USER_OWNED: `Decision: none — display only` · USER_EDITED: `Decision: keep your edit (the new run made no change here) — display only`.
    4. **Text panes** (read-only, Consolas) by classification: UNCHANGED → `BASE (snapshot)` | `CURRENT (project)` (note: `NEW is identical to both panes.`); USER_EDITED → `BASE (snapshot)` | `CURRENT (your edit)` (note: `NEW equals BASE — the only difference is your edit (CURRENT).`); GENERATED_UPDATED / CONFLICT → 3 panes `BASE (snapshot)` | `CURRENT (project)` | `NEW (new run)`; ADDED → single `NEW (added by the new run)`; REMOVED → `BASE (snapshot)` | `CURRENT (project)`; USER_OWNED → single `CURRENT (user-owned)`.
    5. **Decision controls** by classification (W5.3):
       - **GENERATED_UPDATED:** buttons `Adopt NEW` · `Keep current` · `Hand-merge…`.
       - **CONFLICT:** a **`Per-hunk decisions`** section (`All on → Adopt NEW · all off → Keep Current · mixed → Hand-merge (pre-filled below).`) with one card per hunk — an **`adopt NEW`** checkbox (unchecked by default), a bold line-range label, and side-by-side CURRENT | NEW panes for that hunk — then buttons `Adopt all (NEW)` · `Keep all (current)` · `Hand-merge…`. (When the entry has no hunk data instead: `No hunk data for this element — choose a whole-body decision below.`)
       - **Hand-merge** (both of the above): a collapsed panel that appears on `Hand-merge…` — an editable box labelled `Hand-merged text — used verbatim. An empty box is a legal merge (the engine keeps the CURRENT body and warns).`, pre-filled (CONFLICT: hunk-by-hunk composition; GENERATED_UPDATED: the NEW text), with `Paste CURRENT` / `Paste NEW` buttons that insert the full pane text at the caret.
       - **ADDED:** checkbox **`Add to project`** (checked by default) — description: `This element is new in the source. Add it to the project, or exclude it (it will not appear in the merged output).`
       - **REMOVED:** checkbox **`Remove from project`** (unchecked by default) — description: `This element was removed from the source. Keep it in the project as-is, or remove it.`
       - **UNCHANGED / USER_EDITED / USER_OWNED:** no decision controls — a display-only note instead (UNCHANGED: `No decision needed — NEW is identical to BASE and CURRENT; …`; USER_EDITED: `Display only — NEW equals BASE … the default keeps your edit (Keep Current).`; USER_OWNED: `Display only — this element is not part of the generated content (user-owned); a re-import never changes it.`).
    6. **Assets** (W5.4): per asset name referenced by this element (union of BASE/CURRENT and NEW) a row with a thumbnail and status — `replaced — content changed` (in `Assets.Replaced`) · `added — new asset` (in `Assets.Added`) · `unchanged` · `dropped — no longer referenced` (no longer in the NEW text). Thumbnails come from the staged bitmaps for added/replaced assets, or the project's current asset files otherwise; a `?` placeholder marks a failed load. When the element references no images: `This element references no image assets.`
    7. **Source HTML** (W5.4, when the parser stored previews): two read-only panes `NEW (this run)` | `BASE (snapshot)` showing the truncated source-HTML previews (raw markup; `(no preview stored by the parser)` when empty), plus an **`Open in browser…`** button that renders both sections in a new window (WebView2, or a read-only fallback if the WebView2 runtime is unavailable).
- **Result window** (non-modal; the main window stays usable): sections appear in this order — status line, then **Errors** (if any), **Elements** (count line + `Source HTML:` line), **Options (N changed)** (if any), **Assets**, **Compile gate** (whenever the gate ran — 2026-11-15: three states — **passed** → `passed — the candidate compiled to N slides` + each non-blocking diagnostic as `  non-blocking: {Name}: {Message} — {Detail}` (includes the demoted pilot "CCU Config doesn't contain" errors — see R11c); **blocked + overridden** (a succeeded run) → `blocked — N error(s) — overridden by you; the apply proceeded. Fix the listed errors manually:` + each blocking diagnostic verbatim (they are NOT in the Errors section — the run succeeded, so Errors is empty); **blocked + aborted** → `blocked — not written (the blocking diagnostics are in the Errors section above)`), **Backup**, **Warnings** (if any); then the **Undo** / **Close** buttons. Undo is enabled only when a backup was captured; it is invoked at most once and closes the window.
- **Status lines (exact):**
  - `Applied — the merge is in the project`
  - `Applied — the merge is in the project (you overrode the compile gate's blocking errors — fix them manually)` (2026-11-15 — `AppliedGateOverridden`, a green/success status; see R11b)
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

### R1b — Cancel at the diff window (W5.2–W5.4)

**Precondition:** same as R1, plus the engine run must succeed (e.g. R4's setup state: fixture1 imported main-file, two caption edits, saved).
**Steps:** `Import → Re-Import LSB Service…` → select `fixture2-variant-service.html` → the **diff window** appears → **verify it** per the §2 conventions (title, summary-bar shape, filter set, button row, badges, indicators) → click **Cancel** (or the window X, or Esc).
**Expect:**
- The window closes. Nothing else: **no** `Apply…`/`Confirm merge` dialogs, no result window, no dirty mark, no `*.prereimport-backup.zip`, editor text byte-identical.
- All four buttons — including **`Apply selection…`** (W5.3 — no longer disabled) — are enabled.
- The summary bar's counts **match** the step-1 dialog's counts (same report drives both — do the R2 flow right after and compare).
- Selecting rows rebuilds the **detail zone** (W5.3/W5.4): classification, metadata, decision label, text panes, decision controls (see the §2 detail-zone spec), the Assets panel, and the Source HTML panel (when previews are stored). Filtering (e.g. `Added`) narrows the list and the `n of m shown` count updates.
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
**Why this happens (for the notes column):** after R4's merge, the snapshot's BASE was re-baselined to the *merged* text (which contains your edits). Against that new BASE, your edit reads as "user untouched", while the fixture text reads as "the generated version changed" → GENERATED_UPDATED → adopt new. The two-step confirm + Undo exist precisely because this class of surprise is expected. **W5.3 mitigates it:** in the detail pane you can now choose `Keep current` (or Hand-merge) on those rows and click `Apply selection…` instead of `Apply defaults…` — the preserved edits survive the second re-import.

### R7 — Options delta (plan §10.3 pre-warning, v1 display)

> **v1 rule (verified in code, do not treat the absence of the suffix as a failure):** the diff-window / step-1 / result-window "changes the element count" annotation is driven by `OptionChange.AffectsElementCount`, and the live report's delta rows (`ThreeWayChunkDiffer.ComputeOptionsDelta`) all carry it **false**. The flag is set only by the in-memory `OptionsHasher.Diff` path that the **still-deferred W5.1 options-delta review panel** (plan row :482, §10.3) will consume — W5.3/W5.4 (detail pane, decisions, assets, source preview) shipped without it. So in v1:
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

#### R11b — Gate blocked, user overrides (2026-11-15; `AppliedGateOverridden`)

> The gate block from R11 does not end the story: the app asks whether to proceed anyway. This is the ONLY way an `AppliedGateOverridden` run is produced.

**Steps:** run R11's steps; when the gate blocks, a third dialog appears —
- Title **`Re-Import LSB Service — Compile gate blocked`** (Warning icon, Yes/No):
  `The compile gate found blocking errors:` + one line per blocking diagnostic (`  • {Name} — {Message}`, plus ` ({Detail})` when the diagnostic has one) + `Apply the re-import anyway and fix the remaining issues manually?`

**Expect (answer **Yes**):**
- Status line (green): `Applied — the merge is in the project (you overrode the compile gate's blocking errors — fix them manually)`.
- **Errors** section: **absent** (contract: `Errors` is empty iff the run succeeded — the accepted diagnostics are NOT there).
- **Compile gate** section: `blocked — N error(s) — overridden by you; the apply proceeded. Fix the listed errors manually:` + each blocking diagnostic verbatim — this is the record of what was accepted.
- **Warnings**: includes the override note `compile gate blocked (N blocking diagnostics); the apply proceeded by user override — fix the listed diagnostics manually`.
- The write + snapshot **DID run** (the same run continued — no re-run; the project text is the merged text, the post-merge snapshot is stored).
- **Backup** section: the zip path; **Undo is enabled** — the backup holds the pre-merge state (incl. OLD asset bytes), so undoing rolls everything back exactly as in R9.

**Expect (answer **No** — or the dialog is closed by other means):** exactly R11's outcome — `Not applied — the compile gate blocked the merge (no partial writes)` (red), the blocking diagnostics in **Errors**, nothing written.

**Fallback (authoritative coverage):** `ReImportApplyTests.GateBlocked_ConfirmOverrideAccepts_AppliedGateOverridden_WriteAndSnapshotRan` (Yes → `AppliedGateOverridden`, `Succeeded`, `Errors` empty, write + snapshot ran, diagnostics retained in `Gate.Blocking`, one warning note, backup retained) · `GateBlocked_ConfirmOverrideDeclined_AbortedCompileGate_NoWrite` (No → `AbortedCompileGate`, nothing written) · `GateBlocked_ConfirmOverrideThrows_TreatedAsDeclined_NoThrow` (a faulting callback is a "no override", never an exception) · `GatePasses_ConfirmOverrideNotConsulted_PlainApplied` (a passing gate never consults the override — plain `Applied`).

#### R11c — Pilot camera-preset Errors are exempt (2026-11-15)

> Most projects have **no** pilot presets configured, so the 3 pilot "CCU Config doesn't contain" Errors are legitimate in the matrix's target projects and must not block the gate. They are demoted to Warnings at triage; the gate **passes** and the run applies normally (plain `Applied`).

**Steps:** re-import a service in a project where the pilot camera presets are unconfigured (the default for most projects); the gate compiles and reports the pilot preset diagnostics.

**Expect:**
- Status: `Applied — the merge is in the project` (green — the gate passed).
- **Compile gate** section: `passed — the candidate compiled to N slides` + each demoted diagnostic as `  non-blocking: {Name}: {Message} — {Detail}` (Warning level now). Identifying parts (Name + Message) e.g. `Pilot Command for camera (cam-1) to preset (wide) doesn't exist [12]: The CCU Config doesn't contain a preset with the name (wide) for (cam-1)`; the trailing Detail ends in `generated by PilotReportGenerator` (preceded by the runtime `file {pilotSrcFile} — on token '…'` refs for that slide's pilot command).
- The 3 demoted diagnostics (`…has no client target configured [n]`, `…to preset (Y) doesn't exist [n]`, `…to zoom preset (Z) doesn't exist [n]`) are listed in that gate section, **not** in **Errors**, and not blocking.

**Contrast (still blocks — do NOT confuse with the exempt set):** `Pilot Command Invalid Drive Speed (N) [n]` (Error) and any non-pilot Error-level diagnostic still block the gate → R11/R11b apply. The exempt set is EXACTLY the 3 "CCU Config doesn't contain" diagnostics from `PilotReportGenerator` (`Generator` = `"PilotReportGenerator"`, name starts `"Pilot Command for camera"`).

**Fallback (authoritative coverage):** the 6 pilot tests in `CompileGateTests` — `PilotPresetError_Exempted_GatePasses` (an exempt Error demotes to Warning and the gate PASSES with the demoted diagnostic listed) · `PilotInvalidDriveSpeed_NotExempt_StillBlocks` (the contrast: another pilot Error still blocks) · `IsExemptPilotPresetError_ThreeCCUConfigErrors_ReturnTrue` (the exact 3-diagnostic exempt set) · `IsExemptPilotPresetError_OtherPilotDiagnostics_ReturnFalse` (other pilot diagnostics — incl. `Invalid Drive Speed` — are NOT exempt) · `IsExemptPilotPresetError_WrongGenerator_ReturnFalse` (the Generator must be `"PilotReportGenerator"`) · `IsExemptPilotPresetError_NullSafe_ReturnFalse` (null/blank-safe).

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

### R14 — W5.3: per-element decisions + `Apply selection…` (fixture-verifiable)

> The new decision path: instead of `Apply defaults…`, you pick per-element decisions in the detail pane and apply them with `Apply selection…`. Uses the R4 setup state — the reading row (GENERATED_UPDATED) and the "Be Thou My Vision" row (ADDED) are the deterministic checks.

**Setup:** fresh track — repeat R4's setup (ImportToNewFile OFF; import `fixture1-full-service.html`; Save As `C:\reimport-matrix\selection.xenon`; edit the two hymn captions; Save). (R4 itself must still be done for R6b/R9.)

**Steps:** `Import → Re-Import LSB Service…` → `fixture2-variant-service.html` → diff window →
1. Select the **reading row** (GENERATED_UPDATED): verify the 3 panes `BASE (snapshot)` | `CURRENT (project)` | `NEW (new run)`, the decision label `Decision: AdoptNew (classification default — change it with the controls below)`, and the buttons `Adopt NEW` · `Keep current` · `Hand-merge…`.
2. Click **`Keep current`** → the label flips to `Decision: KEEP CURRENT — your version stays`.
3. Click **`Hand-merge…`** → the hand-merge panel appears, pre-filled with the NEW text; click **`Paste CURRENT`** (inserts the full CURRENT text at the caret) → the label reads `Decision: HAND-MERGED — the text you edited is used verbatim`. Click **`Keep current`** again to revert.
4. Select the **"Be Thou My Vision" row** (ADDED): single `NEW (added by the new run)` pane, the `Add to project` checkbox **checked**, label `Decision: ADD to project (the new element is adopted)`. **Uncheck** it → the label reads `Decision: EXCLUDE — the new element will not be added`.
5. Click **`Apply selection…`** → step 1 (counts identical to R4's — decisions don't change counts) → **Yes** → step 2 → **Yes**.

**Expect:**
- Status `Applied — the merge is in the project` (green); a backup zip exists beside `selection.xenon`.
- **Keep current honored:** the reading is **still 1 Corinthians 13:1–8** in the editor — *not* Isaiah 55:6–9.
- **Exclusion honored:** **"Be Thou My Vision" is absent** from the project.
- The two hymn-caption edits (`Amazing Grace` / `Holy Holy Holy`) are preserved (the USER_EDITED rows are display-only — always keep current).
- **Undo** (from the result window) restores the pre-merge state.

### R15 — W5.3: CONFLICT + per-hunk decisions (best-effort, hand-crafted HTML)

> A CONFLICT needs B≠O, T≠B, O≠T on the same element. The bundled fixtures are conflict-free (hence `conflicts = 0` in the happy paths), so this needs a hand-crafted variant: copy `fixture1-full-service.html` to `fixture1b-conflict.html` and change the hymn "Great Is Thy Faithfulness" in the HTML (e.g. its title line).

**Setup:** ImportToNewFile OFF; import `fixture1-full-service.html`; Save As `C:\reimport-matrix\conflict.xenon`; in the editor change the hymn caption `Great Is Thy Faithfulness` → `Amazing Grace`; Save. (Now O≠B on that hymn.)

**Steps:** re-import `fixture1b-conflict.html` (now T≠B on that hymn) → the hymn row is **CONFLICT** in the diff window → select it:
1. Verify: 3 panes; the `Per-hunk decisions` section (`All on → Adopt NEW · all off → Keep Current · mixed → Hand-merge (pre-filled below).`); one card per hunk — an `adopt NEW` checkbox (unchecked), a bold line-range label, and side-by-side hunk CURRENT | NEW panes; buttons `Adopt all (NEW)` · `Keep all (current)` · `Hand-merge…`.
2. The decision label starts at `Decision: KeepCurrent (classification default — change it with the controls below)`.
3. **Exercise the checkbox transitions:** all on → `Decision: ADOPT NEW — the new text replaces this element`; all off → `Decision: KEEP CURRENT — your version stays`; mixed (needs ≥ 2 hunks) → `Decision: HAND-MERGED — the text you edited is used verbatim` with the hand-merge panel pre-filled (hunk-by-hunk composition).
4. Apply one path end-to-end (e.g. `Adopt all (NEW)` → **`Apply selection…`** → Yes → Yes).

**Expect:**
- The summary bar's `conflicts` count is ≥ 1; the `Conflicts` filter shows the row.
- After **Adopt all** + apply: the hymn text in the project is the **fixture1b (NEW) text**.
- Re-run with **Keep all**: the project keeps **`Amazing Grace`** (user version wins).
- Re-run with **Hand-merge**: the project carries **exactly the text you typed** (an empty box is a legal merge — the engine keeps the CURRENT body and warns).
- The ⚠ MALFORMED chip + the engine's forced-KeepCurrent fallback are covered by unit tests if no malformed case is at hand (`ThreeWayChunkDifferTests` malformed guards).

**Fallback (authoritative coverage):** `ThreeWayChunkDifferTests` (hunk generation + classification) and `MergeRunner` decision-resolution tests (AdoptNew / KeepCurrent / HandMerged semantics) — cite in the log if you SKIP.

### R16 — W5.4: asset panel + source-HTML preview

**Source preview (fixture-verifiable):** R4 setup state → re-import `fixture2-variant-service.html` → select any row with a stored preview → the **Source HTML** section shows the `NEW (this run)` | `BASE (snapshot)` panes (raw markup; `(no preview stored by the parser)` when empty) → click **`Open in browser…`** → a new window (title `Source HTML — diff preview`) renders both sections (WebView2; a read-only fallback appears if the WebView2 runtime is unavailable) → close it. The project is untouched.

**Asset panel with thumbnails — best-effort, needs an image-hymn HTML (the fixtures are text-only — use R12's services):**
1. Import a service with an image hymn → select that hymn row → the **Assets** panel lists the asset name with a thumbnail (from the project's current asset file) and status **`unchanged`**.
2. Re-import a variant with the **same asset name, different image** → status **`replaced — content changed`**, thumbnail = the staged new bitmap.
3. A variant that **adds** an image → status **`added — new asset`**; a variant that **stops referencing** one → status **`dropped — no longer referenced`**.
4. A thumbnail that fails to load shows the `?` placeholder (not a failure by itself).

**Fallback (authoritative coverage):** `AssetDeltaResolverTests` + `AssetApplierTests` (see R10/R12) — cite in the log if you SKIP.

### R17 — W5.1: engine-run progress in the status bar

**Steps:** any re-import flow (e.g. R14's setup) → select an HTML → watch the main window's status bar while the engine runs (before the diff window appears).
**Expect:** the status bar walks through `Re-import: Parsing…` → `Re-import: Serviceifying…` → `Re-import: Compiling…` → `Re-import: LoadingAssets…` (each step clears the sub-status line), then the diff window opens. (Fixture runs are fast — the phases may flash by; use a larger real HTML if you can't see them.)

### R18 — ui-improvement item 1: layout (sidebar + splitter, compact rows, panes fill)

**Steps:** open any re-import diff window (any setup, e.g. R4's state) → inspect the layout:
1. The window opens **1280×800**; the element list is in a left sidebar (~320px) separated from the detail column by a thin **drag splitter**; the detail column fills the rest.
2. Drag the splitter: the sidebar narrows/widens live; drag it as far left as it will go — the sidebar **stops at ~220px** (it cannot be crushed to zero) and the detail column still shows everything.
3. Select a row → each list row is now **one compact line**: the status badge, the caption and the change indicator (`✎ source` / `⚙ generator` / `✓ same`) on a single line; hover the row — a **tooltip** carries the id/type/block/meta + change reason.
4. The detail zone is split into three: the **top** (classification line, MALFORMED/identity chips, the id/type/block/… meta in a **2-column grid**, change reason, decision label), the **center** (the 3-pane diff — the panes now **fill the row and grow with the window**, no fixed 220px boxes), and the **bottom** (hunk cards, decision buttons, assets, source HTML — scrollable).
5. Resize the window taller/shorter — the pane row keeps its minimum (~240px), and the top/bottom zones scroll instead of clipping or pushing the panes off-screen.
6. With a CONFLICT row selected (R15's setup), the **hand-merge panel appears in the bottom zone** when you click `Hand-merge…` (regression check — it was built but never added to the visual tree before this item; `Paste CURRENT` / `Paste NEW` / the editor all work and the text round-trips on Apply).

**Expect:**
- Nothing is cut off at 1280×800 or at the minimum window size (960×520); no row of the detail zone overlaps another.
- The splitter is the only thing that resizes the sidebar; the window's own resize grows the detail column (the Star column).
- The hunk cards and source-HTML preview panes keep their fixed heights (120/100px) and scroll inside the bottom zone.
- **Hand-merge panel regression:** for a CONFLICT (or GENERATED_UPDATED) row, `Hand-merge…` shows the editor **visible in the window** (previously it was built but never displayed), and a hand-merged Apply uses the edited text verbatim (R15 step 4 path).

**Fallback (authoritative coverage):** no unit-test coverage for WPF layout — this case is manual-only; the hand-merge semantics themselves (empty box = legal merge, verbatim text) are covered by `MergeRunner` decision-resolution tests (cite R15's fallback line).

### R19 — ui-improvement item 2a: context-window combo (3 / 10 / 50 / All)

**Setup:** a CONFLICT row — R15's setup (hand-crafted HTML with two close changes so the context window visibly changes the hunk count).

**Steps:**
1. Select the CONFLICT row → the "Per-hunk decisions" section now carries a **context combo** (`3 / 10 / 50 / All`) on the right of the section title, defaulting to `3`. With `3` the hunk cards are exactly the engine's own hunks (`entry.Hunks`) — unchanged from before this item.
2. With `3` selected, tick a mixed subset of "adopt NEW" checkboxes (→ HAND-MERGED) and note the pre-filled hand-merge editor content.
3. Change the combo to `10` (then `50`): the hunk list re-diffs (`LineDiff.Diff(current, new, ctx)`) — close changes **merge into fewer, larger hunks** — and the state visibly resets: the decision label goes back to the **classification default (Auto)**, all checkboxes are **unticked**, the hand-merge panel collapses.
4. Tick the hunk(s) in the new list (all / none / mixed) → the decision updates as before (Adopt all / Keep all / Hand-merge), and the hand-merge prefill is composed from the **displayed (re-diffed)** hunks.
5. Switch back to `3` → the hunk cards return to the engine's original hunks and the state **resets again** (Auto, all unticked).
6. Pick `All` → one context-free view (the whole change as at most a few large hunks); no crash, no exception — "All" maps to context 1 000 000, not `int.MaxValue` (which would overflow the DP arithmetic).
7. Select a *different* CONFLICT row → the combo **retains** the last chosen context (window-level selection; it re-diffs that element too); an untouched row's decisions are still Auto.
8. GENERATED_UPDATED / ADDED / REMOVED rows show **no** combo (they have no hunk cards).

**Expect:**
- The combo appears only in the CONFLICT "Per-hunk decisions" section (both the hunks-present branch and the defensive "no hunk data" branch).
- **Reset-on-change is a deliberate, documented choice:** a context change moves hunk boundaries (close changes merge at higher context), so the stored per-hunk tick positions no longer map onto the displayed hunks — the state returns to **Auto** (label + checkboxes visibly re-render), the hand-merge prefill is re-derived from the *displayed* hunks the next time it is requested, and `Apply` never mixes positions from two different hunk lists.
- The hand-merge editor matches the displayed hunks in every context (gap lines verbatim from CURRENT; adopted hunks from NEW).
- The `3` path is byte-identical to pre-item behaviour (engine `entry.Hunks`, context 3).
- Gates: build 0 errors / 339 warnings (baseline); tests 358/358 (engine untouched).

**Fallback (authoritative coverage):** `LineDiffTests` covers the `Diff(old, new, ctx)` semantics — including that adjacent changes merge when the context window spans them and that the context parameter is honoured — cite in the log if you SKIP; the WPF reset behaviour itself is manual-only.

### R20 — ui-improvement item 4: rendered source-HTML preview

**Setup:** a service saved with "Save as Web Page" (so a `<service>_files/` folder with at least one `.css` sits next to the HTML file); pick an element whose content is visibly styled by that CSS (a hymn/reading block with custom font/color/spacing).

**Steps:**
1. Open the re-import diff window and select a row that has a "Source HTML" section (the in-window panes stay raw/truncated — that is the quick reference).
2. Click **Open in browser…** → a "Source HTML — diff preview" window opens.
3. Check the **NEW (this run) — rendered** section: the element renders **live** with the service's CSS applied (fonts/colors/spacing recognizable) — not a wall of tags.
4. Expand the **NEW — raw markup** collapsed section: the escaped raw markup (the parser's stored preview) is still there.
5. Check the **BASE (snapshot) — rendered** section: the snapshot's stored preview (truncated by design) renders in the same CSS shell.
6. Close the preview; open it for a second element (CSS applies again); close the diff window.
7. Repeat with a source file that has **no** `_files` folder (or an unreadable one): the block still renders live (unstyled), no error, and the raw-debug section still works.

**Expect:**
- The rendered NEW section shows the **full** element HTML (the live element's `OuterHtml` when it serializes; the stored preview as fallback) — not the 4KB-truncated preview.
- Stylesheets come from the source file's `<service>_files/*.css` (the full path is passed as the 5th ctor arg from `MainWindow.xaml.cs`, where `ofd.FileName` is in scope); each `.css` is copied to a unique `lsbreimportdiff-<guid>.css` temp path **next to the temp preview page** — the Import Debugger's `LoadAndBuild` pattern — and linked as `<link rel="stylesheet" href="file:///…">` (a `Uri` absolute URI, not a bare Windows path).
- The page is a real temp HTML file (`lsbreimportdiff-<guid>.html`) navigated via `view.Source = new Uri(tmpFile)` — a bare `NavigateToString` cannot load file:// subresources reliably; a failed temp write degrades to `NavigateToString`; a missing WebView2 runtime degrades to the existing read-only TextBox fallback (the page source shown raw).
- No new build warnings; the fully-awaited `Task.Run(async …)` + `Dispatcher.InvokeAsync(async …)` shape is preserved (no CS4014); temp HTML/CSS copies are best-effort deleted on window close.
- Untrusted-HTML note: the rendered sections inline the element markup live — the Import Debugger precedent (accepted trade-off, noted in `BuildPreviewPage`); the raw-debug sections stay escaped.
- Gates: build 0 errors / 339 warnings (baseline); tests 358/358 (engine untouched).

**Fallback (authoritative coverage):** no unit-test coverage for WPF/WebView2 rendering — this case is manual-only; the CSS collection/copy pattern is the same code path as the shipped Import Debugger (`LSBImportWizardUI.LoadAndBuild`).

### R21 — ui-improvement item 2b: line coloring + BASE/CURRENT/NEW reference selector

> **Partially superseded (2026-11-18):** the *mechanics* — the Reference selector, each pane diffed against the selected reference, the "(reference)" pane rendering plain with its suffix, the selector persisting across rows, ADDED → all-green / REMOVED → all-red ghosts — still hold (step 1's selector, and steps 4–7). But the *colors and legend text* in steps 1–3 are stale: the R2-2 rework (run **R32**) replaced the pale palette (`#E6FFCC` green / `#CCE0FF` blue modified / `#FFC8C8` red) with the strong KDiff3-like palette (added `#66E266` · removed `#F26B6B` · modified `#FFD24D` amber with changed-character accents `#1E9E1E`/`#C22B2B`), and the legend now reads `added = green · removed = red · modified = amber, changed characters tinted green (pane newer) / red (pane older)`. Use R32 for the color/legend expectations.

**Setup:** a CONFLICT or GENERATED_UPDATED row whose NEW text differs from BASE and CURRENT in at least three ways — one **changed** line, one **added** line, one **deleted** line (hand-crafted source HTML per R15's recipe, e.g. BASE/CURRENT share line 2, NEW rewrites line 2, adds a line after it, and drops line 4).

**Steps:**
1. Select the row → the pane zone now opens with a **"Reference:" selector** (`BASE / CURRENT / NEW`, defaulting to `BASE`) and a hint (`each pane = its lines vs the reference — added green · modified: only the changed characters green · deleted red`) above the pane grid.
2. With `BASE` selected, inspect the **CURRENT** pane: the changed line is **blue** (`#CCE0FF`, showing CURRENT's text), the line only CURRENT has is **green** (`#E6FFCC`), the line CURRENT dropped (present in BASE) is a **red ghost line** (`#FFC8C8`, showing BASE's text), and untouched lines are plain on white. All in Consolas 11, wrapping, inside the same 1px border as before.
3. Inspect the **NEW** pane the same way (colors relative to BASE).
4. Switch the selector to `CURRENT`: the CURRENT pane is now all plain (it *is* the reference, and its title gains **"(reference)"**); the BASE and NEW panes re-color against CURRENT. Switch to `NEW`: the NEW pane goes plain + "(reference)", the others re-color.
5. Pick an **UNCHANGED** row: both panes render plain regardless of the selected reference (the texts are identical), and the choice **persists** — select another row and the selector still shows the last chosen side.
6. Pick an **ADDED** row with `BASE` selected: the single NEW pane renders entirely green (added vs the absent base). Pick a **REMOVED** row with `NEW` selected: both panes render entirely red (ghost lines — everything the new run dropped).
7. Close and reopen the window → the selector is back at `BASE` (default for a fresh window).

**Expect:**
- Every pane is the **line diff of its text against the selected reference**, computed in the UI via the pure `LineDiff.Diff(reference, pane, 0)` (context 0 → maximal change runs, so pairing stays local per run; no engine change — the engine's `entry.Hunks` remain the CONFLICT/GENERATED_UPDATED (current, new) diff used by the hunk cards).
- Per change run: the i-th reference line pairs with the i-th pane line → **Modified (blue, pane text)**; unpaired pane lines → **Added (green)**; unpaired reference lines → **Deleted (red ghost, reference text)** — the hunk cards below still show the exact old/new sides side by side.
- The pane whose text equals the selected reference is labelled **"(reference)"** and renders all plain (e.g. USER_EDITED rows: BASE text equals NEW text, so `BASE` and `NEW` selections show the same coloring).
- The context-window combo (R19), hunk cards, decisions, assets and source-HTML sections are unaffected; the classification notes still sit below the panes (the pane host is now a `StackPanel`, so the header/grid/notes no longer share one grid cell).
- Gates: build 0 errors / 339 warnings (baseline); tests 358/358 (engine untouched — `LineDiff` is called, never modified).

**Fallback (authoritative coverage):** the diff semantics (line pairing, hunk positions, `Diff(old, new, 0)` run shape, empty-side handling) are covered by `LineDiffTests` — the UI walk over those hunks is the only manual part; the colors/labels are visual and manual-only.

### R22 — ui-improvement item 5: default-action bubble on sidebar rows

**Setup:** any re-import with at least one row per classification (R15's hand-crafted HTML gives CONFLICT + GENERATED_UPDATED; an added block gives ADDED; an untouched one gives UNCHANGED; a user-edited one gives USER_EDITED; a dropped one gives REMOVED).

**Steps:**
1. Open the diff window and scan the element list: every row now carries a **default-action label** between the caption and the source-change indicator (✎/⚙/✓) — distinct from the classification badge on the left.
2. Check each row against the engine's default table (`DefaultDecisionFor`, the mirror of the differ's `DefaultDecision`):
   - GENERATED_UPDATED → **`→ NEW`** in green
   - ADDED → **`+ add`** in green
   - USER_EDITED → **`keep`** in neutral gray-blue; REMOVED → **`keep`** in neutral gray-blue
   - CONFLICT → **`keep ⚠ review`** in amber — visibly the one row type that needs attention
   - UNCHANGED / USER_OWNED → **`—`** in gray (no action)
3. Confirm the row layout is intact (item 1's compact card): badge left, caption fills the middle (ellipsized if long), the two right-hand labels do not clip or wrap at any reasonable window width; the row tooltip (type · block · change reason) still shows on hover.
4. Verify the label is the *default* (what "Apply defaults…" would do for that element) — e.g. a CONFLICT row's default is KeepCurrent (hence `keep ⚠ review`), while a GENERATED_UPDATED row's is AdoptNew (hence `→ NEW`).

**Expect:**
- Every row shows a default-action indicator consistent with the table above; CONFLICT rows are visually distinguishable as "needs review" (amber).
- The label is static (the classification default) — the stretch goal of tracking the user's live per-element choice is intentionally not implemented; the detail pane's decision label already shows the effective choice.
- Gates: build 0 errors / 339 warnings (baseline); tests 358/358 (engine untouched — `DefaultDecisionFor` was already in the UI as the mirror of the engine default).

**Fallback (authoritative coverage):** the default table itself is covered by the engine's `ThreeWayChunkDiffer` tests (classification → `DefaultDecision`); the label mapping and colors are visual and manual-only.

### R23 — ui-improvement item 3: hover preview on asset thumbnails

> **SUPERSEDED (2026-11-17 — see R29).** The 300ms hover popup described below was **removed** by R2-3
> (round 2): the thumbnail interaction is now hover → magnifying-glass cursor, click → shared preview
> window. Keep this case as the historical record of the round-1 behavior; run **R29** for the
> current behavior.

**Setup:** a re-import with at least one element whose asset delta contains an **added or replaced** asset (staged-bitmap variant) and, ideally, an **unchanged** asset that resolves to an on-disk `CurrentPath` (file variant); plus one asset whose image cannot be loaded (the `"?"` placeholder row).

**Steps:**
1. In the detail pane's asset section, rest the mouse over a real thumbnail and hold ~0.3s: a preview popup appears **to the right of the thumbnail** showing the same image at up to 480×360 (uniformly scaled, in a 1px-bordered white box).
2. Move the mouse off the thumbnail → the popup closes immediately (MouseLeave).
3. Hover a different thumbnail: the preview follows it (the old one closes, the new one appears after the delay).
4. Hover the `"?"` placeholder row → **no** preview appears (no handlers on it).
5. While a popup is open, confirm the decision controls in the detail pane (checkboxes / buttons / hand-merge editor) keep and regain focus normally — the popup never steals focus (`Focusable = false`), and the mouse wheel still scrolls the list as usual (the popup closes on mouse-out, so it never sits over the list long enough to capture scroll).
6. Select a different element (detail rebuild) with a popup open → the popup closes; it does not linger pointing at a discarded thumbnail.
7. With the window near the screen's right edge: the preview still appears (WPF flips the placement when it would go off-screen).

**Expect:**
- A clearly larger preview (≥ 4× the 28px thumb) within ≈ 0.5s of resting on the thumbnail; dismisses on mouse-out; the `"?"` placeholder shows nothing.
- No focus loss from the decision controls; no scroll-wheel capture.
- One shared popup instance is reused (no per-row popup objects); the 300ms `DispatcherTimer` is the only delay (spec 200–400ms).
- Gates: build 0 errors / 339 warnings (baseline); tests 358/358 (engine untouched — pure UI; the image source is the already-computed `ThumbImageFor` result, no new asset loading).

**Fallback (authoritative coverage):** the image-source resolution (`ThumbImageFor`: staged-bitmap → on-disk `CurrentPath` → `"?"`) is the same code path already exercised by the shipped asset rows (R16); the popup behavior is visual and manual-only.

---

### R24 — ui-improvement R2-1: splitter is visible and controls both panes

**Setup:** the re-import diff window open with a few elements in the sidebar (any re-import), on a window wide enough (≥ ~800px) that both the sidebar and the 3-way diff are comfortably visible.

**Steps:**
1. At the boundary between the sidebar (element list) and the 3-way diff there is now a **visible, solid vertical bar** (≈7px, neutral `#C8C8C8`) — not an invisible sliver. It is easy to find and grab.
2. Hover the bar → the cursor becomes a left/right resize affordance (WPF `SizeWE`). Press and drag **left**: the sidebar narrows and the 3-way diff widens. Drag **right**: the sidebar widens and the 3-way diff narrows. Both panes visibly trade width.
3. Drag the sidebar toward its minimum: it stops at ≈220px and will not go below — the detail panes keep their width.
4. Drag the sidebar very wide: it stops once the detail (3-way diff) column reaches ≈380px — the detail panes cannot be squeezed out; the sidebar can't swallow the whole window.
5. After a drag, resize the whole window larger/smaller: the 3-way diff (Star column) re-fills the remaining width; nothing clips.

**Expect:**
- The splitter is a distinct, grabbable vertical bar (no longer `Background="Transparent"`).
- Dragging trades width between the sidebar **and** the 3-way diff — both change (the "it should control the widths of both" ask).
- Sidebar clamps at 220px min; the detail column keeps a 380px min (neither pane can be eliminated).
- No other regression: element selection, the 3-way diff, and the decision controls all still work.
- Gates: build 0 errors / 339 warnings (baseline); tests 358/358 (pure UI — no engine change).

**Note:** WPF can't run headless, so this is manual-only. The mechanism is the canonical two-column `GridSplitter` (resizable sidebar column + Star detail column) plus the `Splitter_DragCompleted` clamp (`SidebarMinWidth` 220 / `DetailMinWidth` 380).

---

### R25 — ui-improvement R2-6: merge defaults — unedited dropped → REMOVE, user-edited dropped → CONFLICT

**Setup:** a project imported from a source file, with at least one generated element whose body you can edit in the project, and a second generated element you will leave untouched. Then edit the source so **both elements disappear from the new run** (e.g. delete the source block/section that generates them) and re-run the import from the edited source. The diff window opens on two dropped elements:

- **A — the one you edited** (your project copy ≠ snapshot copy): must classify **CONFLICT**.
- **B — the one you left untouched** (your copy == snapshot copy): must classify **REMOVED**.

**Steps:**
1. Sidebar row A: classification badge **CONFLICT**, action label **amber "keep ⚠ review"** (keep-current is the default — it needs a review, it is not auto-removed).
2. Sidebar row B: classification badge **REMOVED**, action label **red "- remove"** (remove-from-project is now the default — the R2-6 change).
3. The sidebar filter **"Removed"** lists **B only**; A is found under **"Conflicts"** (a user-edited drop is a conflict you resolve, not a plain removal).
4. Select **row A** (CONFLICT): 3 panes **BASE | CURRENT | NEW** — NEW is empty (the element is absent from the new run), and the body shows as one changed hunk (the whole body, via the pseudo-hunk path). The decision row has the usual **Adopt all (NEW) · Keep all (current) · Hand-merge…** buttons **plus a "Remove from project" checkbox, unchecked by default**.
5. On row A, tick **Remove from project** → the decision label reads **"Decision: REMOVE from project — the element will not be in the merged output"**. Now click **Keep all (current)** → the checkbox unticks itself and the label returns to the keep-current text (picking a content strategy cancels the remove).
6. Tick **Remove from project** again and apply (A in the selection) → after the merge, element A is **gone from the project** (a Delete entry is omitted from the output).
7. Re-run the import with the same source; select **row B** (REMOVED): 2 panes **BASE | CURRENT** (identical, since you did not edit it) and the **Decision** section: *"This element was removed from the source and you did not edit it — it is removed from the project by default (R2-6). Uncheck to keep it in the project as-is."* The **"Remove from project" checkbox is checked by default** and the label reads **"Decision: REMOVE from project"**.
8. Untick it → the label becomes **"Decision: KEEP in project (the element stays as-is)"**.
9. Re-check it (back to default) and **Apply defaults…** → after the merge, B is **removed from the project**; a further re-import of the same source shows neither A nor B as a change (idempotent).
10. Repeat step 7 but leave B **unticked** and apply → B **stays in the project byte-exact** (its current text, unmodified).

**Expect:**
- The two dropped elements get **different** defaults: unedited → **REMOVE** (red "- remove", checkbox pre-checked); user-edited → **CONFLICT** (amber "keep ⚠ review", keep-current default) — the "unedited + dropped → remove; user-edited + dropped → the user picks" ask.
- A CONFLICT drop offers every strategy: adopt / keep / hand-merge **and** remove (the checkbox; checked → `ChunkDecision.Delete`, and any content button unticks it).
- A REMOVED drop offers the same override in the other direction: default remove, untick → keep.
- `Apply defaults…`: CONFLICT → keep-current; REMOVED → remove. Per-element overrides win over the defaults.
- Engine side (unit-tested): `ThreeWayChunkDifferTests.Removed_UserEdited_BecomesConflict` plus the `DefaultDecision` flip (`REMOVED → Delete`) in both `ThreeWayChunkDiffer` and `MergeRunner`.
- Gates: build 0 errors / 339 warnings (baseline); tests **359/359** (was 358 — R2-6 added one engine test).

**Note:** WPF can't run headless, so this is the manual half of R2-6; the classification split itself is covered by the unit tests above.

---

### R26 — ui-improvement R2-5: rendered HTML is the main display; raw markup is a debug button

> **Superseded (2026-11-18):** R3-2 (case **R34**) swapped the preview column order to **BASE | NEW** — the zone header, the in-app columns, and the raw-debug window now read BASE (left) | NEW (right). Steps 1/3 below quote the order that was in force when this case was written.

**Setup:** the re-import diff window open, with at least one element that has source HTML (any typical generated element) and, ideally, one element with no stored source HTML (e.g. a plain text element). Best with a source saved via Chrome so the `<service>_files/*.css` sidecar exists (the styled case).

**Steps:**
1. Select an HTML element row. A new zone appears **immediately** — between the 3-way panes and the bottom controls: a header **"Source HTML — rendered (NEW | BASE)"** with **"View raw (debug)…"** and **"Open in browser…"** buttons, and below it a live rendered preview in **two side-by-side columns: NEW (this run) — rendered | BASE (snapshot) — rendered**. No click-through needed — the rendered view is the main display (R2-5).
2. The render is **styled**: the service's `_files/*.css` sidecar applies (the wizard's file:// pattern) — with a Chrome-saved source it should look close to the service page itself.
3. Click **"View raw (debug)…"**: a non-modal window "Source HTML — raw markup (debug)" opens with two read-only panes (NEW — full element markup | BASE — stored preview). This is where the raw text went (it used to be the main content in the bottom zone). Close the debug window; the diff window is unaffected.
4. Click **"Open in browser…"**: the standalone rendered window (item 4) opens — it now renders **side-by-side** too (same page as the main display).
5. Switch between rows: the main preview updates per element. An element with no stored source HTML shows a placeholder in the zone ("No source HTML stored for this element — …") with both buttons **disabled** — the zone stays visible (layout is stable).
6. On a machine without the WebView2 runtime (or if its init fails): the zone shows a **read-only raw fallback** instead, headed "WebView2 is unavailable on this machine — raw HTML below." — and "View raw (debug)…" (plain WPF) still works.
7. Close the diff window → the temp page (`lsbreimportdiff-main-*.html`) and the cached CSS temp copies are deleted from the temp folder (best effort).

**Expect:**
- The rendered side-by-side HTML is visible the moment an element is selected — it is the main content, replacing the raw markup as the thing you see first.
- The raw markup is available on demand (the debug window, and the `<details>` sections inside the browser page) — never the main content.
- The plan's acceptance (R2-5): selecting an element immediately shows its rendered (styled, side-by-side) HTML as the main preview; a button opens the raw markup for debugging; **with no `_files` CSS the block still renders (unstyled but live) and the raw-debug view still works** — verify this too by pointing at a source with no sidecar folder.
- Gates: build 0 errors / 339 warnings (baseline); tests **359/359** (R2-5 is UI-only — no engine change).

**Note:** WPF can't run headless, so this is manual-only. Mechanism: four-row detail Grid (XAML), one persistent lazily-created WebView2 with a generation guard (`RefreshPreview`), side-by-side `BuildPreviewPage`, per-selection temp file:// page + CSS copies cached for the window lifetime and cleaned on close (`Preview_Closing`), and the non-modal raw-debug window (`PreviewRaw_Click`).

---

### R27 — ui-improvement R2-4: scrollable 3-way panes + progressive context ±10

**Setup:** the re-import diff window open, with at least one **long** element (60+ lines of body) that the new run modified (CONFLICT or USER_EDITED), ideally with a change in the middle of the body — so there are many context lines both before and after the change. A short element is fine for the scrolling half; a long one is needed to see the context windowing.

**Steps:**
1. Select the long element. The pane header row now reads **Reference: [BASE ▾] · each pane = its lines vs the reference — added green · modified: only the changed characters green · deleted red · Pane context: [-10] 10 [+10]** (the R2-4 controls, right of the legend). The 3-way panes are **bounded** — for a long body, each pane shows a **vertical scrollbar** (before R2-4 the text ran past the window bottom with no way to scroll).
2. At the default context of **10**, each pane shows the changed lines (green/blue/red) plus up to 10 context lines either side; every omitted stretch is collapsed to one italic gray marker: **"… N lines hidden — click +10 to reveal"** (one marker per omitted stretch, N = that stretch's length).
3. Click **+10** → the label reads 20 and the marker(s) shrink or vanish as more lines appear; the changed lines stay colored where they are. Keep clicking **+10** until the whole body is visible (the markers are gone) — the pane scrolls through it.
4. Click **-10** the same number of times → back to 10 and the original markers with their original N (deterministic — the same context value always renders the same view).
5. Click **-10** until the label reads **0**: only the changed lines remain, all context collapsed into markers. One more **-10** leaves the label at **0** (floored, never negative).
6. At any context, switch the **Reference** selector (BASE → CURRENT → NEW): the panes re-diff against the new reference and the window is re-applied to the new diff (marker counts can change; changed lines are always shown).
7. The **Pane context** value persists when you switch rows and back (window-level, like the reference selector). Clicking the context buttons never touches the element's decisions — the CONFLICT hunk cards and their item-2a **context combo (3/10/50/All)** still work exactly as before and independently (that combo still resets the element's decisions when changed; the pane buttons do not).
8. A pane with no changes at all (e.g. the BASE pane when the reference is BASE, or an ADDED pane) shows its **full text, no markers** — windowing only applies where there is a change to focus on — and it scrolls like the others.
9. Resize the window: the pane row keeps its share (Star row), the inner scrollbars appear/disappear with the content, and the rendered-HTML preview zone (R2-5) and the bottom decision zone are never overlapped by the pane text.

**Expect:**
- The 3-way panes scroll (root cause: `panesHost` was an unbounded `StackPanel`, so the panes' `ScrollViewer`s never activated; it is now a three-row Grid — Auto header / **Star body** / Auto note).
- "Add context" reveals more lines above/below the change (+10 at a time) and "remove context" trims them back (−10, floor 0); the change stays visible and marked; the markers always state how many lines are hidden.
- The item-2a hunk-context combo (CONFLICT cards) is untouched and stays distinct from the pane context.
- Gates: build 0 errors / 339 warnings (baseline); tests **359/359** (R2-4 is UI-only — the window is computed in the UI around the change runs; no engine change).

**Note:** WPF can't run headless, so this is manual-only. Mechanism: `panesHost` three-row Grid (XAML) with the pane grid in the bounded Star row; `WindowPaneLines` (pure UI helper beside `MergedAgainstReference`) keeps every changed line plus N context lines and collapses omitted stretches into `LineClass.Omitted` marker rows (light-gray, italic); the header carries **Pane context: [-10] value [+10]** (`MakeContextStepButton` / `PaneContextStep_Click`) which steps `_paneContext` (default 10, floor 0) and re-renders the pane grid in place only — `AddDetailNote` split into `MakeDetailNote` so the classification notes can take the Grid's Auto note row.

---

### R28 — ui-improvement R2-2: intra-line (character-level) highlighting of modified lines

> **Superseded (2026-11-18):** the R2-2 REWORK replaced the pale `#E6FFCC` character tint with the strong KDiff3-like palette + direction-aware, reference-keyed coloring — run **R32** for the current behavior (the `CharDiff` engine mechanics — LCS, merge gap, DP cap — are unchanged and still apply).

**Setup:** the re-import diff window open, with an element whose new run modified a line by a **small** edit — a word inserted or a word reworded (e.g. a caption line `Hello world!` → `Hello ladies world!`, and one with a reworded word, `Hello world!` → `Hello folks!`). A CONFLICT or USER_EDITED row with such a line in the body is ideal; the same line also appears in the 3-way panes.

**Steps:**
1. Select the element. In every pane, the **modified** lines no longer carry the old whole-line blue tint: the line is plain **except the changed character region(s), which carry the added-green** (the same `#E6FFCC` green as Added lines). The pane legend in the header row now reads `added green · modified: only the changed characters green · deleted red`.
2. Plan acceptance, word insertion: a line `"Hello world!"` → `"Hello ladies world!"` highlights **only the inserted word plus one space** — `"Hello"` and `"world!"` are plain. (The space may sit on either side of the word — the diff has two equally valid alignments — but nothing else on the line is tinted.)
3. Plan acceptance, reworded word: `"Hello world!"` → `"Hello folks!"` highlights **`folks` as one region** — the shared letters (`o`, `l`) do **not** split it into `f` + `ks`.
4. Two small edits far apart on one line (e.g. a rename on the left and a changed literal on the right) stay **separate** green regions — each edit is individually visible.
5. **Pure** added lines (whole line green) and **deleted** ghost lines (whole line red) are unchanged from before — R2-2 only affects modified line pairs.
6. Switch the **Reference** selector (BASE → CURRENT → NEW): the modified lines re-pair against the new reference and the highlighted regions follow (the same line can be "modified" vs BASE but plain context vs NEW, or vice versa).
7. Long / minified lines render instantly; a pathologically long line (beyond the diff grid cap) degrades to the old **whole-line** green instead of freezing the window.
8. R2-4's context windowing, the CONFLICT hunk cards (item 2a), and the R2-5 rendered preview all behave exactly as before — the intra-line highlight is only inside the pane line rendering.

**Expect:**
- A modified line shows **only its changed characters** tinted green — the rest of the line plain — instead of the whole-line tint (the exact complaint of R2-2).
- The two plan acceptance examples behave as specified (inserted word → one region; reworded word → one region, not fragments).
- Pure add/delete lines keep today's whole-line behavior; unchanged lines stay plain.
- Gates: build 0 errors / 339 warnings (baseline); tests **370/370** (new baseline — 11 new `CharDiff` engine tests; the UI wiring is WPF-only).

**Note:** WPF can't run headless, so this is manual-only. Mechanism: new pure engine utility `CharDiff` (`LutheRun\ReImport\CharDiff.cs`, the `LineDiff` precedent) — LCS over characters with the same deterministic tie-break as `LineDiff`, changed fragments merged across ≤ 3 unchanged characters, and a 4M-cell grid cap that degrades to one whole-line region. The UI: `PaneLine.RefText` carries the paired reference line (set in `MergedAgainstReference` for the Modified pairs), and `MakeLinePane` renders Modified lines as plain `Run`s with the changed regions tinted via `AppendCharHighlightedRuns` (`CharDiff.ChangedRegions` → `Run`s with the added-green). The old `LineModifiedBrush` (whole-line blue) is gone; the pane legend text was updated to match.

---

### R29 — ui-improvement R2-3: magnifier cursor + click-to-open asset preview

**Setup:** the re-import diff window open, with at least one element that references image assets — ideally one row that resolves to a local file (a real 28×28 thumbnail) and, if available, one asset whose name does not resolve (a "?" placeholder row). Any CONFLICT / USER_EDITED / REMOVED row with an Assets section works.

**Steps:**
1. Hover over a **real** thumbnail: the cursor changes to a **magnifying glass** (the new `Cursors\magnifier.cur` asset — glass lens with a handle, hotspot at the lens center). Moving the mouse off restores the normal arrow.
2. **Click** the thumbnail: a **non-modal preview window** opens centered on the diff window — bold asset-name caption at the top, the image filling the rest (default 700×560, freely resizable down to 320×240). The diff window stays fully usable: the list scrolls, other rows can be selected.
3. While the preview is open, click a **different** thumbnail: the **same** window refreshes in place (title and image change) — no second window is created.
4. Click the **same** thumbnail again: the preview window **closes** (toggle-off).
5. Reopen the preview and press **Esc** (window focused): it closes. The window's **X** button closes it too.
6. With the preview open, select a **different element** in the list: the preview **closes** and the new element's asset rows build — no orphan window lingers.
7. Hover a **"?" placeholder** cell: **no** cursor change and **no** click action — nothing opens.
8. Drag the preview window larger: the image scales **uniformly** (no distortion); the caption stays docked at the top.
9. Everything else — list, 3-way panes (R2-2 highlighting, R2-4 context), the R2-5 rendered preview, the decision controls — behaves exactly as before; the old 300ms hover popup is gone entirely.

**Expect:**
- Real thumbnails: hover → magnifying glass; click → a clearly larger preview (the R2-3 acceptance pair).
- The preview dismisses by clicking the same thumbnail again, Esc, X, or switching element (acceptance: "dismissed").
- Placeholder rows show no magnifier and open nothing (acceptance).
- No focus loss into an unusable state and no scroll-wheel capture: as a real owned window it can never sit over the list; the diff window stays operable throughout (acceptance: "no focus loss, no scroll-wheel capture").
- Gates: build 0 errors / 339 warnings (baseline); tests **370/370** (unchanged — R2-3 is WPF-UI-only, no engine code, so no new tests).

**Note:** WPF can't run headless, so this is manual-only. Mechanism: item 3's flaky 300ms `DispatcherTimer` + shared `Popup` machinery is **removed**. `Thumb_MouseEnter` / `Thumb_MouseLeave` now only set/clear the `Border`'s `Cursor` (the whole 28×28 cell is live; the handlers sit on the Border, not the inner `Image`), and `Thumb_Click` (`MouseLeftButtonUp`, `Tag` = asset name) drives **one** shared non-modal `Window` (`Owner = this`, `ShowInTaskbar = false`, `CenterOwner`), created once and refreshed in place — re-clicking the same thumbnail toggles it shut, and `BuildDetail` closes it on element switch. The magnifier is a real `.cur` asset: `SlideCreater\Cursors\magnifier.cur` (a generated 32×32 cursor, hotspot at the lens center), registered as a WPF `<Resource>` and loaded once via `Application.GetResourceStream` → `new Cursor(stream)` into a cached static; if the asset is ever missing it falls back to `Cursors.Hand` (the plan's documented substitute). Being a real owned window, it also auto-closes when the diff window closes.

---

### R30 — ui-improvement R2-5 (rework): the previews are actually populated by default

> **Note (2026-11-18):** R3-2 (case **R34**) later swapped the column order to **BASE | NEW** — step 1 quotes the pre-R3-2 zone header; the populated-by-default behavior this case verifies is unchanged.

**Setup:** a project where a re-import has produced at least a few **modified or added** elements, open the diff window on one of them (CONFLICT / ADDED / USER_EDITED all work). Best with a source saved via Chrome (so the `<service>_files/*.css` sidecar exists) and, if the service has one, an **unthemed creed** element (a creed not in the themed list) plus one element that is purely **inferred** (auto-generated, no source markup of its own).

**Steps:**
1. Select an element row. The "Source HTML — rendered (NEW | BASE)" zone appears with the **NEW column populated and rendered** — the element's source markup, styled by the service CSS sidecar. Before this rework the NEW column was **always blank** (the root cause: the NEW-side marker chunks never had their source DOM attached — `chunk.Source` / `chunk.SourceHtmlPreview` had no production writers, the parser's live DOM was discarded after the marker parse — and the in-app WebView2 was also being initialized before the window was shown, which renders blank even when content is present).
2. The **BASE column** shows the same element's stored snapshot preview (the side the snapshot always had). For elements whose snapshot marker id no longer matches, the BASE column is **still found** (the lookup now joins on the 16-hex `src` fingerprint prefix, the generator's own join key, not only the marker id).
3. Click **"View raw (debug)…"**: the NEW pane now shows the element's **full serialized markup** (not empty), the BASE pane the stored preview.
4. Click **"Open in browser…"**: the standalone window shows the NEW column populated as well (it worked before only by luck of ordering; now both windows share one proven ordering).
5. Select a **purely inferred** element (no source markup): the zone shows the honest placeholder "No source HTML stored for this element — the parser did not capture markup for it (or this element is not HTML)." with both buttons **disabled**. This is the *correct* empty state, not the old always-blank bug.
6. If the service has an **unthemed creed** element: it now shows its source HTML in the NEW column and the debug window (before the rework the parser never attached source markup to unthemed creeds, so they were always "no source").
7. Switch between rows quickly: the preview tracks the selection (a generation guard drops stale renders), no blank flash of a previous element lingers.
8. Everything else — the 3-way panes, R2-4 context windowing, R2-2 highlighting, the decision controls — behaves exactly as before; only the NEW-side content and the BASE lookup changed.

**Expect:**
- The NEW column is **populated by default** for every element that has source markup — the R2-5 acceptance: "it should be loaded by default" (the browser button working while the in-app pane was blank is no longer possible — both share the attach → show → init → navigate ordering).
- Elements that genuinely have no source (inferred / auto-generated) show the honest placeholder — the distinction between "no source captured" and "the bug" is now real.
- The BASE lookup survives a marker-id mismatch via the `src` fingerprint join (the correlation the Import Debugger does).
- Gates: build **0 errors / 339 warnings** (baseline); tests **379/379** (baseline 370 + 9 new `BridgeSourceElements` engine tests, incl. the fixture end-to-end "NEW-side chunks carry the source DOM" assertion).

**Note:** WPF can't run headless, so this is the manual half of the R2-5 rework; the correlation itself is engine-tested. Mechanism: new production bridge `PipelineRunner.BridgeSourceElements` (keyed on `ElementFingerprinter.ShortSrc` the way the generator keys its markers — skip `FilterFromOutput` / `XenonAutoGen`, 0-based intra-type counter) runs in `RunAsync` where the parser's live `ServiceElements` DOM used to be **discarded**; it sets `chunk.Source` (the live DOM — `OuterHtml` is the rendered NEW preview) and `chunk.SourceHtmlPreview` (4 KB-capped, the snapshot builder's bound). The UI: `RefreshPreview` now **attaches the WebView2 before init** and, on the constructor's pre-`Show()` render, defers init + navigate until the window is visible (`Window_IsVisibleChanged` flushes one pending request, gen-guarded) — mirroring the proven `ShowHtmlInBrowser` ordering. `LookupBasePreview` joins on the `src` prefix (`chunk.SourceFingerprint` vs `se.Fingerprint.Substring(0,16)`). The parser's unthemed-creed branch now sets `SourceElements` (parity with the themed branch), and `ItemAsEnumerable` null-guards.

---

### R31 — ui-improvement R2-4 (rework): whole-file view + cross-pane scroll sync

> **Note (2026-11-18):** R3-1 (case **R37**) later removed the **View: Element | Whole file** combo — the panes are now always whole-file, windowed around the element's span by the Pane context stepper (steps 1, 2, and 8–11 quote the removed combo and its two modes; the Reference combo and the stepper are now always visible in every classification). The behaviors this case verifies — the per-side span tint (exact marker range, side-keyed hint, never borrowed) and the cross-pane scroll sync — carry into R37.

**Setup:** the re-import diff window open, on a run where at least two of BASE / CURRENT / NEW have whole-file text (any re-import of an existing project — the new run typically produces NEW and CURRENT text, and the snapshot provides BASE). Select an element whose chunk sits **in the middle of the file** (not the first or last element) so there is substantial source above and below it. Ideally the run also has a **REMOVED** row and/or a **USER_OWNED** row (for the per-side span-tint checks in steps 4–5).

**Steps:**
1. Select the element row. The pane header now starts with a new **View: [Element ▾]** combo (R2-4), followed by the usual **Reference** selector and **Pane context [-10] 10 [+10]** controls, and the always-visible color **legend** — Element mode renders with the strong KDiff3-like reference-keyed coloring (R32) plus the context windowing.
2. Set **View → Whole file**. The element panes are replaced by one pane **per side that has file text** — typically **BASE (snapshot) — whole file | CURRENT (project) — whole file | NEW (new run) — whole file** — each showing the side's **entire file**: the header block, every element, the boilerplate — not just the selected element's chunk. Scroll to the very top and bottom of a pane: you see the file's first and last lines (before this rework the element's chunk was all you could see).
3. The selected element's span is tinted **amber** (pale-yellow fill, 2px amber left edge) on every pane where the element can be located — for a marked element present on all sides, the amber block is visible in all three panes, and each pane title reads **"… (element span tinted)"**. The tint is exactly the element's marker range (start marker to end marker), not the whole file.
4. On a **REMOVED** row (element absent from the new run): the amber tint appears on the **BASE** pane (and CURRENT, where the element still exists) — and **not** on the NEW pane. The tint is never "borrowed" onto a side whose file the stored hint doesn't belong to.
5. On a **USER_OWNED** row (user-added, unmarked text): the amber tint appears on the **CURRENT** pane only.
6. Scroll any whole-file pane (mouse wheel or scrollbar): the **other whole-file panes follow** — the line at the top of the pane you scrolled lands at the top of the partner panes (or the nearest equivalent line). Scrolling is stable: no oscillation, no runaway feedback.
7. With sides of **different line counts** (e.g. the new run dropped a large element, or you added lines in the project): the sync still lines up by **line correspondence**, not pixel offset — equal lines pair 1:1, and deleted/inserted lines clamp to their nearest counterpart. Scroll to the amber span in one pane; the partner panes land on their own span (or nearest line), with the same logical region in view.
8. In Whole file mode the **Reference** combo and the **Pane context** stepper are **hidden** (they only apply to Element mode); the color **legend** is still visible (the reference-keyed coloring applies in Whole file mode too — R32 step 5) — the header shows the View combo, the legend, and the panes.
9. Set **View → Element**: the element-mode panes return exactly as before (reference-keyed coloring, context windowing, character highlighting), the Reference/legend/stepper controls reappear, and the element-mode panes do **not** cross-scroll (context-windowed panes have no stable 1:1 line correspondence — sync is a whole-file-mode feature).
10. Switch rows (and back): the **View** selection persists across rows (window-level, like the Reference selector), the panes rebuild in place, and the classification notes below the panes keep their position.
11. On a run with **no base snapshot text** (e.g. a first import), Whole file mode shows only the panes that have text (CURRENT | NEW). On a run with **no file text at all**, it shows the note *"No whole-file text to display for this run."*

**Expect:**
- **Whole-file view** (R2-4 acceptance: "view more source … above/below … to ultimately see the entire file if required"): each side's entire file is viewable in its own pane, with the selected element's span still findable inside it (amber tint, per-side correct — the exact marker range where the markers exist, the side-keyed stored hint otherwise, and no tint on a side where the element is absent).
- **Cross-pane scroll sync** (acceptance: "scrolling 1 view scrolls the other") with a line-count-tolerant mapping: equal lines pair 1:1; deletions/insertions clamp to the nearest counterpart; unequal line counts never break the sync (engine: `LineDiff.MapLines`, pure and total — degrades to a proportional map past the DP cell cap rather than throwing).
- Element mode is untouched (the toggle only swaps the pane grid and the header controls), and the reference-keyed coloring / context windowing / R2-2 character highlight all behave exactly as before in Element mode.
- Gates: build **0 errors / 339 warnings** (baseline); tests **393/393** (baseline 379 + 8 new `LineDiff.MapLines` tests + 6 new `XenonMarkerParser.TryFindSpan` tests — the two pure engine pieces behind this item).

**Note:** WPF can't run headless, so this is the manual half of the R2-4 rework; the line correspondence and span location are engine-tested (`LineDiffTests.MapLines_*`, `XenonMarkerParserTests.TryFindSpan_*`). Mechanism: window-level `_paneView` (`PaneView.Element | WholeFile`) driven by `MakeViewCombo` / `ViewCombo_SelectionChanged`; `RebuildPaneGrid` dispatches `MakeWholeFilePanes` vs `MakeElementPanes` and swaps the grid in place (the classification notes below keep their row); the element-mode header controls are wrapped in `_elementHeaderControls` and collapsed in Whole file mode. `MakeWholeFilePane` renders the side's entire file **1:1 — exactly one `Border` child per line** (Consolas 11, wrapped, `MinHeight` 15), so a rendered-row index is a file-line index; the amber span tint (`ChunkSpanBrush` `#FFF1B8` fill + `ChunkSpanEdgeBrush` `#E0B84F` 2px left edge) comes from `XenonMarkerParser.TryFindSpan` on that side's own text (exact marker range; the id is matched as a quoted attribute, so `el-1` never matches `el-12`), falling back to the chunk's stored `LineStart/LineEnd` **only on the side that hint was parsed from** (`StoredHintAppliesTo`: USER_OWNED → CURRENT, REMOVED → BASE, PAIRED/ADDED → NEW). Sync: `WholePane_ScrollChanged` (whole-file mode, ≥ 2 panes) finds the top visible line of the scrolled pane (`TopLineAt` walking the host children), converts it to each partner's line through the precomputed `LineDiff.MapLines` maps (`_syncMaps[i*4+j]`), and scrolls the partners to `OffsetOfLine(...)` under the re-entry guard `_syncLock` (skipping panes not yet measured — `ViewportHeight <= 0`); element-mode rebuilds clear `_syncPanes` / `_syncMaps`.

---

### R32 — ui-improvement R2-2 (rework): strong KDiff3-like palette + direction-aware reference-keyed coloring

> **Note (2026-11-18):** R3-1 (case **R37**) later removed the **View: Element | Whole file** combo — steps 1, 4, and 6 describe the coloring in the two modes as separate views; the panes are now always whole-file and reference-keyed (exactly the Whole file mode coloring this case verified, now the only mode, windowed around the element's span). The reference-keyed coloring this case verifies is unchanged.

**Setup:** the re-import diff window open. An element is needed whose selected side contains at least one **modified line** (present on both the pane and the reference, different text), at least one **pane-only line**, and at least one **reference-only line** — a GENERATED_UPDATED / CONFLICT element typically has all three. It also helps to have a second reference to switch to (e.g. BASE vs NEW) so the direction can be watched flipping.

**Steps:**
1. **Element mode** (View: Element). Select a GENERATED_UPDATED element with **Reference: BASE** (the default).
   - The **BASE** pane is the reference itself: all plain (no line coloring, no ghosts) — its own text only, and its title carries the **"(reference)"** suffix.
   - In the **NEW** pane (newer than BASE): pane-only lines (NEW has, BASE doesn't) are **strong green** whole-line (fill `#66E266`); reference-only (ghost) lines (BASE has, NEW dropped) are **strong red** whole-line (`#F26B6B`, showing BASE's text); modified lines are **strong amber** (`#FFD24D`) with ONLY the changed characters tinted a **dark green** (`#1E9E1E`) — e.g. `int x = 10;` vs `int x = 20;` shows the `20` region dark green on the amber line, the rest of the line plain.
   - The **CURRENT** pane (also newer than BASE) colors in the same direction: green pane-only lines, red ghost lines, amber modified with dark-green character accents.
2. **Switch Reference → NEW**: the NEW pane becomes plain with the **"(reference)"** suffix; the BASE and CURRENT panes are now both OLDER than the reference and their direction flips — a line they have and NEW does not (pane-only) is **strong red** (removed going to the newer reference — the old code showed these green, as if added: the "logic doesn't quite seem right" bug), ghost lines (NEW's additions) are **strong green**, and modified lines are amber with the changed characters tinted **dark red** (`#C22B2B`) — from the older pane's side those characters are what was removed. The panes rebuild in place; nothing freezes or throws.
3. **The two original plan examples still hold** (R28's acceptance, now in the new palette): `"Hello world!"` → `"Hello ladies world!"` tints **only the inserted word (plus one space)**; `"Hello world!"` → `"Hello folks!"` tints **`folks` as one region** (the shared letters do not split it into `f` + `ks`) — in a newer pane both accents are the dark green on an amber line.
4. **Whole file mode** (View: Whole file — R31's panes): the reference-keyed coloring now **applies here too** (plan: "The R2-2 reference-keyed coloring applies in both modes"):
   - Each whole-file pane is colored against the **selected reference's whole file**: added lines = strong green, removed = strong red, modified = amber + direction-aware character tint — e.g. with Reference BASE, the NEW whole-file pane shows every line NEW added since BASE green, every line it dropped red, and modified lines amber with dark-green accents.
   - The element **span tint** (pale amber `#FFF1B8` + 2px left edge, R31) is still visible: on plain (context) lines it keeps its full amber fill; on colored (green/red/amber) lines the **diff class owns the background** and the span keeps only the **2px amber left edge** — the element stays findable without hiding the diff color.
   - **Scroll sync (R31) is unaffected** — the coloring adds no lines: each whole-file pane is still strictly 1:1 with its own file's lines (reference-only lines are skipped in whole-file mode, not ghosted), so a rendered-row index is still a file-line index.
5. **Whole-file coloring guard:** on a run where the selected reference side has **no whole file** (e.g. a first import with no BASE file), the whole-file panes render **uncolored** (plain white; span tint, scroll sync, and everything else still works) rather than guessing. Likewise, a file pair whose line-count product exceeds the engine's 4M-cell DP cap renders uncolored instead of painting a wall of amber on a huge file.
6. **Legend:** the header row (visible in **both** modes) reads: `each pane = its lines vs the reference — added = green · removed = red · modified = amber, changed characters tinted green (pane newer) / red (pane older)`. In Whole file mode the legend stays visible even though the Reference combo and Pane context stepper are hidden (the legend now describes both modes).

**Expect:**
- **Strong palette** (the complaint: "the colors are too mild"): added lines unmistakably green (`#66E266`), removed unmistakably red (`#F26B6B`), modified strong amber (`#FFD24D`) with only the changed characters tinted darker — green accent when the pane is newer than the reference (`#1E9E1E`), red accent when older (`#C22B2B`).
- **Direction logic correct** (the complaint: "the logic doesn't quite seem right"): a pane older than the reference shows its extra lines as **removed (red)**, not added (green); switching the reference combo re-keys the direction (plan acceptance).
- The original intra-line examples (`"ladies"` insertion, `"folks"` rewording) still highlight only the changed characters (merged across ≤ 3 unchanged characters).
- The coloring is reference-keyed in **both** Element and Whole file modes (plan: "The R2-2 reference-keyed coloring applies in both modes"); the span tint never hides a diff class; scroll sync and 1:1 whole-file rendering are unaffected.
- Gates: build **0 errors / 339 warnings** (baseline); tests **403/403** (baseline 393 + 10 new `CharDiff.ChangedRegionsPaired` tests — the paired old+new character regions behind the direction-aware tinting).

**Note:** WPF can't run headless, so this is the manual half of the R2-2 rework. Mechanism: palette = `LineAddedBrush` `#66E266` / `LineDeletedBrush` `#F26B6B` / `LineModifiedBrush` `#FFD24D` (new — now the Modified line background via `LineClassBrush`) + character accents `AddedCharBrush` `#1E9E1E` / `DeletedCharBrush` `#C22B2B`. Direction = the ordinal rule in `MergedAgainstReference(reference, pane, paneOrdinal, referenceOrdinal, includeReferenceOnly)` (BASE=0 / CURRENT=1 / NEW=2; the `WholeSide` and `ReferenceSide` ordinals agree): a pane-only line is Added iff pane ordinal > reference ordinal (else Deleted), a reference-only line the opposite. Modified-line character tint = the pane line's `newRanges` from the pure engine `CharDiff.ChangedRegionsPaired(refLine, paneLine)` — one shared LCS backtrack returning BOTH sides' changed regions (per-side merge across ≤ 3 unchanged chars; 4M-cell DP cap → one whole-line region per non-empty side; null/empty inputs → empty side list; never throws), rendered by `AppendCharHighlightedRuns` with the accent chosen by direction (`oldRanges` is exposed by the engine for completeness/pinning but never rendered — the pane line is always the NEW side of its own pair). Whole file: `MakeWholeFilePane` calls the same merge with `includeReferenceOnly: false` so the output is exactly the pane's own lines (1:1 — R31's `TopLineAt` / `OffsetOfLine` scroll-sync math relies on it); span tint vs diff-class precedence: the diff class owns the background, the span keeps its left-edge accent on colored lines and tints context lines only. The legend moved out of the element-only header controls (which collapse in Whole file mode) into the always-visible header row. Engine tests: `CharDiffTests.ChangedRegionsPaired_*` (10 new; the class is 21/21 green).

---

### R33 — fix-ui R3-3: in-app preview tracks selection (P0)

**Setup:** the re-import diff window open, with **at least three** elements that each have stored source HTML (any CONFLICT / ADDED / USER_EDITED / GENERATED_UPDATED row works — ideally three with *visibly different* rendered content, e.g. different headings or images, so "A vs B" is unmistakable). The in-app preview zone ("Source HTML — rendered") must be showing a rendered page for the first selection.

**Steps:**
1. Select **element A**: the rendered preview shows A's content (cross-check against "View raw (debug)…" and "Open in browser…" for the same selection — all three agree on A).
2. Select **element B**: the in-app preview **changes to B's content**. Before this fix this was the P0 bug — the pane kept showing A (the same temp-file URI re-navigation is a no-op / served from WebView2's session cache; the "Open in browser…" button, which allocates a fresh GUID page per call, always showed the right element).
3. Select **element C**, then back to **A**: the pane tracks every click — C then A — each cross-checked against the raw-debug window and the browser window for the same selection.
4. **Rapid clicking** A → B → C → B in quick succession: the pane **converges on the last clicked element** (B) — no stale render of an earlier element, no blank pane, no init crash (the generation guard still drops in-flight stale renders).
5. **Deferred first-render path:** close and reopen the window so an element is selected **before** the window is visible (the `Window_IsVisibleChanged` flush path): the preview still populates for that element, and then tracks subsequent selections per steps 2–4.
6. **Temp-file hygiene:** while the window is open, check `%TEMP%` — only the **current** `lsbreimportdiff-main-*.html` page plus the CSS sidecar copies exist. Each superseded page is deleted best-effort on navigation; closing the window deletes the last page and the CSS copies (the `Preview_Closing` cleanup, unchanged in shape). No `lsbreimportdiff-main-*.html` accumulation over a session of switching rows.
7. Everything else — the 3-way panes (R31/R32), the decision controls, the raw-debug window, "Open in browser…" — behaves exactly as before; only the in-app navigation leg changed.

**Expect:**
- Select A → preview shows A; select B → preview shows B (the R3-3 acceptance pair; cross-checked against the raw-markup debug window and "Open in browser…" for the same selection).
- Rapid A→B→C clicking converges on the last clicked element — no stale render, no blank pane, no init crash.
- The deferred first-render path (element selected before the window is visible) still populates.
- No temp-file accumulation: only the current page + CSS sidecars in `%TEMP%` while the window is open.
- Gates: build **0 errors / 339 warnings** (baseline); tests **403/403** (unchanged — R3-3 is WPF-UI-only, no engine code).

**Note:** WPF can't run headless, so this is manual-only. Mechanism: `ShowPreviewInWebView` now allocates a **fresh temp page per navigation** (`lsbreimportdiff-main-<new GUID>.html` per call — the same per-call GUID pattern `ShowHtmlInBrowser` already used, which is exactly why "Open in browser…" never exhibited the bug), navigates to the new URI, then deletes the **previous** page best-effort; the `_previewTempPage` field always holds the current page so `Preview_Closing`'s cleanup semantics are unchanged. On a failed temp write the previous page (if any) is retained and the navigation degrades to `NavigateToString` (the old page, if still loaded, stays visible). The `_previewGen` guard, the `_pendingPreview` / `Window_IsVisibleChanged` deferred flush, and the `ShowPreviewFallback` host all stay as-is.

---

### R34 — fix-ui R3-2: preview column order BASE | NEW

**Setup:** the re-import diff window open, with an element that has source HTML on **both** sides (a CONFLICT / GENERATED_UPDATED row from a re-import of an existing project — the BASE side needs a stored snapshot preview and the NEW side needs captured markup). An element with **no** stored source HTML (a placeholder row) is useful for step 5.

**Steps:**
1. Select the element. The zone header reads **"Source HTML — rendered (BASE | NEW)"** — the pre-R3-2 order ("NEW | BASE") is gone.
2. The in-app preview shows **two columns: left = "BASE (snapshot) — rendered"**, **right = "NEW (this run) — rendered"** — cross-check each column's content against the raw-markup debug window for the same selection: the left column shows the stored snapshot preview, the right the element's this-run markup.
3. Click **"View raw (debug)…"**: the debug window now shows **left = "BASE (snapshot) — stored preview"**, **right = "NEW (this run) — full element markup"** (the pre-R3-2 window had NEW left / BASE right).
4. Click **"Open in browser…"**: the standalone window renders the **same BASE | NEW order** (it shares `BuildPreviewPage` — the order change is free there), with the same left/right labels.
5. An element with no stored source HTML still shows the placeholder with both buttons disabled (unchanged by the order swap).
6. With the WebView2 runtime unavailable (or forced by the fallback path), the read-only raw view in the host lists the **BASE section first, then the NEW section**, each under its header (matching the new order).
7. **No "NEW | BASE" string remains** in the UI: the zone header, the page `<title>` ("Source HTML — rendered (BASE | NEW)"), the column headers, and the raw-debug window labels all read BASE-first. (Historical test records R26/R30 quote the old order and carry superseded-notes.)
8. Everything else — the 3-way panes, the decision controls, per-selection tracking (R33), asset thumbnails — behaves exactly as before; only the column order and the labels changed.

**Expect:**
- In-app preview: left column header "BASE (snapshot) — rendered", right "NEW (this run) — rendered", content verified against the raw-markup debug window for the same selection (the R3-2 acceptance pair).
- "Open in browser…" window: same order (it shares `BuildPreviewPage`).
- Raw-debug window: left = BASE raw, right = NEW raw. No "NEW | BASE" string remains anywhere in the UI.
- Gates: build **0 errors / 339 warnings** (baseline); tests **403/403** (unchanged — R3-2 is WPF-UI-only, no engine code).

**Note:** WPF can't run headless, so this is manual-only. Mechanism: `BuildPreviewPage` emits the BASE column first and the NEW column second (both callers — the main display and "Open in browser…" — are free); the zone title (`RefreshPreview`), the page `<title>`, the `ShowPreviewFallback` raw view (BASE section first, then NEW, each with a header), and the `PreviewRaw_Click` debug grid (left = BASE, right = NEW) all flipped to match; the two XAML layout comments and the class/`RefreshPreview` doc comments were updated to the new order. No behavior beyond order/labels changed.

---

### R35 — fix-ui R3-4: preview images render from the import's on-disk assets

> **Note (2026-11-18):** the user's 2026-11-18 report found images still broken on the real service file — this case's shape (plain unencoded `src=`) was the only one the R3-4 helper handled: `<picture>`/`srcset` references were never rewritten, and `%20`-encoded sidecar folder names did not resolve (full diagnosis — three bugs — in `fix-preview-images.plan.md`). Case **R38** superseded the mechanism: the engine's `LutheRun.ReImport.HtmlAssetRefs` rewrites `src`/`srcset`/`url(…)` with the percent-decode fallback. R35's verified shape is unchanged and still works (the raw candidate is tried first) — re-verified under R38.

**Setup:** the re-import diff window open, with at least one element whose source markup references an **image** that exists on disk relative to the source file — ideally a Chrome-saved source where the image sits in the `<service>_files/` sidecar or an `images/` folder next to the source HTML (a hymn with a background image or an `<img>` in a caption element). Also have one element **without** images (a text element), and, if possible, one whose image reference points at a file that does **not** exist.

**Steps:**
1. Select the element with a real image. The rendered preview shows the **image rendered** (no broken-image icon) in whichever column carries the markup — cross-check the same element in "Open in browser…": the image renders there too (both windows share the page builder).
2. Inspect the element's raw markup ("View raw (debug)…" or the stored preview text): its image reference is **relative** (e.g. `service_files/photo.png` or `images/logo.png`). In the rendered pane the browser has resolved it — the file exists next to the source HTML, so the rewrite produced an absolute `file:///` URI for it.
3. Select an element **without** images: it renders exactly as before — no new 404s, no layout shift; the CSS sidecar styling still applies (the `<link>` path is untouched by the image rewrite).
4. Select an element whose image file is **missing** (reference present, file not on disk — e.g. the import folder was cleaned up mid-session): the pane degrades to the **broken-image icon** (today's state — the floor, not a regression), with **no exception and no dialog**.
5. References that are already absolute (`http(s)://…`, `file:///…`), protocol-relative (`//cdn…`), root-relative (`/…`), or `data:` URIs are **untouched** — a hymn with a network image or an inline base64 image renders exactly as before.
6. An inline `style` background (`url(…)`) that references an existing sidecar file also renders (the rewrite covers `url(…)` as well as `src=…`).
7. Switching rows (R33) and the column order (R34) are unaffected — the rewrite happens per page build in `BuildPreviewPage` for both columns.

**Expect:**
- An element whose image file exists in the import's sidecar directory renders the image in **both** the in-app preview and "Open in browser…" (the R3-4 acceptance pair).
- Elements without images are unchanged (no new 404s, no layout shift); CSS styling still applies (the sidecar `<link>` path is untouched).
- If the sidecar file is missing, the pane degrades to today's broken image — no exception, no dialog.
- Gates: build **0 errors / 339 warnings** (baseline); tests **403/403** (unchanged — R3-4 is WPF-UI-only, no engine code).

**Note:** WPF can't run headless, so this is manual-only. Mechanism: new static `RewriteImageRefs(html, sourceDir)` next to `BuildPreviewPage` — a small attribute-level regex over `src="…"`/`src='…'` and `url(…)` (acceptable under the R2-5 untrusted-local-HTML trade-off, documented in the helper's XML comment) that rewrites a reference to `new Uri(fullPath).AbsoluteUri` **only** when it is relative (not a scheme/drive-letter/protocol-relative/root-relative/`data:` ref), after stripping `#fragment`/`?query`, and only when `File.Exists` on `Path.GetFullPath(Path.Combine(sourceDir, ref))`; everything else is left alone and the helper never throws. `BuildPreviewPage` (still static) gains a `sourceDir` parameter and rewrites **both** columns' HTML before emission (the `<details>` raw-markup dedupe check runs on the pre-rewrite strings so a rewrite can never make a duplicate section visible); the instance helper `PreviewSourceDir()` derives the directory from `_sourceHtmlPath` (null → refs untouched) and both call sites (the main display and "Open in browser…") pass it. Per the user: the import folder outlives the window, so the assets are **referenced on disk**, not copied.

---

### R36 — fix-ui R3-5: diff-color picker (Added / Modified / Removed)

> **Note (2026-11-18):** R3-1 (case **R37**) later removed the **View** combo — step 1 quotes a header that still includes `View: …`; the header now reads `Reference: … · Pane context: [-10] 10 [+10] · <legend> · [Colors…]`. The picker behavior this case verifies is unchanged.

**Setup:** the re-import diff window open, with a selected element whose panes show at least one **added line**, one **modified line** (so the character accents are visible), and one **removed (ghost) line** — a GENERATED_UPDATED / CONFLICT row (the R32 setup works). The default palette must be in force: added `#66E266` · removed `#F26B6B` · modified `#FFD24D` · character accents `#1E9E1E` (newer pane) / `#C22B2B` (older pane).

**Steps:**
1. The pane header row now ends with a **`Colors…`** button, right of the color legend (the row reads `View: … · Reference: … · Pane context: [-10] 10 [+10] · <legend> · [Colors…]`). Click it.
2. A **non-modal** window titled **"Diff colors"** opens centered on the diff window; the diff window stays fully usable behind it (selecting rows, scrolling). Caption: `Tints the pane lines and the changed characters inside Modified lines. Not persisted — the palette resets when this window closes.`
3. Three rows, one per role: **Added** / **Modified** / **Removed** — each with a **swatch** (a small button showing the current color) and a **Consolas hex box** pre-populated with the current values: `#66E266` / `#FFD24D` / `#F26B6B`. Click a swatch: the adjacent hex box gains focus with its text selected.
4. **Apply a distinguishable modified color** (the plan's concrete ask — the amber-on-amber collision with the span tint `#FFF1B8`): set the Modified box to e.g. `#FF9E9E` (or any hue clearly distinct from the pale span amber), leave the other two boxes untouched, click **Apply** → the picker closes and the **current panes re-render immediately**: Modified lines now carry the new hue; added lines stay green; the changed-character accents inside Modified lines take the **Added box's hue** for a newer pane and the **Removed box's hue** for an older pane (here unchanged — `#1E9E1E` / `#C22B2B`). No row switch, no pane identity change.
5. **Reset to defaults:** open the picker again (it pre-populates with the **current** palette — the Modified box shows `#FF9E9E` and its swatch matches) → click **Reset to defaults** → the picker closes and the panes re-render with all five defaults restored (`#66E266` / `#FFD24D` / `#F26B6B` / accents `#1E9E1E` / `#C22B2B`).
6. **Invalid input is rejected quietly:** open the picker, type garbage in one box (e.g. `#XYZ`, or clear it to empty), click **Apply** → the picker **stays open**, the panes are **unchanged** (no half-applied palette), and no exception or dialog appears. Fix the box and Apply again → it applies normally.
7. **One picker at a time:** with the picker open, click **Colors…** in the diff window again → the existing picker is brought to the front (no second window). Close it (Cancel or X): the palette is unchanged, the panes unchanged; a later **Colors…** builds a fresh window pre-populated with the then-current palette.
8. **Nothing else is affected:** the Reference combo, the Pane context ±10 stepper, cross-pane scroll sync, the decisions / hunk cards, the asset panel, and the source-HTML preview all behave exactly as before; the legend wording is unchanged and stays role-based (`added = green · removed = red · modified = amber, …`) — it stays accurate under user-chosen colors.

**Expect:**
- "Colors…" opens a non-modal picker pre-populated with the current palette (the R3-5 acceptance pair).
- Picking a new added/modified/removed color re-renders the current panes immediately, including the character-level accents inside Modified lines; "Reset to defaults" restores the five defaults.
- Invalid hex input is rejected without an exception or a half-updated palette.
- A modified color visibly distinguishable from the span amber can be chosen — the amber-on-amber collision is user-resolvable.
- Reference combo, context stepper, scroll sync, decisions, assets, preview: all unaffected.
- No persistence in v1 (the caption says so): the palette is per-window and per-session — closing the diff window and reopening starts from the defaults.
- Gates: build **0 errors / 339 warnings** (baseline); tests **403/403** (unchanged — R3-5 is WPF-UI-only, no engine code).

**Note:** WPF can't run headless, so this is manual-only. Mechanism: the five diff brushes are **instance `SolidColorBrush` fields** (per-window — one diff window tuning its palette never bleeds into another) with five static default `Color` constants (`#66E266` / `#FFD24D` / `#F26B6B` / `#1E9E1E` / `#C22B2B`); `MakeLinePane` / `AppendCharHighlightedRuns` / `LineClassBrush` resolve them as instance methods. The span tint (`ChunkSpanBrush` `#FFF1B8` + `ChunkSpanEdgeBrush` `#E0B84F`) and the omitted-line markers stay static — the span amber is a "where the element is" marker, not a diff color, and stays fixed in v1. The picker is a non-modal `Window` (house style: `Owner = this`, `ShowInTaskbar = false`, `CenterOwner`, `NoResize`, `SizeToContent.Height`, width 360), one at a time — a live picker is re-activated in place (`ColorsButton_Click`), a closed one is discarded and a fresh window is built pre-populated from the current brushes (swatch `Background = brush`, hex via `BrushToHex` → uppercase `#RRGGBB`). `Apply` validates **all three boxes first** (`TryParseHexColor`: `ColorConverter` parse with quiet rejection of `FormatException` / `ArgumentException`; null/whitespace → invalid) so a bad box leaves the picker open with nothing half-applied; then `ApplyDiffColors` sets the three line brushes **and** the two character accents (added hue → `AddedCharBrush`, removed hue → `DeletedCharBrush`) and re-renders via `RebuildPaneGrid(_currentEntry)` — the same in-place pattern as `PaneContextStep_Click`.

---

### R37 — fix-ui R3-1: context stepping extends past the element's bounds (Element | Whole file toggle removed)

**Setup:** the re-import diff window open, on a run where at least two of BASE / CURRENT / NEW have whole-file text (any re-import of an existing project — the run supplies CURRENT and NEW, the snapshot supplies BASE). Select an element whose chunk sits **in the middle of the file** — with at least ~10 lines of source above and below it (a first or last element is also handy, to watch the clamp at the file edge). A **REMOVED** row (element absent from the new run) is needed for step 7.

**Steps:**
1. Select the element row. There is **no View combo** (the Element | Whole file toggle is gone): the header reads `Reference: … · Pane context: [-10] 10 [+10] · <legend> · [Colors…]` in **every** classification. Each shown side's pane renders that side's **whole file** (the element's chunk text only on a side that has no whole file at all), colored against the selected reference (R32), and the element's **span is tinted amber** (pale fill + 2px left edge) with the pane title carrying **"(element span tinted)"** — the same per-side span rules as R31 steps 3–5 (exact marker range where the markers exist; the stored-hint fallback only on the side it was parsed from; no tint on a side where the element is absent).
2. **Context 0 ≈ the old Element mode:** step the stepper down to **0** (one −10 from the default 10): the visible lines are exactly the element's own lines (span-tinted, colored against the reference) — the view the old Element mode gave, except the file's outside lines now sit collapsed in "… N lines hidden" markers above and below instead of simply not existing.
3. **Extend past the element's own code:** step back up to **10**: ~10 **file lines** appear above the span top and ~10 below the span bottom — lines that live **outside the element's own text**, which the old Element mode could never show. Pane identity is unchanged (same titles, same coloring) — no mode switch.
4. Click **+10** again: the window extends further in both directions (~20 context lines each side). On an element near the file's top or bottom, the extension **clamps at the file edge** (you can't pull lines past line 1 or the last line) while the other side keeps extending.
5. Click **−10** twice: the window **shrinks back toward the element**, landing exactly where step 2 left it. At every setting, the only "… N lines hidden — click +10 to reveal" markers are **outside** the requested window (at the file edges) — never inside it.
6. **Scroll sync survives the windowing:** scroll any pane (wheel or scrollbar) — the partner panes follow, landing on their own corresponding lines (R31's line-correspondence mapping) — stable, no oscillation — in the extended view and after repeated +10 / −10.
7. **Unlocatable side (fallback windowing):** on a **REMOVED** row (element absent from the new run), the **NEW pane has no span to anchor on** (its title carries no "(element span tinted)" flag) and still renders **without a crash** — the change-run-anchored windowing: its added/removed/modified lines with the context around them, "… N lines hidden" markers outside — while the BASE / CURRENT panes show the span-anchored extended context from step 3.
8. **Row switching:** the stepper value (like the Reference selection) persists across rows (window-level) — switch to another element and back: the context is where you left it, the panes rebuild in place, and the classification notes below keep their position.
9. Everything else is unaffected: the Reference combo re-keys the coloring in place (R32), the decision controls / hunk cards, the item-2a hunk-context combo (CONFLICT hunk cards — a distinct control, R19), the asset panel, and the source-HTML preview (R33 / R34 / R35) all behave exactly as before.

**Expect:**
- The Element | Whole file combo is **gone**; the header shows Reference + Pane context ±10 + legend (and Colors…) in every classification (R3-1 acceptance).
- Selecting an element shows its lines (span-tinted) in each shown side, colored against the selected reference — at context 0 this matches the old Element mode.
- **+10 extends the visible range past the element's own code bounds** — ~10 file lines above the span top and ~10 below the span bottom, clamped at the file's edges; repeated clicks extend further; **−10 shrinks back toward the element only** — with no mode switch, no pane identity change, and no "hidden" markers inside the requested range (R3-1 acceptance pair).
- Cross-pane scroll sync works in the extended view (line-correspondence mapping, stable); the reference combo, context stepper, decisions / hunk cards, assets, and preview are all unaffected.
- A side where the element can't be located renders without a crash (fallback windowing on its change runs).
- Gates: build **0 errors / 339 warnings** (baseline); tests **403/403** (unchanged — R3-1 is WPF-UI-only; the two pure engine pieces it builds on, `LineDiff.MapLines` and `XenonMarkerParser.TryFindSpan`, are already covered by R31's engine tests).

**Note:** WPF can't run headless, so this is manual-only. Mechanism: the `PaneView` enum, the `_paneView` field, `MakeViewCombo` / `ViewCombo_SelectionChanged`, the `RebuildPaneGrid` mode branch, and the `_elementHeaderControls` collapse are all deleted — the header row (Reference combo + ±10 stepper + legend + Colors…) is the same for every classification. `MakePanes` (replacing `MakeElementPanes` / `MakeWholeFilePanes`) renders one pane per shown side via `MakePane(entry, pane)`: the pane text is that side's **whole file** (`WholeTextFor`, chunk text fallback), the span is located by `XenonMarkerParser.TryFindSpan` (exact marker range, 1-based) with the chunk's stored `LineStart/LineEnd` hint applied **only on the side that hint was parsed from** (`StoredHintAppliesTo`: USER_OWNED → CURRENT, REMOVED → BASE, PAIRED / ADDED → NEW). Coloring is reference-keyed on whole files via `MergedAgainstReference(refText, text, paneOrdinal, refOrdinal, includeReferenceOnly: false)` against `ReferenceTextFor(entry)` (the reference side's whole file, else its chunk text), with the 4M-cell DP-cap guard (uncolorable → no line coloring and no change-run windowing); the "(reference)" title flag is simply `pane.Side == _referenceSide`. Windowing: `SpanWindowRows(lines, spanStart, spanEnd, _paneContext)` keeps `[spanStart − N, spanEnd + N]` (clamped into the file) and collapses each outside stretch into one marker row (`PaneRow { Line = -1, Hidden = count }`, rendered via `OmittedText`: "… N lines hidden — click +10 to reveal"); when the span can't be located on a side, `ChangeRunWindowRows` — the old R2-4 change-run windowing ported onto the full line array (every change line plus N context lines either side; the whole file when nothing is colorable or nothing changed) — takes over. Each pane records a visible-row → file-line map at render time (`SyncPane.RowToLine`, −1 for marker rows) that rewrites `TopLineAt` (first real file line at/after the viewport top, via `FirstRealLineAtOrAfter`, `LastRealLine` fallback) and `OffsetOfLine` (accumulated row heights up to the first row whose mapped line ≥ the target — WPF clamps the offset when the target line sits outside the pane's window) — so `Pane_ScrollChanged` (guarded by `_syncLock || _syncPanes.Count < 2`, single-pane classifications bail) stays correct across the inserted marker rows, on the precomputed `LineDiff.MapLines` ordered-pair maps. `_paneContext` starts at 10, steps ±10, clamps at 0 (`PaneContextStep_Click` → `RebuildPaneGrid(_currentEntry)` in place, so the notes below the panes keep their row). `LineClass.Omitted` remains the marker class (enum + `LineClassBrush` fallback only). The item-2a hunk-context combo (CONFLICT hunk cards) is a distinct control and is untouched.

---

### R38 — fix-preview-images R4-1: preview images from `<picture>`/`srcset` and `%20`-encoded sidecars

**Setup:** the re-import diff window open on the user's actual failing service file (the 2026-11-18 report) — a hymn element whose source markup is `<picture>`-based: `<source srcset="My%20Service_files/…">` entries (folder name with a real space on disk, percent-encoded in the saved HTML) plus an `<img src="…">` fallback — and at least one plain `<img src="My%20Service_files/…">` element (no `<picture>`). The sidecar images exist on disk next to the source file. Also have, ideally, one element whose image reference points at a file that does **not** exist, and one element with a network image (`http(s)://…`).

**Steps:**
1. Select the hymn element. The rendered preview shows the **image rendered** (no broken-image icon) in whichever column carries the markup — the browser renders the matching `<source srcset>` entry (not just the `<img src>` fallback), and that entry now resolves. Cross-check the same element in "Open in browser…": it renders there too (both windows share `BuildPreviewPage`).
2. Select the plain `<img src="My%20Service_files/…">` element (no `<picture>`): the image renders — the percent-encoded folder name resolves to the on-disk folder with the real space.
3. Inspect the emitted page (the raw-markup view or the browser's devtools): the `src`/`srcset` values are absolute `file:///` URIs, and the `srcset` **descriptors (`1x`/`2x`/`w`) are preserved** after each resolved URL.
4. Select the element whose image file is **missing**: the pane degrades to the **broken-image icon** — no exception, no dialog.
5. Elements with network (`http(s)://…`), protocol-relative (`//cdn…`), root-relative (`/…`), or `data:` images render **exactly as before** — those references are untouched by the rewrite.
6. Text elements, CSS sidecar styling, row switching (R33), and column order (R34) are unaffected.

**Expect:**
- A `<picture>` hymn with `%20`-encoded `srcset` renders **its image** (no broken-image icon) in **both** the in-app pane and "Open in browser…" — the R4-1 acceptance pair (both windows share `BuildPreviewPage`).
- A plain `<img src="My%20Service_files/…">` (no `<picture>`) also renders.
- A missing file degrades to the broken-image icon — no exception, no dialog.
- `http(s)://…`, `//cdn…`, `/…`, `data:…` refs are untouched (a network image renders exactly as before); `srcset` descriptors (`1x`/`2x`/`w`) are preserved in the emitted page.
- Text elements, CSS sidecar styling, row switching (R33), and column order (R34) are unaffected.
- Gates: build **0 errors / 339 warnings** (baseline); tests **416/416** (403 baseline + 13 new `HtmlAssetRefsTests`).

**Note:** WPF can't run headless, so this is manual-only. Mechanism: the R3-4 private `RewriteImageRefs` is deleted and replaced by the engine's static `LutheRun.ReImport.HtmlAssetRefs` (`LutheRun\ReImport\HtmlAssetRefs.cs` — pure string/file logic, never throws, no WPF, no new dependencies). `RewriteLocalRefs(html, baseDir)` covers `src`/`srcset`/`url(…)` (quoted or bare) and captures/echoes the `src=`/`srcset=`/`url()` wrappers, so only the reference value is ever replaced. Resolution mirrors the engine's hymn-image rule (`LSBElementHymn.ResolveLocalImageFile`): strip `#fragment`/`?query`; skip scheme/drive/root-relative refs; try the raw reference first, then its `Uri.UnescapeDataString` form — so `My%20Service_files/…` resolves to the on-disk `My Service_files`, and a file literally named `a%20b.png` still wins over `a b.png`. `srcset` entries are split on commas, each URL resolved, descriptors preserved, re-joined. The helper only ever replaces a reference whose file actually exists — a rewrite can only make a reference resolve, never break one. `BuildPreviewPage` rewires its two call sites to the new helper (the `<details>` dedupe check still runs on the pre-rewrite strings). Unit coverage: `LutheRunTests\HtmlAssetRefsTests.cs` (13 tests: raw/encoded/literal-candidate/absolute/fragment resolution; src/srcset/url rewrites including the hymn `<picture>` fixture shape; missing-file and null no-throw guards).

---

### R39 — fix-preview-images R4-2: sidecar-CSS `url(…)` assets (backgrounds/fonts) render in the preview

**Setup:** the re-import diff window open, with a service whose Chrome-save sidecar CSS (`<service>_files/*.css`) uses `url(…)` for a **background image** or a **font**, with that file inside the sidecar folder (e.g. `style.css` → `url(img/bg.png)`, or `@font-face { src: url(fonts/MyFont.woff2); }`) — and one stylesheet with **no** `url(…)` at all (to confirm the plain copy stands).

**Steps:**
1. Select an element whose styling comes from the sidecar CSS that uses `url(…)`: the preview shows the **background image / font rendered** in both the in-app pane and "Open in browser…".
2. Find the temp copy of that CSS (the window writes `lsbreimportdiff-*.css` files into the OS temp dir): the `url(…)` values that resolve on disk are absolute `file:///` URIs; the ones that don't (missing file, network URL) are **untouched**.
3. Select an element styled by a CSS **without** `url(…)`: the preview renders exactly as before, and that temp CSS copy is **byte-identical** to the source file (the rewrite only runs when the CSS contains `url(`).
4. A network (`http(s)://…`) `url(…)` reference is untouched — it loads exactly as before.

**Expect:**
- A service whose sidecar CSS uses `url(…)` for a background image or font renders it in the preview (both windows) — the R4-2 acceptance.
- A CSS without `url(…)` is byte-identical to today's copy.
- Missing-file and network `url(…)` refs are left as-is; no exception, no dialog.
- Gates: build **0 errors / 339 warnings** (baseline); tests **416/416** (the `url(…)` rewrite is covered by `HtmlAssetRefsTests` — the same helper R38 exercises).

**Note:** WPF can't run headless, so this is manual-only. Mechanism: `CollectCssFiles` still copies each sidecar CSS to a unique temp path (the wizard's pattern — the temp copies sit next to the temp preview page, so the file:// stylesheet links resolve), and now, when the CSS contains `url(`, rewrites it via the engine's `HtmlAssetRefs.RewriteLocalRefs(cssText, <service>_files dir)` and writes the result over the temp copy — the `url(…)` values resolve against the CSS file's own directory (CSS-relative), so `url(img/x.png)` finds `<service>_files/img/x.png`. When nothing resolves — or the read fails — the plain copy stands, and any failure is swallowed (an unstyled preview is a valid acceptance outcome). The helper never throws and leaves unresolvable refs alone, so this can only improve a ref, never break one.

---

### R40 — round 6: BASE | NEW previews show the full source markup for every element (real service pair)

**Setup:** a project imported from a real LSB service whose source HTML later changes — the test pair is the "Twenty-fifth Sunday after Pentecost" demo pair (base HTM + edited HTM + both `<name>_files` sidecars; the same files ship as the `LutheRunTests\ReImport\Fixtures\reimport-demo` fixture the unit tests run). Import the BASE file (save the project), then re-import with the EDITED file. The diff window is open on the run. The pair's real shape (census ground truth): the edited service swaps opening hymn **915** for **509**, edits hymn **671** and the **Epistle** reading, and drops the Eucharistic block (Sanctus, Agnus Dei, hymns **611/618**, …) — so REMOVED, ADDED, and GENERATED_UPDATED rows are all long hymn elements (15–22 KB of markup — far past the 4 KB stored-preview bound).

**Steps:**
1. Select hymn **915** (REMOVED — the old opening hymn). The **BASE** column of the "Source HTML — rendered" zone shows the **full hymn** — image plus the complete verse list — not a fragment cut off mid-markup. Cross-check with "View raw (debug)…": the BASE pane shows the **full stored markup (~17.9 KB)**, not a 4 KB truncation.
2. Select hymn **509** (ADDED — the new opening hymn): the **NEW** column shows the **full** markup (~15 KB) — image and every verse.
3. Select hymn **671** (GENERATED_UPDATED): both columns are full — BASE ~21.4 KB, NEW ~22 KB — the edit is visible in the rendered content, and the "why did this change?" note reads **source changed** (not options changed).
4. Select the **Epistle** reading (GENERATED_UPDATED): both columns full (the reading is under the 4 KB bound — before the fix it could still show via the stored preview, now it comes from the full markup — identical content).
5. Select the **Sanctus** (REMOVED), hymn **611**, hymn **618** (REMOVED): the BASE column shows each element's **full** markup (4–21 KB) and the NEW side is absent (REMOVED rows). (Agnus Dei is dropped too, but the parser decomposes it into small sub-elements — no single row carries it — so the Sanctus is the clean single-element REMOVED probe.)
6. The "why did this change?" for **every** changed/removed/added element in this run is the **source change** — no spurious "options changed" (this run has zero options changes).
7. Everything else — the 3-way panes, row tracking (R33), column order (R34), image rendering (R38), the decision controls — behaves exactly as before.

**Expect:**
- Every element with a BASE side (paired or REMOVED) shows the **full** stored markup in the BASE preview — byte-equal to the snapshot's `FullHtml` — including hymns whose markup is far past the 4 KB bound (the exact regression: the stored-preview path returned the 4 KB-truncated `PreviewHtml` for every element).
- Every element with a NEW side (paired or ADDED) shows the **full** this-run source markup in the NEW preview — the untruncated twin of the 4 KB `SourceHtmlPreview`.
- The "why did this change?" reason is computed from the **full markup**, not two 4 KB previews (before the fix, long elements whose first 4 KB happened to match were misread as unchanged).
- Gates: build **0 errors / 339 warnings** (baseline); tests **419/419** (416 baseline + 3 new `ReImportDiffPreviewTests` — `Run_DemoPair_BasePreviews_CarryFullSourceMarkup`, `Run_DemoPair_NewPreviews_CarryFullSourceMarkup`, `Run_DemoPair_ChangedElements_CarrySourceChangedReason` — end to end on this exact pair).

**Note:** unlike every earlier case, the engine half of this item is **unit-tested against the real service pair** (WPF still can't run headless, so the rendered-column half stays manual). Mechanism: `ImportChunk.SourceHtml` (the full NEW-side markup — the untruncated twin of `SourceHtmlPreview`, populated by `PipelineRunner.BridgeSourceElements` from the parser's source outer HTML); `ElementDiff.BaseSourceHtml` (the full BASE-side markup, resolved by `ThreeWayChunkDiffer.MakePairEntry` / `MakeRemovedEntry` from the snapshot's stored `FullHtml`); `ComputeReason` rewritten to compare the **full** markup (it previously compared the two 4 KB previews); and the UI `BasePreviewOf` prefers `entry.BaseSourceHtml` over the stored preview.

---

### R41 — round 7: the multi-source titlepage (CopyTitle) shows ALL its source blocks in the NEW preview

**Setup:** the same "Twenty-fifth Sunday after Pentecost" demo pair as R40 (base + edited HTM + sidecars). This service starts with two captions — **15 November 2026** (date) and **25th Sunday after Pentecost** (occasion) — plus an `<acknowledgments>` block ("Unless otherwise indicated, Scripture quotations are from the ESV…"). With the default `UseCopyTitle = true`, the parser consolidates those **three source elements into ONE element** (the CopyTitle titlepage — `Serviceifier.cs:420`; the original captions and the acknowledgments are filtered out of the service, so no other row carries them).

**Steps:**
1. Re-import the EDITED file against the BASE project (the R40 setup).
2. In the diff window, select the **titlepage** row (the element whose caption/title is "25th Sunday after Pentecost").
3. The **NEW** column of the "Source HTML — rendered" zone shows **all three blocks**: the date caption, the occasion caption, and the acknowledgments text — not just the first one.
4. The **BASE** column shows the same three blocks (it was already correct — this is the asymmetry the user reported: "the base is correct, showing them all, but the new only shows the first").
5. Cross-check with "View raw (debug)…": the NEW pane shows the full concatenated markup (all three blocks).

**Expect:**
- The NEW preview shows the **whole** titlepage (date + occasion + acknowledgments) — matching the BASE column. Before the fix it showed only the first block (the date caption).
- Gates: build **0 errors / 339 warnings** (baseline); tests **422/422** (420 + 2 new: `Bridge_MultiSourceElement_FullMarkupCarriesAllSources` — the bridge captures the full concatenated markup on `chunk.SourceHtml` while `chunk.Source` is only the first node; `Run_DemoPair_Titlepage_NewMarkup_CarriesAllThreeSources` — end to end on this exact pair, pinning the NEW-side markup to all three blocks and the first-only asymmetry of `chunk.Source.OuterHtml`).

**Note:** root cause — the CopyTitle element consolidates three source DOM nodes into one `ParsedLSBElement` with `ParentSourceElement` unset, so `PipelineRunner.BridgeSourceElements` bridges `chunk.Source = se.ParentSourceElement ?? FirstSourceElement(se)` = **only the first node** (the type holds a single `IElement`), while `chunk.SourceHtml` carries the **full concatenation** of all source nodes. The diff window's `FullNewHtml` rendered `chunk.Source.OuterHtml` (first-only) — the fix makes it render `chunk.SourceHtml` (the captured full markup, the same string the differ's "source changed?" test compares), falling back to `chunk.Source.OuterHtml` only when no captured markup exists. The engine-side capture was already correct — this is a render-side fix. (The Benediction caption fix in the same round — BASE/NEW both prefer the element's parent source element — is the same class: a single source node that is the full element.)

---

### R42 — Proposal A: the diff-first rework (grouped sidebar · decision bar · status-bar chips · tabbed detail · preview)

**Supersedes (diff window only):** §2's *Filter* combo description (the `All | Conflicts | Updated | Added | Removed` dropdown is gone — replaced by group headers + status-bar chips), the *Detail zone* ordering bullets (the classification-first header, the 11-field metadata grid, and the in-pane asset / source-HTML zones — now in the **Diff / Preview / Details** tabs), and the old exact decision-label strings (now de-jargoned — see (e) below). The §2 strings still apply to the step-1 dialog and the result window. The apply pipeline (step 1/2 confirms, `Apply defaults…` / `Apply selection…` semantics, Undo) is unchanged.

**Setup:** the same "Twenty-fifth Sunday after Pentecost" demo pair as R40/R41 (base + edited HTM + sidecars). This run: **126 elements — 53 unchanged · 13 updated · 5 added · 55 removed, no conflicts, no option changes**. Re-import the edited file against the base project; let the diff window open.

**(a) S5 — status bar (exact shape):**
1. The top line reads **`126 elements`**, then one rounded pill per *populated* group in the fixed order — here `13 updated` · `5 added` · `55 removed` (zero-count groups earn no chip; on a run with conflicts the order is always conflicts → updated → edited → added → removed → user-owned → unchanged).
2. Right of the chips: **`126 of 126 shown`**.
3. The muted line below: **`Source HTML changed since the import (sha <first 12 hex>… → <first 12 hex>…) · options: no changes`** (the sha pair only when both shas are stored). No click behavior while options are unchanged.
4. On a run **with** option changes (e.g. toggle `UseCopyTitle` between runs): the line ends `… · options: 2 changed` and gets a hand cursor — clicking it expands an indented per-option list beneath (`    UseCopyTitle: True → False`, plus `   (changes the element count)` when the option affects the element count); clicking again collapses it.

**(b) Chip filter + "Showing" hint row:**
1. Click the **`5 added`** chip → it fills solid (group color, white text); the sidebar shows **Added rows only**; the count reads `5 of 126 shown`; the first line of the list is **`Showing: Added`** plus a **`✕ all`** button (tooltip `This list is filtered — click ✕ all to show every group`).
2. Click **`✕ all`** → the filter clears, every group returns, the chip unfills, the count is back to `126 of 126 shown`.
3. Click an *active* chip again → toggles off (tooltip: `Show only added (click again to clear)`).
4. The same filter is reachable from the list side: click the **Removed** group *header* (anywhere except its chevron) → the identical filtered state; click the header again to clear.

**(c) S1 — grouped sidebar rows:**
1. Group headers top-to-bottom: `Updated` · `Added` · `Removed` · `Unchanged` (no conflicts/edited/user-owned in this run) — each a colored dot + bold singular label + gray count + chevron. **Unchanged starts collapsed** (chevron `▶`, no rows); the others expanded.
2. Click the Unchanged chevron → its 53 rows expand (chevron flips to `▼`); click again → collapses. A chevron click **does not** filter (no `Showing:` row, no chip fills — the swallow works).
3. Row cards: a 3px accent bar in the group color at the left edge; line 1 = element name (semibold, ellipsized) + a default-action pill at the right — here `→ NEW` (updated and added) and `- remove` (removed); line 2 = the muted sub line, ` · `-joined parts that apply: the change reason, `N asset(s)` (a hymn with an image shows `… · 1 asset`), and `no html` when the parser stored no markup (a caption).
4. Hover any row: the tooltip carries the demoted metadata — type · block · `inferred` / `malformed (never auto-merged)` / `identity guess` (as present), a `change reason: …` line, and the source indicator `✓ same` / `— user text` / `⚙ generator` / `✎ source`.
5. Keyboard-selecting a group header or the hint row does **not** blank the detail pane — the selection bounces back to the last real row (the detail zone stays intact).
6. **Alt+↓ / Alt+↑** (with the list focused) jumps between *decidable* elements only — updated/added/removed here; unchanged rows are skipped — wrapping at the end of the list. Plain ↑/↓ still steps row by row.

**(d) S2 — detail header + Details tab:**
1. Select an UPDATED hymn: the header row = name (bold 14px) + a white-on-blue **`Updated`** chip + the human reason (`source changed` for this hymn — the `ChangeReason`, or the class sentence when the entry has none) + **`▣ 1 asset`** at the right.
2. The 11-field metadata grid (id · type · block · order · inferred · marked · malformed · generator · fingerprint · lines, plus the `change reason` row when present) is **not** in the header — it is on the **Details tab**, above the asset section: `1 asset referenced by this element:` + the thumbnail row with its status.
3. A zero-asset element (a caption): no `▣ N assets` label in the header and **no asset section at all** in the Details tab (the old `This element references no image assets.` sentence is gone).
4. Warning chips, when present, sit under the header row: `⚠ MALFORMED — never auto-merged (plan §7 R2); if you choose Adopt NEW, the engine forces Keep Current` / `identity resolved by the fallback alignment (a guess — verify this is the right element)`.

**(e) S4 — decision bar (top of the detail, above the tabs) + de-jargoned status:**
1. UPDATED element: status **`Default: Adopt NEW — change with the buttons`**; buttons `[Adopt NEW]` (solid-blue primary) `[Keep current]` `[Hand-merge…]`. Click `Adopt NEW` → `Decision: ADOPT NEW — applied to this element`; `Keep current` → `Decision: KEEP CURRENT — new changes discarded`; `Hand-merge…` → `Decision: HAND-MERGED — the text you edited is used verbatim`, and the hand-merge panel (editable box + `Paste CURRENT` / `Paste NEW`) opens below the panes in the Diff tab.
2. ADDED element: status `Default: ADD to project — change with the buttons`; buttons `[Add to project]` (primary) `[Exclude]`; click `Exclude` → `Decision: EXCLUDE — the element will not be added`.
3. REMOVED element: status `Default: REMOVE from project — change with the buttons`; buttons `[Remove from project]` (primary) `[Keep in project]`; click `Keep in project` → `Decision: KEEP in project`.
4. UNCHANGED: no buttons, status `Decision: none — display only`. (USER_OWNED: `Decision: none — your element, display only`. USER_EDITED: `Decision: keep your edit (the new run made no change here) — display only` — display-only, no buttons.)
5. CONFLICT (a run with conflicts — e.g. the R15 hand-crafted case): the bar is `[Adopt NEW]` (primary) `[Keep current]` `[Hand-merge…]` **plus** the `Remove from project` checkbox (R2-6); the per-hunk `adopt NEW` checkboxes + hunk cards stay in the Diff tab below the panes (the `Per-hunk decisions` section). Status in the Auto state: `Decision: none yet — tick the hunks, or pick an action`; with `Remove from project` ticked: `Decision: REMOVE from project` (the checkbox wins over the content mode).
6. The Diff tab shows the class note under the panes: UPDATED `NEW differs from CURRENT — the generator changed this element.` · CONFLICT `1 hunk disagrees — decide per hunk below, then act on the whole element.` (or `N hunks disagree …`) · ADDED `New element — not present in BASE or CURRENT.` · REMOVED `Dropped by the new run. The default removes it from the project.` · USER_EDITED `CURRENT holds your edit; NEW (regenerated) would drop it.` · USER_OWNED `You own this element — the generator never touched it.` · UNCHANGED `Identical across all three runs — nothing to decide.`

**(f) Preview tab (S3):**
1. The **Preview tab is present** for elements with stored HTML, and the element's source HTML renders into a fresh temp page (WebView2) **the moment the row is selected** — the rendered page is the default display; `View raw (debug)…` is a secondary button, off by default.
2. Toolbar: `BASE | NEW` (active, bold) / `NEW only` mode buttons + `View raw (debug)…` + `Open in browser…`; the title reads `Source HTML — rendered (BASE | NEW)`; both columns render **full height** (the old 420px shell cap is gone — long hymns scroll inside their column).
3. Click **`NEW only`** → the page re-renders with the NEW column alone at full width; the title becomes `Source HTML — rendered (NEW only)`; the button states swap (NEW only bold). Click **`BASE | NEW`** to revert. The mode persists across later element selections and applies to the `Open in browser…` window too.
4. An element with **no stored HTML**: the **Preview tab is hidden entirely** (the tab strip reads `Diff | Details`), and if the Preview tab was on show the window switches back to the **Diff** tab first. Selecting an element that *has* stored HTML re-shows the tab.
5. `Open in browser…` renders the same page (mode respected) in the standalone 900×700 window.

**Gates:** build **0 errors / 339 warnings** (baseline); tests **422/422**. This case is WPF-only (rendering + interaction) — the engine behavior it depends on (classification, defaults, decisions) is already pinned by R14/R25/R30/R40/R41.

**Note:** `reimport-diff-ui-proposals.md` Proposal A, §8 defaults locked: the 3-way diff gets the most real estate (the **Diff** tab is the default — panes in the Star row, the hunk/decision controls scroll-capped at 420px); the decision bar sits at the top of the detail; the preview renders the element in context (BASE | NEW side-by-side default + NEW-only toggle) via a fresh-GUID temp page per navigation with the sidecar CSS cached for the window's lifetime (cleaned up on `Closing`); the classification word leaves the row body (the accent bar + group header carry it); the metadata grid + assets demote to the Details tab; the status bar is one muted line (source + options; click to expand the option list when options changed).

### R43 — S1 enhancement: sidebar sort-mode toggle (Grouped ↔ Source order)

**Adds to R42(c):** an `Order:` row above the sidebar list — `[Grouped]` (the default, bold) / `[Source order]` — switches the list arrangement. The report's `Elements` list already IS the display order (new (THEIRS) document order, then REMOVED, then USER_OWNED — see the `BuildContent` comment), so source-order mode is simply that natural order with no group headers.

**Setup:** the same "Twenty-fifth Sunday after Pentecost" demo pair as R40–R42 (126 elements — 53 unchanged · 13 updated · 5 added · 55 removed). Re-import the edited file against the base project; let the diff window open.

**(a) The toggle row:**
1. Above the sidebar list: `Order:` label + `[Grouped]` (bold = active) + `[Source order]` buttons, same segment pattern as the Preview tab's `BASE | NEW` / `NEW only`. Tooltips: `Grouped` → `Group rows by classification (Conflicts · Updated · Edited · Added · Removed · User-owned · Unchanged)`; `Source order` → `Rows in the order they appear in the source file (new document order, then Removed, then User-owned)`.
2. Click **`Source order`** → all 126 rows in report order: the 71 present-in-NEW elements (unchanged · updated · added) in the new file's document order, then the 55 Removed rows, then User-owned (none in this run). **No group headers.** `Source order` goes bold; `Grouped` returns to normal weight.
3. Click **`Grouped`** → the grouped view returns with its previous collapse state (e.g. Unchanged still collapsed if collapsed under R42(c)).
4. Toggling mid-review **keeps the current selection**: select a middle Updated hymn, switch to Source order — that hymn is still selected and the detail zone is unchanged; switch back — still selected. (If the current element were filtered out, the selection falls back to the first visible row, as before.)

**(b) Everything else keeps working in source-order mode:**
1. Chip filter: click the **`5 added`** chip → the `Showing: Added` + `✕ all` hint row at the top, Added rows only (in document order), `5 of 126 shown`; `✕ all` clears it.
2. **Alt+↓ / Alt+↑** still jumps between decidable rows (updated/added/removed here) through the flat list, wrapping at the end.
3. Row cards are identical to R42(c): 3px accent bar, name + default-action pill, muted sub line, hover tooltip with the demoted metadata.
4. Group collapse state is **not lost** across a round trip (it is re-applied when Grouped returns).

**Gates:** build **0 errors / 339 warnings** (baseline); tests **422/422**.

**Note:** keeping the selection across a list re-render is a small `RefreshList` addition that also applies to chip-filter round trips — if the currently selected element is inside the filtered group, it stays selected instead of the list jumping to that group's first row.

---

### R44 — W5.3 rework (Round 4 Style B): kdiff3-style 3-pane row-triple viewer + split + decision cards

> **Supersedes (diff zone only, 2026-11-25):** §2 item 4's per-classification text panes (the UNCHANGED/USER_EDITED two-pane and ADDED/REMOVED/USER_OWNED single-pane layouts) — every classification now renders the same three-column **BASE | CURRENT | NEW** row-triple grid. Also supersedes R18–R37's pane-zone mechanics: the ±10 Pane-context stepper, cross-pane scroll sync, the amber element-span tint, and the reference-keyed direction-aware coloring are retired in favor of the locked Round-4 Style B behavior (reference selector = recolor-only; Context combo 3/5/10/All re-groups hunks; per-(sub-)hunk decision cards). R21/R27–R32 remain as historical record.

**Setup:** R4's state (fixture2 against fixture1 with the two caption edits — gives GENERATED_UPDATED + USER_EDITED rows) plus R15's hand-crafted conflict setup, using a conflict element whose hunk reads `changed 7–8, 10` (display lines: date line, time line, and a CCLI addition). For step 4, craft one more variant: an element where BASE lacks a line that both CURRENT and NEW insert at the same position with different text (edit the project to add line X after line 5; change the source HTML to add line Y in the same place).

**Steps:**
1. **Updated element (GENERATED_UPDATED):** select the reading row → all three panes render as aligned rows; the modified lines are purple (`#F4F0FB`) with only the changed characters accented in the NEW pane, and plain in the BASE and CURRENT panes at those rows. Toggle "modified blue" on: the same lines re-render in the blue family (`#EEF4FD`).
2. **Edited element (USER_EDITED):** select a hymn-caption row → the user's line is purple in the CURRENT pane; the NEW pane is plain at that row (NEW equals BASE).
3. **Conflict element:** select the CONFLICT row → both panes are purple on the divergent lines, and each conflict modified row carries a `⚡` prefix + red bottom edge; where one side deletes a line the other modifies, the deleting pane shows it red (`−`) and the other pane purple.
4. **Both-sides-inserted-different-lines:** select the crafted variant → both panes show their own inserted line (green `+`), and the BASE pane is blank at that row (a gap cell with a `·` gutter).
5. **Context:** default ±3 hides distant context behind grey "+N" expander rows; clicking a "+N" row reveals exactly that stretch (clicking again re-collapses it); Context → 10 widens every hunk's window and re-groups close changes into fewer hunks; All shows the whole file with no collapses.
6. **Multiple hunks:** an element with ≥ 2 distant change regions renders independent hunk headers (`HUNK n · shown lo–hi · changed …`), each with its own context window and — for CONFLICT / GENERATED_UPDATED — its own decision card below the panes, in effective hunk order.
7. **Split a hunk:** on R15's conflict element (hunk `changed 7–8, 10`) the header offers `⎇ split before 8`, `split before 9`, and `split before 10` — no button for 7 (the left half would be empty). Click **split before 10** → HUNK 1 (lines 7–8) + HUNK 2 (line 10), each with its own card. Check only HUNK 1's `adopt NEW` checkbox → the decision label goes HAND-MERGED, and applying (`Apply selection…`) adopts only the date/time lines while the CCLI addition is kept current.
8. **Progressive split:** from step 7, click **split before 8** on HUNK 1 → three single-line hunks (changed labels 7 / 8 / 10); every hunk shows its own changed line with its own context window — a changed line belongs to exactly one sub-hunk. (Adjacent sub-hunks' context windows may overlap, so plain context rows can appear under two headers — the mock's behavior, spec §3.6; what must never happen is a row duplicated *within* one hunk's window.)
9. **Split invalidation/reset:** switch to another element and back → the splits are gone (default hunking restored, card decisions cleared); change the reference or the context while a split is active → the split is discarded and hunks re-grouped; `reset splits` restores the default hunk and clears the card decisions.
10. **Whole-file scope:** grey horizontal rules mark the element span boundary (`element begins — {name}` / `element ends`) with no amber tint anywhere (the old span tint + R3-1 markers are retired); out-of-span context is collapsed, in-span rows never collapse.
11. **Colors… picker:** the Modified swatch accepts a `#RRGGBB` value and re-renders immediately; purple and blue both render distinctly from the green added / red deleted tints (reset restores the active hue's default).
12. **Hand-merge prefill (CONFLICT):** unchanged from W3.x — with a mixed card selection, `Hand-merge…` still splices each hunk's `Hunk.CurrentText`/`NewText` correctly into the editor (regression check).

**Expect:**
- The reference selector changes coloring only — never the hunk list or which lines are shown; switching it while a split is active discards the split.
- Per-pane gutters are running line numbers: add/ctx/mod rows bump their own pane, deleted rows ghost the reference text with the reference side's own line number, gap cells show `·` and bump nothing.
- Card decisions survive context re-grouping when a hunk's span key matches (decisions keyed by row span); a fresh element starts Auto.
- Gates: build **0 errors / 339 warnings** (baseline); tests **464/464** (engine untouched this session — W5.1/W5.2 already pinned).

**Note:** WPF can't run headless, so this is manual-only; the engine half (`ThreeWayLineDiff.Diff` / `GroupHunks` / `CanSplit` / `Split`) is unit-tested (`ThreeWayLineDiffTests`, 34 tests) and the differ wiring by `ThreeWayChunkDifferTests`. Mechanism: new partial file `SlideCreater\LSBReImportDiffUI.ThreeWay.cs` (row-triple viewer, always-folded item stream, per-pane gutters, hunk headers with split buttons + reset, collapse toggles that rebuild the item stream from scratch each render, per-(sub-)hunk cards in `diffExtrasHost`, char-level marks ported from the mock's capped-LCS `charDiff`); `ElementUiState` gains `ManualHunks` / `ManualRef`+`ManualCtx` / `HunkDecisions` (key `{FirstRow}-{LastRow}`) / `OpenStretches`; element-switch invalidation clears the old entry's manual state + decisions but keeps open stretches. Retired: `MergedAgainstReference`, the amber span tint, R3-1 markers, the ±10 stepper, scroll sync, and the per-classification pane layouts.

### R45 — Round 5 Phase A: decision state model + merge-product composition (hand-merge flow retired)

> **Supersedes (decision zone only, 2026-11-26):** R44's per-(sub-)hunk decision cards ("adopt NEW for this hunk" checkboxes), the all/mixed/none mode derivation, and the hand-merge editor + `Hand-merge…` button — replaced by span-keyed per-hunk version picks (`HunkPicks`) with [Adopt NEW] / [Keep current] as bulk-pick actions (D5). The 3-pane viewer, header split buttons, context combo, reference selector, ADDED/REMOVED buttons and the "Remove from project" checkbox are unchanged.

**Setup:** R15's hand-crafted conflict setup (a CONFLICT element whose hunk reads `changed 7–8, 10` — date line, time line, CCLI addition) plus R4's GENERATED_UPDATED row.

**Steps:**
1. **Conflict element:** select the CONFLICT row → no decision cards below the panes; the note offers per-hunk picks from the hunk headers (Phase C) or the bulk actions; the decision bar shows [Adopt NEW] · [Keep current] + "Remove from project" — no "Hand-merge…" button, no hand-merge editor.
2. **Bulk adopt:** click **Adopt NEW** → label "Decision: ADOPT NEW — applied to this element"; `Apply selection…` → the element's text in the project is exactly the NEW text (every line, terminators included).
3. **Bulk keep:** on a fresh conflict row click **Keep current** → label "Decision: KEEP CURRENT — new changes discarded"; apply → the element keeps its CURRENT text byte-exact.
4. **Split + reset after bulk pick:** from step 2's state split the hunk before line 10 (two sub-hunk headers render, no cards); `reset splits` restores the single default hunk; `Apply selection…` still applies the full NEW text (the element mode persists across re-grouping).
5. **Remove-from-project precedence:** on a conflict row tick "Remove from project" → label "Decision: REMOVE from project"; click **Adopt NEW** → the checkbox auto-unchecks (R2-6); with it ticked, apply removes the element from the project.
6. **Generated-updated default:** select R4's updated row and `Apply defaults…` without touching anything → the NEW text is applied (the classification default).

**Expect:**
- The window opens and every round-4 viewer mechanic still works (reference selector recolors only, context re-groups hunks, splits invalidate per snapshot) — the retired controls are gone: no cards, no hand-merge editor, no "Hand-merge…" button.
- Applying a bulk-picked element writes exactly that side's text into the project (byte-exact incl. terminators — reconstruction invariant).
- Gates: build **0 errors / 339 warnings** (baseline); engine tests **464/464**; new `SlideCreaterTests` suite green (`MergeProductComposerTests`) covering all pick combinations, edits winning, dropped lines and terminator preservation.

**Note:** WPF is manual-only; the composition half is unit-tested headlessly in `SlideCreaterTests\MergeProductComposerTests.cs` (new test project referencing SlideCreater). Mechanism: `ElementUiState.HunkDecisions` / `HunkAdopt` / `HandEdit` / the derived 2-way `Hunks` are replaced by span-keyed `HunkPicks` (`Dictionary<string, HunkPick>`) + `HunkLineEdits` (row → user text; written from Phase D on); `DecisionMode.HandMerged`, `_handMergePanel`/`_handMergeEditor`, `PrefillHandMerge`, `ComposeHandMerged`, the hunk-card strip (`RebuildHunkCards`/`MakeThreeWayCard`) and the all/mixed/none derivation are retired; [Adopt NEW] / [Keep current] become bulk picks (D5); `ApplySplit` inherits an explicit parent pick into both sub-hunks (D3). New pure helper `SlideCreater\MergeProductComposer.cs`: `ComposeMergeProduct(entry, picks, edits)` + the shared per-line provenance (`ctx / from-base / from-current / from-new / user / unresolved / dropped`). Materialization still keys off the derived mode — full D7 picks+edits materialization lands in Phase E.

### R46 — Round 5 Phase B: right-click split menu on rows (R5-1) + partitioned hunk context windows after splits (D11)

> **Supersedes (viewer zone only, 2026-11-26):** R44 step 8's expectation that "adjacent sub-hunks' context windows may overlap" — after a split, consecutive hunk windows are now clamped to a shared midpoint boundary so no row renders under two headers (D11). Everything else in the viewer is unchanged: the header `⎇ split before N` buttons keep working alongside the new menu as the quick path (Q5), and R45's decision-zone behavior is untouched.

**Setup:** R15's hand-crafted conflict setup — a CONFLICT element whose single hunk reads `changed 7–8, 10` (display lines: date line, time line, unchanged line 9 between them, CCLI addition), Context at the default ±3.

**Steps:**
1. **Menu appears on right-click:** right-click any row of the element → a context menu opens at the cursor with two items, "Split hunk before line N" and "Split hunk after line N", where N is that row's gutter number (the canonical aligned-row number — exactly what the headers and ⎇ buttons show).
2. **Per-boundary enablement:** right-click display line 7 (first changed line of the hunk) → *before* disabled with tooltip "Both halves must keep at least one changed line", *after* enabled. Right-click line 9 (unchanged, inside the span) → both items enabled. Right-click line 10 (last line of the hunk) → *before* enabled, *after* disabled with the same tooltip.
3. **Split via menu:** right-click line 8 and pick **Split hunk after line 8** → identical result to the header's `⎇ split before 9` button: HUNK 1 (changed 7–8) + HUNK 2 (changed 10), each with its own header; an explicit parent version pick is inherited by both sub-hunks (D3, R45).
4. **Outside a hunk:** right-click a context-padded row outside the changed span (e.g. display line 4 or 13) → one disabled item "Not inside a change hunk" with tooltip "Only lines inside a hunk can be split"; nothing happens on click. Same for an expanded "+N" gap/tail row.
5. **D11 partitioned windows:** from the default single hunk (shown 4–13), right-click line 9 and pick **Split hunk after line 9** → HUNK 1 `shown 4–9 · changed 7, 8` and HUNK 2 `shown 10–13 · changed 10`: the two natural ±3 windows (4–11 / 7–13) are clamped to a shared boundary at line 9/10 — no row renders under both headers, the windows stay adjacent with no gap between them, and each sub-hunk keeps its own changed rows inside its window.
6. **Header buttons unchanged:** the `⎇ split before N` buttons still offer exactly the same boundaries as the menu (label N ↔ splitRow = N−1) and produce identical results; `reset splits` restores the single default hunk and clears picks.

**Expect:**
- A menu item is enabled exactly when the engine's `ThreeWayLineDiff.CanSplit` is true for that boundary — both halves keep at least one changed row (the span-edge boundaries are never offered as valid); disabled items carry the explanatory tooltip on hover.
- After any split, every rendered row belongs to AT MOST ONE hunk window (D11): no overlapping context between consecutive sub-hunks; each sub-hunk's changed rows stay inside its own clamped window; windows remain non-empty and render back-to-back when adjacent.
- Gates: build **0 errors / 339 warnings** (baseline); engine tests **464/464**; `SlideCreaterTests` green (`MergeProductComposerTests` 18/18).

**Note:** WPF is manual-only — the menu and the clamping are render-side. Mechanism: `AppendRowTriple` attaches a `MouseRightButtonUp` handler to each row's grid → new `ShowRowSplitMenu(entry, rowIndex)` resolves the containing effective hunk by its CHANGED span (context-padded window rows outside the span are not splittable) and builds a programmatic WPF `ContextMenu` (house style — no XAML); enabled items call the existing `ApplySplit` (D3 inheritance + re-render), so menu and ⎇ buttons share one code path. D11: `RenderItems` computes every hunk's natural ±ctx window first, then a single left-to-right pass clamps each overlapping consecutive pair to a shared boundary at the midpoint of the overlap (`mid = floor((hiPrev + loCur)/2)`; prev.hi = mid, cur.lo = mid+1) — an exact port of the mockup's `buildItems5`; the header's "shown lo–hi" now reflects the clamped window while split-button validity stays span-based.

### R47 — Round 5 Phase C: per-hunk version pick in hunk headers (R5-2) + live unresolved count (D6)

> **Supersedes (decision label only, 2026-11-26):** R45 steps 2–3's whole-element mode strings ("Decision: ADOPT NEW — applied to this element" / "Decision: KEEP CURRENT — new changes discarded") and step 1's "(Phase C)" placeholder — for decidable classes (CONFLICT / GENERATED_UPDATED) the label now reports live per-hunk state instead of a whole-element mode. The decision bar itself is unchanged from R45 ([Adopt NEW] · [Keep current] as bulk picks + CONFLICT "Remove from project"), and all viewer mechanics are unchanged from R46.

**Setup:** R15's hand-crafted conflict setup (a CONFLICT element whose hunk reads `changed 7–8, 10`) plus R4's GENERATED_UPDATED row.

**Steps:**
1. **Conflict header control:** select the CONFLICT row → each hunk header carries a segmented **BASE · CUR · NEW** control and a red **⚡ unresolved** pill (no explicit pick yet); the decision label reads "⚡ 3 unresolved lines — pick a version per hunk, or edit the merge result directly" (the changed-row count of unpicked hunks).
2. **Pick NEW:** click the header's **NEW** segment → that segment turns amber and the pill flips to green **✓ from NEW**; the label becomes "✓ All lines resolved — the merge result is final".
3. **Clear by re-clicking active:** click the now-active **NEW** segment again → the pick clears back to the classification default (CONFLICT = unresolved): the highlight disappears, the red ⚡ pill returns and the label reports the unresolved count again.
4. **Generated-updated implicit default:** select R4's GENERATED_UPDATED row → its hunk header shows no explicit pick but a green **✓ from NEW** pill (D4: implicitly adopts NEW); click **CUR** → CUR turns amber + "✓ from CURRENT"; re-clicking CUR clears back to the implicit NEW.
5. **Bulk actions still set every hunk:** [Adopt NEW] / [Keep current] in the decision bar pick a version for all effective hunks at once — every header's control and pill re-renders to match, and the label updates accordingly.
6. **Split inherits picks (D3):** with an explicit pick on a hunk, split it (⎇ button or right-click menu) → both sub-hunks inherit that pick; each renders its own segmented control + green pill. `reset splits` clears the inherited picks along with the manual list.
7. **Non-decidable classes:** ADDED / REMOVED / UNCHANGED rows keep informational-only headers — no pick control, no pill.

**Expect:**
- The header's segmented control highlights exactly one segment (the effective pick) and the pill reports it: green "✓ from BASE/CURRENT/NEW" when resolved, red "⚡ unresolved" otherwise; clicking an inactive segment sets that hunk's explicit pick, clicking the active segment clears it back to the classification default.
- The decision label always reflects live state for decidable classes: "⚡ N unresolved lines — …" (N = changed rows inside unpicked effective hunks) or the resolved string; the CONFLICT "Remove from project" checkbox still wins ("Decision: REMOVE from project").
- Gates: build **0 errors / 339 warnings** (baseline); engine tests **464/464**; `SlideCreaterTests` green (`MergeProductComposerTests` 18/18).

**Note:** WPF is manual-only — the controls are render-side. Mechanism: `AppendHunkHeaderRow` appends, for decidable classes only, a segmented BASE/CUR/NEW control + status pill (dark-header palette matching the mockup's `.pickseg` / `.hpill`); all three segments route through one handler `SetHunkPick`, which writes the span-keyed pick into `ElementUiState.HunkPicks` (or removes it on clear) and re-renders viewer + decision label in place. `EffectivePick` resolves explicit picks against D4's classification default; `UnresolvedLineCount` counts changed rows inside unpicked effective hunks for the D6 label. Setting a concrete version also deletes every merge-display line edit inside that hunk's span (D14 — lines re-derive from the new pick); clearing to unresolved and splitting leave edits alone, as does bulk picking per hunk (`SetMode` now clears + re-renders too). The D14 edit-clearing is wired but unobservable until Phase D makes merge-display lines editable.

---

### R48 — Round 5 Phase D: live MERGE RESULT pane (R5-3/R5-4) + per-line editing (D12) + canonical gutters (D13)

> **Supersedes (USER_EDITED only, 2026-11-27):** R45's "display only" status for USER_EDITED rows — the decision bar now carries [Keep your edit] / [Adopt NEW], and `MaterializeDecisions` honors the mode (`AdoptNew → ChunkDecision.AdoptNew`, else KeepCurrent). Also supersedes R46/R47's per-pane running line counters: gutters are now canonical aligned-row numbers (D13), so split-menu "line N" matches the screen at every context level.

**Setup:** R15's hand-crafted conflict setup (a CONFLICT element whose hunk reads `changed 7–8, 10`) plus one ADDED row, one REMOVED row and one USER_EDITED row from a real service pair.

**Steps:**
1. **Pane always visible (R5-3):** select any class → a right-side **MERGE RESULT** pane sits next to the three-pane viewer — own `ScrollViewer`, drag handle between them (min ~260px, max 70% of host), header with title + hint + live badge, and an origin legend row (B slate / C amber / N violet / ✎ gold / ⚡ red / — struck).
2. **CONFLICT content:** one line per aligned row of the complete product document: picked rows colored by origin (BASE slate / CURRENT amber / NEW violet) with a B/C/N gutter tag; unpicked changed rows are red ⚡ showing the reference-side text; gaps and dropped lines show "·" in the gutter and consume no number. Badge reads **⚡ N unresolved** (red); the element-header status line matches it exactly.
3. **Pick flips the pane:** click a hunk header's segment → that span's lines take the picked origin color, badge/label update live; pick every hunk → badge flips to green **✓ resolved**. Re-clicking an active segment clears back to the classification default and the red ⚡ lines return.
4. **Edit a line (D12):** type into any line of a decidable class (including struck-through dropped ghosts) → the line restyles gold ✎ in place — caret preserved, other lines' styling untouched; badge/label patch without rebuild. Enter inserts a line within the edit (stored text keeps newlines). Right-click menu: **Revert this line** (disabled when the line has no edit) restores the picked/default text and re-derives; **Copy line text** copies the current (possibly edited) text.
5. **Edits resolve:** editing every line of an unpicked hunk flips the badge to ✓ resolved — edited lines win over picks, so label and badge agree with the pane line-by-line.
6. **ADDED / REMOVED live content:** [Add to project] / [Exclude] flip ADDED between violet NEW lines and struck-through ghosts (badge "✓ will be added to project" ↔ "⌫ excluded — not in the result"); [Remove from project] / [Keep in project] flip REMOVED between amber CURRENT lines and struck-through ghosts ("✓ kept in project" ↔ "⌫ will be removed from project").
7. **CONFLICT remove override:** check "Remove from project" → every line becomes a struck ghost (the checkbox wins over the picks); badge "⌫ will be removed from project". Unchecking re-derives from the picks.
8. **USER_EDITED mode buttons:** [Keep your edit] shows CURRENT text with changed lines amber; [Adopt NEW] flips to violet NEW lines and drops the edit (label: "Default: KEEP your edit — …" ↔ "Decision: ADOPT NEW — your edit is dropped").
9. **Canonical gutters (D13):** every source-pane cell that has a line shows its aligned-row index+1; gaps and file-context rows show "·"; the split menu's "Split hunk before/after line N" numbers match the screen at every context level.

**Expect:**
- Every pick / split / edit change updates the pane display immediately; provenance colors match the picks; unresolved lines are marked line-by-line (red ⚡) and in the badge; editing restyles gold without losing the caret or other lines' styling; Enter adds a line within an edit; revert restores the picked text; dropped lines stay visible as struck ghosts with "·" gutters.
- Every class shows its apply-result pane: CONFLICT/GENERATED_UPDATED get picks + editing, ADDED shows NEW content (struck when excluded), REMOVED shows CURRENT struck (amber when kept), USER_EDITED/USER_OWNED show CURRENT with changed lines amber, UNCHANGED duplicates the element.
- Gutter / menu / header numbers agree at every context level; label and badge never disagree (both derive from the same provenance).
- Gates: build **0 errors / 339 warnings** (baseline); engine tests **464/464**; `SlideCreaterTests` green (**18/18**, `MergeProductComposerTests`).

**Note:** WPF is manual-only — the pane is render-side, but its content is exactly what `ComposeMergeProvenance(entry, EffectiveHunks, picks, edits, refSide)` returns (the Phase A contract), so pane↔apply byte-exactness holds for Phase E. Mechanism: Variant A layout (`_bodyRow` grid [viewer * | handle auto | merge fixed 340px] in `panesHost` row 1; drag handler clamps min 260 / max 70%); `RebuildMergePane` runs from `RebuildPaneGrid` (every viewer re-render) and directly from the ADDED/REMOVED/remove-conflict handlers whose state flips pane content. Editable lines are per-line multi-line TextBoxes committing to `HunkLineEdits[rowIndex]` on TextChanged with an in-place gold restyle (caret-safe); badge + label patch in place via `UpdateDecisionLabel → PatchMergeBadge` (no rebuild, no call cycle). `UnresolvedLineCount` is now provenance-based — it counts `kind == Unresolved` over the display-mode composition, so the D6 label and the pane badge share one source of truth. D13: gutters are the aligned-row index+1 ("·" for gaps / file-context rows), replacing the per-pane running counters.

---

### R50 — Round 6 F2: equal-width three panes with linked per-pane horizontal scrolling (one scrollbar set)

**Setup:** an element with at least one long line (> ~57 chars ≈ a third of a typical window in Consolas 11) on any side — e.g. a minified / inline-CSS line from a real service pair, or R15's hand-crafted conflict setup with a long attribute string added to one hunk line.

**Steps:**
1. **Equal panes, always all three visible:** select the element → each pane gets exactly 1/3 of the viewer width (star columns), so BASE / CURRENT / NEW are side by side at every window size — no matter how long the lines are. Resizing the window or dragging the merge-pane handle re-splits the thirds live.
2. **No wrapping + ONE set of linked scrollbars:** every cell renders its full line on ONE row (no mid-line wrap). When lines are wider than a pane's 1/3 slot, exactly ONE set of horizontal scrollbars appears — under the widest line block, one bar per pane in the same row; no other scrollbar rows anywhere. Dragging ANY of them scrolls ALL THREE panes together to the same character range (side-by-side comparison). Where a pane's lines are shorter than another's, that pane clamps at its own max and never loses content — scrolling back always shows whole lines.
3. **Rows stay aligned:** vertical scrolling is shared across the whole viewer, and every cell has a uniform explicit height (measured single-line height + the conflict-mod bottom edge), so rows line up across panes whether or not any pane is scrolled horizontally.
4. **Headers are static:** the pane-header row (BASE / CURRENT / NEW + REF badge + line counts) sits in fixed star columns above its panes — no scroll sync needed, since panes never move as a whole.
5. **Full-width items span all panes:** separators ("ELEMENT BEGINS/ENDS"), "+N" collapse bars, and hunk headers stretch across the full viewer width (all three panes) in the shared flow — they never scroll away from their lines.
6. **Stable under state changes:** toggle a collapse open/closed, change Context ±, switch reference → re-renders keep the same 1/3-1/3-1/3 layout (star columns can't reflow); short lines still fill their full band width (cells carry MinWidth = the pane's viewport width).

**Expect:**
- All three panes visible side by side at every size; long lines never wrap; exactly ONE row of linked scrollbars (under the widest line block) drives all three panes to the same character range, with shorter panes clamping without losing content; rows stay line-aligned across panes under any combination of vertical/horizontal scrolling; headers always above their panes.
- Gates: build **0 errors / 339 warnings** (baseline); engine tests **all passing** (528/528 at writing — includes the parallel multi-file test additions).

**Note:** WPF is manual-only — purely render-side (`LSBReImportDiffUI.ThreeWay.cs` only; the merge pane keeps its own independent ScrollViewer and needs no sync). REVISED after first implementation (the original F2 sized panes to content in one shared horizontal scroll, which pushed panes off-screen): each pane is now a star column (1/3 of the viewer); consecutive line rows are buffered per pane and flushed as a "line block" — a 3-star grid whose cells are each pane's own horizontal `ScrollViewer` over that pane's cell stack; chrome items (separator / collapse / hunk header) go straight into the shared full-width flow. Every cell gets a uniform explicit height (`MeasureLineHeight()` + 2.5 for CONFLICT mod bottom edges) so independent per-pane stacks can't drift out of row alignment, and each cell binds `MinWidth` to its own pane's `ViewportWidth` (FindAncestor binding — level **1**, since code-set `AncestorLevel` is 1-based and 0 throws) so short lines still fill the full band. The body is one shared vertical ScrollViewer with horizontal scrolling disabled; pane headers are static star columns — the old header/body offset-mirroring code is gone. REVISED #2 after user feedback (a bunch of unlinked scrollbars): only the line block with the widest content across all three panes keeps `Auto` bars in every pane (one visible row); every other per-pane ScrollViewer is `Hidden` but still programmatically scrollable; ALL per-pane viewers are linked via bidirectional `ScrollChanged` with a re-entrancy guard — dragging any visible bar sets every viewer's horizontal offset, each clamped to its own max so shorter lines never lose content. Per-run display widths are measured (`MeasurePaneText`, Consolas 11) while rows are buffered to pick the master block.

---

### R51 — Round 6 F3: default reference side is CURRENT (SPEC CHANGE)

**Setup:** any service pair with a PAIRED element where BASE, CURRENT and NEW differ (e.g. a user-edited element from a real pair).

**Steps:**
1. **Default REF = CURRENT:** open the window and select any PAIRED element → the pane-header REF badge reads **CURRENT**, and the toolbar's Reference combo is pre-selected to CURRENT.
2. **Coloring against CURRENT:** lines are colored relative to CURRENT — lines equal to CURRENT render unchanged (no change color), differences from CURRENT get their change coloring; BASE / NEW panes show their own text with gutter tags as before.
3. **Switching still works:** pick BASE or NEW in the combo → REF badge, coloring and merge-pane provenance all follow; a manual split made under one reference is invalidated on switch (existing W5.3 behavior).
4. **Nothing else moved:** hunk grouping, file-context location (`LocateFileContext` priority) and the apply flow are byte-identical to before — only the initial side changed.

**Expect:** the window opens with CURRENT as REF; every other behavior is unchanged from pre-F3 except that initial side.
- Gates: build **0 errors / 339 warnings** (baseline); engine tests **464/464**.

**Note:** one-line SPEC CHANGE — `_referenceSide` initializer `ReferenceSide.Base` → `ReferenceSide.Current` (`LSBReImportDiffUI.xaml.cs`). Rationale: the project's own text is what you are deciding against, so it starts as the REF badge. Everything else derives from this initializer alone (combo restore, pane coloring, merge-pane provenance); `LocateFileContext` priority and hunk grouping are untouched.

---

### R52 — Round 6 F5: flat control restyle (no default WPF chrome)

**Setup:** any service pair; open the diff window with at least one CONFLICT element (for the decision-bar checkbox).

**Steps:**
1. **Bottom bar:** [Apply selection…] is filled primary blue (#1E66C7, white text); [Apply defaults…] and [Export report (HTML)] are flat — white fill, #CBD5E1 border, rounded corners; [Cancel] is a ghost (no fill or border, muted gray text). All show hover (#F0F4F8) / pressed (#E2E8F0) feedback.
2. **Order row:** [Grouped] / [Source order] are flat buttons; the active sort mode stays bold.
3. **Preview tab:** [BASE | NEW] (bold = default mode), [NEW only], [View raw (debug)…], [Open in browser…] are all flat; the active preview mode stays bold.
4. **Tabs:** Diff / Preview / Details headers are flat cards — unselected muted gray, selected white with primary-blue text and a hover fill; no default WPF tab chrome.
5. **Toolbar:** the Reference combo is a flat white rounded box with a ▾ glyph and a plain white popup (no default WPF chrome); the changed-chars / modified toggles and [Colors…] are flat buttons.
6. **Decision bar:** per-classification action buttons — the class's default action is primary blue, the others flat; CONFLICT's "Remove from project" checkbox is a rounded square that fills primary blue with a white ✓ when checked.

**Expect:** no default WPF gradient/border chrome anywhere in this window; hover/pressed feedback on every button; bold-when-active preserved for the Order and Preview mode toggles.
- Gates: build **0 errors / 339 warnings** (baseline); engine tests **464/464**.

**Note:** WPF is manual-only — purely render-side (`LSBReImportDiffUI.xaml` `Window.Resources` + programmatic factories in `LSBReImportDiffUI.xaml.cs`). Mechanism: palette constants (flat #FFFFFF / border #CBD5E1 / hover #F0F4F8 / pressed #E2E8F0; primary #1E66C7 → hover #1A5CB0 → pressed #174F9E, white text; ghost transparent / #6B7280); `MakeFlatButton` / `MakePrimaryButton` / `MakeGhostButton` factories build rounded (5px) templates with hover/pressed triggers and per-button Padding flowing through a TemplatedParent binding (`TemplateBindingExpression` is internal to WPF — code-behind uses plain `Binding` + `RelativeSource.TemplatedParent`); `MakeDecisionButton` now delegates to the flat / primary factories; XAML-declared buttons use matching styles in `Window.Resources`; `mainTabs.ItemContainerStyle` = FlatTabItem (card headers, selected = white + primary text); the Reference combo gets a custom template (white rounded box, ▾ glyph, plain white popup whose PART_Popup binds IsDropDownOpen via TemplatedParent; an invisible header ToggleButton two-way bound to IsDropDownOpen opens/closes it); decision-bar checkboxes get a flat check template (rounded square → primary fill + ✓). The context combo keeps default chrome until F1 replaces it with flat buttons (R53).

---

### R53 — Round 6 F1: context control — [±N] [−10] [+10 lines] [Whole file] replaces the dropdown

**Setup:** any service pair; open the diff window and select an element with at least one hunk.

**Steps:**
1. **No dropdown anywhere:** the viewer toolbar's context area is now `Context  ±3  [−10] [+10 lines] [Whole file]` — a read-only value label plus three flat buttons (F5 chrome). The old combo (3 / 5 / 10 / All) is gone.
2. **Default = engine's own hunks:** the window opens at `±3` (`LineDiff.DefaultContext`) and [−10] is disabled — starting at 3, that is the floor.
3. **[+10 lines]:** each click adds exactly 10 (3 → 13 → 23 → …) and re-renders in place; the label tracks it (`±13`, `±23`, …).
4. **[−10]:** subtracts exactly 10 back down (… → 13 → 3); at 3 it is disabled again.
5. **[Whole file]:** reveals all file-context stretches at once; the label reads `All`; [+10 lines] and [Whole file] are then disabled (not hidden).
6. **Split invalidation unchanged:** with a manual split in place, any context change clears that element's splits (they were made under the old snapshot) while per-hunk picks survive (span-keyed); the window-level value persists across element switches.

**Expect:** no context dropdown anywhere in the window; the label always shows the effective window; stepping is exactly ±10 with 3 as the floor; whole-file disables the grow buttons but not [−10].
- Gates: build **0 errors / 339 warnings** (baseline); engine tests **464/464**.

**Note:** WPF is manual-only — render-side (`LSBReImportDiffUI.xaml.cs` only). Mechanism: `MakeContextControls()` builds the value label + three flat buttons (F5 helpers) per render, so enabled state is always fresh; every button funnels through `SetContext(int ctx)` — clamp to the `LineDiff.DefaultContext` floor, set `_contextLines`, invalidate the entry's snapshot (`ManualHunks/ManualRef/ManualCtx = null`) and `BuildDetail(entry)` in place (no combo-restore plumbing, so `_suppressContextEvent` is deleted). Deleted: `MakeContextCombo`, `ContextCombo_SelectionChanged`. Default stays `_contextLines = LineDiff.DefaultContext` (= 3 — the first render matches the engine's own hunks exactly).

---

### R54 — Round 6 F4: per-element selections persist across element switches + ↺ Reset (SPEC CHANGE)

**Setup:** a service pair with at least two CONFLICT or USER_EDITED elements that have hunks (call them A and B), plus one UNCHANGED element.

**Steps:**
1. **No more discard-on-leave:** on element A, split a hunk (⎇ button) and pick versions in its hunk headers; switch to element B, then back to A → the manual splits AND the per-hunk picks are exactly as left (the merge pane re-derives identically). Pre-F4 this discarded both when leaving.
2. **Mode / checkbox persist:** on a USER_EDITED element pick [Adopt NEW] (or check "Remove from project" on CONFLICT), switch away and back → the choice is still applied, decision label included.
3. **↺ Reset appears only when dirty:** with a fresh element the decision bar shows no reset button; make ANY change (mode, checkbox, hunk pick, split, or a merge-line edit) → a ghost "↺ Reset" button appears at the end of the decision-bar row (next to the status label for UNCHANGED / USER_OWNED elements, which have no other buttons). Undo everything back to defaults → it disappears again.
4. **Reset clears one element only:** with A dirty and B clean, click ↺ Reset on A → A re-renders fresh (mode Auto, per-classification remove-default, picks/splits/merge-line edits all cleared) and the button vanishes; B's state is untouched. Tooltip: "Reset this element — clear picks, splits and edits back to defaults."
5. **Apply flow unchanged:** [Apply selection…] still materializes every element's persistent state (`MaterializeDecisions` iterates all entries); D6's unresolved-hunk warning still fires per element at apply time.

**Expect:** selections are window-session-scoped and keyed by element — work through many elements, then apply once; ↺ Reset is visible only while its element is dirty and clears exactly that element (including merge-line edits), leaving all others alone.
- Gates: build **0 errors / 339 warnings** (baseline); engine tests **464/464**.

**Note:** SPEC CHANGE — supersedes W5.3's discard-on-leave (`BuildDetail` no longer nulls the outgoing element's `ManualHunks/HunkPicks`; re-entry restores everything from `_uiState[entry]`: manual splits via the snapshot check, span-keyed picks, merge pane). Mechanism: `ElementUiState.IsDirty(entry)` (dirty when `Mode != Auto`, `RemoveFromProject` differs from its per-classification default, `!AddToProject`, `ManualHunks != null`, or non-empty `HunkPicks`/`HunkLineEdits`) drives a ghost "↺ Reset" button appended to the decision bar after the per-classification control rows; visibility is refreshed from every state-change path via `UpdateDecisionLabel` (mode / checkbox / picks / merge-line edits) and `RerenderViewer` (splits, collapse toggles); click calls `ResetToDefaults(cls)` then `BuildDetail(entry)` in place. Reference/context changes still invalidate the CURRENT entry's splits as before (snapshot semantics unchanged).

---

### R55 — Round 6 F6: Details-tab asset list is a sortable 3-column table grouped by action

**Setup:** an element that references at least one asset of each kind where possible — e.g. a real service pair whose new run adds, drops and replaces assets (or hand-craft the three text sides so `oldNames`/`newNames` differ as needed).

**Steps:**
1. **Table layout:** the Details tab's "N assets referenced by this element:" title is followed by a column-headed table — [icon ~48px | Name (star) | Action ~170px]; rows are [28×28 thumbnail | name | bold short action label]. The long reason ("no longer referenced" / "new asset" / "content changed") is no longer inline — it shows as a row tooltip.
2. **Default order = grouped by action:** Dropped rows first (the risky ones), then Added, Replaced, Unchanged; within each group names are ascending. No interleaving of actions anymore. The Action header carries the direction marker (▼) from the start.
3. **Click Name:** sorts alphabetically (A→Z) and marks the Name header active with its arrow; click again → Z→A (arrow flips). Clicking a column that is already active only toggles its direction.
4. **Click Action:** re-groups by action rank; clicking it again reverses the group order (Unchanged first) while names stay ascending within each group. The sort choice persists across element switches (window-level, like context/reference).
5. **Thumbnails unchanged (R29):** real thumbnails still show the magnifier cursor on hover and open the shared preview window on click; the "?" placeholder gets neither. Added/replaced rows thumbnail from this run's staged bitmap; dropped/unchanged from the project file.
6. **Colors:** Dropped = red, Replaced = orange, Added = green, Unchanged = gray — same colors as before, now under the short bold label. No-assets elements still show no section at all (S3).

**Expect:** a column-headed table grouped by action by default; Name/Action headers toggle their direction with ▲/▼ on the active one; rows rebuild in place on every re-sort; thumbnails keep hover-magnify + click-preview; replaced/unchanged rows present with their labels and colors.
- Gates: build **0 errors / 339 warnings** (baseline); engine tests **464/464**.

**Note:** WPF is manual-only — render-side (`LSBReImportDiffUI.xaml.cs` only). Mechanism: `AssetRowInfo` now carries an `AssetAction` enum {Added, Dropped, Replaced, Unchanged} + a sort rank (Dropped=0 → Added=1 → Replaced=2 → Unchanged=3) and the long reason (tooltip); `BuildAssetPanel` builds header grid [48 | star | 170] with clickable ghost-chrome Name/Action headers plus a row host panel; window-level `_assetSortKey`/`_assetSortAsc` (default Action ascending = Dropped first) drive `CompareAssetRows`, and every re-sort clears + refills the row host in place (no data binding, house style). `ThumbImageFor(name, action)` and `StatusBrush(action)` now key off the enum (same staged-bitmap logic and same colors as before); `AssetStatusFor`'s string statuses are gone.

---

### R56 — Phase A aux-file data model (plan slot "R55 = Phase A/B visibility", Phase A half)

**Numbering note:** the plan's manual cases were numbered assuming round 6 ended at R54; F6 consumed R55, so this case takes the next free number. The full "visibility" check (aux-file rows in the diff window) completes in Phase B — this case verifies only the data-model half: what lands in the project, and that nothing user-visible changes yet.

**Setup:** a real service HTML with sub-panels (or any fixture), default options (sub-panels on, online panel versions on — both are defaults). Plus one single-file project for the regression gate.

**Steps:**
1. **Fresh import records aux BASE text.** Import the service with default options; save and close. Open the project's `.trusty.zip` in Explorer/7-Zip: alongside `xtra/lsbimport.json` and `xtra/lsbimport-base.xenon`, an `xtra/lsbimport-aux/` folder now exists — one entry per aux file this run generated (online mode fetches every resource from the live ResourceMap, so typically several; local/offline mode lands exactly one: `LSBImport-Panels.xenon`). Each entry's content is base64 of UTF-8 — decode any and you get that aux file's exact generated text. Decode `xtra/lsbimport.json` (base64 → JSON): it now carries an `auxFiles` array with one `{name, sha256, lineCount}` entry per file, sorted by name.
   - **No network:** the run still succeeds; no `xtra/lsbimport-aux/*` entries land and `auxFiles` is empty (the Q7 warning + REMOVED-keep-default behavior is Phase C).
2. **Single-file project unchanged (regression gate).** Import with sub-panels off → the zip carries only the two reserved `xtra/lsbimport*` entries (no aux folder, no `auxFiles`). Re-import behaves exactly as before this change: same diff rows, same apply behavior.
3. **Re-import after fresh import: zero visible UI change.** In the new build, re-import the same HTML + options → run succeeds; the diff window shows only main-file elements — no aux-file rows and no grouping chrome yet (Phase B adds file entries, Phase D adds section headers); apply works as today. The UI's engine call does not pass CURRENT-side aux files in this phase, so nothing new is computed either.
4. **Post-merge snapshot carries aux forward.** After applying a re-import merge, save and reopen the zip: `xtra/lsbimport-aux/*` entries are still present (the post-merge snapshot carries the prior aux BASEs — the merge writes only the main target), and their decoded text matches the project's actual panel files (nothing in this phase writes to them; a hand edit in between is exactly what Phase B will classify).
5. **v1-era degradation.** Re-import a project imported with an older app version (snapshot without `xtra/lsbimport-aux/*` entries) → run succeeds, no error — the aux set decodes empty and everything else behaves as today. *(If you don't have an old-version project at hand: open the zip, delete the `xtra/lsbimport-aux/` folder, decode `xtra/lsbimport.json`, remove its `auxFiles` property, re-encode; or just cite the unit test `Decode_OldV1Snapshot_NoAuxEntries_DecodesEmptySet`.)*

**Expect:** aux BASE text rides in the project zip as companion entries (additive — old snapshots decode to an empty set without error); single-file projects behave byte-identically to pre-change; no new UI chrome in this phase.
- Gates: build **0 errors / 339 warnings** (baseline); engine tests **478/478** (+14 vs R55's 464: snapshot-codec aux region, pipeline aux capture + local-panel + zero-aux regression, engine CURRENT-side copy semantics).

**Note:** engine-only — no WPF change. Mechanism: `ImportSnapshot.AuxFiles` (index: name/sha256/lineCount, sorted) + `[JsonIgnore] AuxFileContents`; the codec writes one companion entry per aux file under `xtra/lsbimport-aux/<name>` (base64 UTF-8, same mechanism as the main BASE text), sorted by name; `Encode`'s dictionary is authoritative (null → ""), stale companion keys are removed on write, corrupt entries are skipped not refused (D3/Q2 safe degradation); schema stays FormatVersion 1 — additive, no version bump. `ReImportResult.NewAuxFiles/CurrentAuxFiles/Warnings`; `PipelineRunner` captures `parser.ExtraFileContents` + the Q7 warning when an online fetch lands nothing; `LSBReImportEngine.RunAsync` takes an optional trailing `currentAuxFiles` (copied into the result, null → ""); `WriteImportSnapshot` records aux BASEs on fresh import; `PostMergeSnapshot.Write` carries prior aux entries forward. The engine stays project-blind and UI-free — the UI re-import call does not pass CURRENT-side aux files yet (Phase C wires that from `Project.ExtraSourceFiles`). Hermetic pipeline tests serve the ResourceMap from a local `HttpListener` via an internal URL-override seam in `XenonGenerator`.

---

### R57 — Phase B aux-file rows in the diff report (plan slot "R55 = Phase A/B visibility", Phase B half)

**Numbering note:** continues from R56 (Phase A half of the same plan slot). The plan's next slot ("R56 = Phase B/C conflict") splits across phases: this case is the report-visibility half (Phase B); the apply-writes-only-the-panel-file half lands with Phase C, and the section-header grouping with Phase D.

**Setup:** a project imported with the new build (R56's data model) with sub-panels on — online versions off for the deterministic single-aux-file shape, or on for the multi-file shape. Plus one single-file project (sub-panels off) for the regression gate.

**Steps:**
1. **Aux-file rows appear in the diff window.** Re-import the same HTML + options → the run succeeds; the diff window now lists one row per aux file the import generated, appended after all element rows (flat — no section headers yet, Phase D adds grouping). Sub-panels on / online off: exactly one row, `aux:LSBImport-Panels.xenon`; online on: one row per fetched panel file.
2. **Classification (transitional).** The glue does not pass the project's aux files as CURRENT until Phase C, so the rows' CURRENT side is empty and the classification reads: unchanged generation → USER_EDITED group, default keep-current, reason "user edited panel file"; online drift since the import → CONFLICT group, keep-current; a file this run no longer generates → REMOVED group, default delete. Row detail shows the three-way panes (BASE = the recorded generation, NEW = this run's generation); the whole file is the diff unit (Q1 — no hunk splits inside).
3. **The reported symptom is now visible; apply still main-only.** Hand-edit `LSBImport-Panels.xenon` in the project → re-import → the panel file now has a row in the diff window (before this phase it was invisible at every stage); [Apply selection…] still writes only the main target (aux apply is Phase C) → the hand edit survives byte-identical and the main text merges exactly as today.
4. **Network-down variant (Q7 rail).** Online mode with the network down: the run succeeds and carries the warning "online panel fetch failed — no aux files landed…"; the aux rows show REMOVED with default **keep** (not delete), reason "online panel fetch failed — kept by default; delete if intentional".
5. **Single-file regression gate.** Sub-panels off → the re-import report has no aux rows at all: same element rows, counts and apply behavior as before this phase (byte-identical report shape).

**Expect:** aux files are now first-class rows in the re-import report (one per file, whole-file three-way, appended after the element rows); single-file projects are untouched; no new UI chrome beyond the flat rows.
- Gates: build **0 errors / 339 warnings** (baseline); engine tests **498/498** (+20 vs R56's 478: the differ's aux-file matrix — D3 rows, Q2 no-BASE degradation, Q6/Q7 REMOVED defaults, no-aux regression, ordering, acceptance case).

**Note:** engine-only — no WPF change; the rows are visible because the round-5 UI is entry-agnostic (flat list, classification-grouped sidebar). Mechanism: `ThreeWayChunkDiffer`'s file pass appends one synthetic whole-file entry per aux-file name in the union of BASE (`snapshot.AuxFileContents`) / CURRENT (`result.CurrentAuxFiles`) / NEW (`result.NewAuxFiles`), name-sorted, after the element + USER_OWNED rows (`Id = "aux:<name>"`, type `auxfile`); classification per the D3 matrix with the six reason constants (Q2 no-BASE → USER_EDITED keep + note; Q6 REMOVED delete-default; Q7 keep-default when the run carries the `PipelineRunner.WarningOnlinePanelFetchFailed` warning, matched by prefix); `ElementDiff.FileName` set on every row (main rows = the snapshot's target file, aux rows = their own name) — Phase D's grouping key. `MergeRunner`/apply untouched this phase. Transitional: the re-import glue still does not pass CURRENT-side aux files (Phase C wires that from `Project.ExtraSourceFiles`) — hence step 2's keep-default rows and the empty CURRENT pane. Engine pins updated to carry the aux row (Scenarios A/B/C + the TrustySave round-trip: UNCHANGED row, counts +1; the no-CURRENT test now pins the user-deletion branch USER_EDITED keep-current); the round-trip test persists the aux companion entries exactly like the production wiring (4-arg `WriteToProject`) and asserts the reader pairs them back.

---

### R58 — Phase C apply generalization: whole-file-set apply (plan slot "R56 = Phase B/C conflict", Phase C half)

**Numbering note:** continues from R57 (Phase B half of the same plan slot). This case is the apply-writes-only-the-panel-file half; the section-header grouping lands with Phase D.

**Setup:** a project imported with the new build (R56's data model) with sub-panels on — online versions off for the deterministic single-aux-file shape, or on for the multi-file shape. Plus one single-file project (sub-panels off) for the regression gate.

**Steps:**
1. **The CURRENT side is now wired — classifications are correct.** Re-import the same HTML + options → the glue passes the project's aux files as the CURRENT side, so the aux rows' three-way panes are all populated: unchanged generation → UNCHANGED (no action); panel definitions changed since the import → GENERATED_UPDATED, default adopt; a hand-edited panel file → USER_EDITED, default keep-current. The Phase B transitional "keep-default with empty CURRENT pane" rows are gone — an untouched generated file is now simply UNCHANGED.
2. **Apply writes only the files that changed.** [Apply selection…] with defaults: unchanged aux files stay byte-identical (not rewritten); GENERATED_UPDATED files are replaced in place; REMOVED files (no longer generated this run) are deleted from the project's extra source files; a newly generated file is added as a new entry. The main file is written exactly as before.
3. **Undo restores everything, including deletions.** After a multi-file apply that rewrote and/or deleted aux files: undo → every affected file returns byte-identical — rewritten files revert to their pre-apply text and DELETED aux keys come back with their original content (the backup's full extra-files snapshot is re-applied in place).
4. **Cross-file consistency gate.** A main file that references a named script defined in an aux file (`#callscript{scriptname(…)}`), where this run no longer generates that aux file → the row shows REMOVED, default delete; [Apply selection…] → the compile gate compiles the EXACT post-write state (aux removed) and blocks with Error "Failed to resolved called script" — NO partial write (the main file is not written either), the captured backup stays as the rollback path, and the override path works per R11b.
5. **Idempotence.** Apply a multi-file merge (e.g. adopt a GENERATED_UPDATED panel file); re-import the same HTML + options → zero changed elements, zero changed aux files (everything UNCHANGED); apply is a no-op — nothing written, nothing deleted; the post-merge snapshot's recorded BASEs are stable across runs.
6. **Single-file regression gate.** Sub-panels off → byte-identical behavior to pre-Phase C: same diff rows, same single-target write path (the old single-target contract is preserved — `result.Write` carries the main file's per-file entry), no aux rows, no deletions.

**Expect:** apply operates on the whole project file set — only changed files written, decided deletions applied, undo restores every affected file including deleted ones; a cross-file dangling reference blocks the WHOLE apply at the gate (no partial writes); re-running an identical import is a zero-delta no-op; single-file projects are byte-identical to today.
- Gates: build **0 errors / 339 warnings** (baseline); engine tests **528/528** (+30 vs R57's 498: MergeRunner aux materialization + single-file regression gate, ProjectWriter.WriteBatch region, CompileGate multi-file candidate + cross-file block, PreImportBackup restore-after-deletion, PostMergeSnapshot aux rebaseline/carry-forward/deletion/single-file regression, ReImportApply whole-file-set apply/undo/gate-block/idempotence).

**Note:** engine-only — no WPF change beyond the glue already wired (MainWindow passes `currentAuxFiles` from `Project.ExtraSourceFiles` into `RunAsync`; `ReImportApplyFlow` drives `ApplyAsync`). Mechanism: `MergeRunner` materializes aux entries per decision (`MergedFiles` = the main entry under the snapshot's target file + one entry per applied aux file; `DeletedFiles` = the decided deletions); `ProjectWriter.WriteBatch` writes changed files (REPLACE semantics, skip-if-unchanged preserves the string reference), applies deletions (a main key is ignored — the main file is never deletable) and returns per-file results (`WriteBatch.Files` Ordinal-sorted with `SkippedUnchanged`/`PreviousText`, `WriteBatch.Deleted`, `CreatedNewFile` for new entries) — the single-target `result.Write` is preserved as the batch's main entry; `CompileGate.RunAsync(project, mergedFiles, deletedFiles)` compiles the exact post-write candidate (overrides applied to SourceCode/ExtraSourceFiles, deletions removed) so a cross-file dangling reference blocks the whole apply (R9); `PostMergeSnapshot.Write` rebaselines aux BASEs — carry-forward prior entries → overlay applied texts (fresh index entry + companion text) → remove deleted ones (USER_OWNED files are never recorded as BASE — recording would flip them to REMOVED/delete-by-default on the next run, contradicting D3 "never touched"); `ReImportApply.ApplyAsync` drives merge → backup → asset apply → multi-file gate → batch write → snapshot, with the old single-target path delegating.

---

### R59 — Multi-file UI polish: aux-row file identification · source-order file separators · per-stretch ±10 context controls

**Supersedes (context bar only):** R53's global stepper — the `±N` value label and `[−10]` / `[+10 lines]` buttons are gone; fine-grained stepping moved onto each collapse bar. Only **[Reset]** and **[Whole file]** remain in the viewer toolbar, and R53's split-invalidation semantics (context change clears manual splits, span-keyed picks survive) are unchanged.

**Setup:** a project imported with sub-panels on — online versions off for the deterministic single-aux-file shape (`LSBImport-Panels.xenon`), or on for the multi-file shape (e.g. `anthempanel.xenon`). Re-import the same HTML + options so at least one aux row exists, ideally one whose file is long enough to produce a large hidden stretch (a panel file with ~1,000+ lines). Plus one single-file project (sub-panels off) for the regression gate.

**(a) Aux rows are identified by their FILE NAME:**
1. **Sidebar card:** an aux row's title is the file name itself (e.g. `anthempanel.xenon`) — not "auxfile" and not the first line of its content. Element rows keep the usual first-line caption.
2. **Detail header:** the same file name appears bold at the top of the detail zone for aux entries (previously it fell back to the chunk type/id).
3. **Viewer separators:** an aux entry's 3-way viewer reads **`FILE BEGINS — <file name>`** … **`FILE ENDS`** (not "ELEMENT BEGINS — AUX:<name>").

**(b) The 3-way context of an aux row is its own file only (bug fix):**
1. Select an aux row → the three panes show ONLY that file's BASE/CURRENT/NEW lines between the `file begins` / `file ends` separators, with **no surrounding "file context" lines at all**. Before the fix, the viewer sliced the MAIN target file's text around the aux entry (the stored line-range hint matched against the main file), so the 3-way area displayed main-file content (`/// @lsb-import` markers, `#scripted`, …) that had nothing to do with the panel file.
2. The merge pane is unchanged and now agrees with the viewer: both show the same whole-file three-way lines (the user-reported "merge pane looks correct, 3-way shows the wrong file" asymmetry is gone).

**(c) Source-order file separators:**
1. In **Source order** mode, a slim uppercase file-name bar appears wherever the visible rows cross from one source file to another — the main target's elements first, then each aux file in report order (e.g. `…main service rows…` → `LSBIMPORT-PANELS.XENON` bar → its row(s)).
2. The FIRST file earns no header: a single-file project looks exactly as before this change (no bars anywhere).
3. Grouped mode is unchanged (no file bars there); the separators are non-selectable like group headers — keyboard navigation skips them, selection never lands on one, and chip filters still narrow the rows across them.

**(d) Per-stretch ±10 collapse controls + simplified global bar:**
1. The viewer toolbar's context area is now just **`[Reset] [Whole file]`** (F5 flat buttons). The `±N` label, `[−10]` and `[+10 lines]` are gone; the default window stays ±3 (`LineDiff.DefaultContext`).
2. Each collapse bar reads **`[+10] ··· N hidden lines — click to reveal all`** (and gains a second button once something is revealed): **[+10]** reveals up to ten more lines of THAT stretch (the next ten of the remaining run); **[−10]** hides the last ten revealed lines; clicking anywhere else on the bar still opens / closes the whole run at once. The `[−10]` button appears only while that stretch has a revealed prefix.
3. Stepping through a large gap (e.g. 1,311 hidden lines): each `[+10]` click adds exactly ten rows and re-renders in place; the bar's count drops by ten each time (`1,301 hidden lines`, …). When the run is fully open, a slim **`[−10] ··· showing N lines — click to collapse`** bar stands in its place — stepping back down works per-stretch.
4. Per-stretch reveal state persists across element switches (like R54's decisions) and survives split reset/invalidation; it is NOT dirty state — it never affects what [Apply selection…] materializes, and the decision-bar ↺ Reset restores it along with everything else (parity with the old expand-set behavior).
5. **[Reset]:** collapses every hidden stretch of the current element AND restores the ±3 window; disabled while already at the default window with nothing revealed. **[Whole file]:** shows every line at once (no collapse bars anywhere); [Reset] then returns to the default view. Split invalidation is unchanged: any context change clears that element's manual splits, span-keyed picks survive, and the window-level value persists across element switches.

**Expect:** aux rows are identified by file name everywhere (sidebar · detail header · viewer separators) and their 3-way context contains only their own file's lines; source order distinguishes files with slim separator bars while single-file projects look unchanged; fine-grained context stepping lives on each collapse bar in exact ±10 increments, and the global bar is just Reset / Whole file.
- Gates: build **0 errors / 339 warnings** (baseline); engine tests **528/528** (no engine change this round — every fix here is render-side).

**Note:** WPF-only (`LSBReImportDiffUI.ThreeWay.cs` + `LSBReImportDiffUI.xaml.cs`). Mechanism:
- **(b) context bug:** `LocateFileContext` now returns early for `auxfile` chunks — the whole file IS the diff unit (D2/Q1), so there is no surrounding context to slice. Before, the stored-hint fallback (`LineStart=1..N`) matched against `WholeTextFor(side)`, which always returns the MAIN target's text, rendering main-file lines as "context" around the aux element.
- **(a) naming:** new `RowTitle(entry)` — aux rows use `entry.FileName` (already set on every row by the differ), element rows keep `DeriveCaption`; used by both the sidebar card and the detail header. The viewer's separator labels switch to "file begins/ends" for aux entries, showing the file name instead of the `aux:<name>` id.
- **(c) separators:** `RefreshList`'s source-order path tracks the last visible row's `FileName` and inserts a non-selectable `MakeFileHeader(file)` bar (a null slot in `_visibleEntries`, exactly like group headers) whenever it changes; no header for the first file, so single-file projects are visually untouched.
- **(d) per-stretch ±10:** `ElementUiState.OpenStretches` (HashSet of fully-open keys) is replaced by `StretchRevealed` — a Dictionary stretch-key → revealed line count, read through `RevealedFor(key, total)` which clamps stale values to the run's current length. `RenderItems` renders each hidden run's revealed prefix plus its collapse bar for the rest (above / gaps / tail / below). `AppendCollapseRow(host, entry, s, key, hidden, total)` builds `[+10] [−10?] ··· N hidden lines — click to reveal all`, or when fully open `[−10] ··· showing N lines — click to collapse`; button clicks and bar-text clicks funnel through `SetStretchRevealed(s, key, value)`, which stores the count (removing zero entries) and re-renders in place. The global bar is rebuilt as `[Reset]` (`ResetContext`: clears the current element's reveals + `SetContext(LineDiff.DefaultContext)`) / `[Whole file]` (`SetContext(AllContextLines)`); `MakeContextControls` no longer builds the value label or the ±10 pair.

---

### R60 — Three-way viewer: wheeling over data rows scrolls vertically (bug fix)

**Setup:** a project imported with sub-panels on; re-import the same HTML + options so at least one entry has enough lines for the shared vertical scrollbar to appear (a long aux panel file, or an element with many changed lines). Plus one short entry whose content fits in the viewport.

1. **Wheeling over data rows now scrolls vertically.** Cursor on any line inside the BASE / CURRENT / NEW panes and wheel: the whole three-way view moves up/down by one step per notch — previously it did nothing (the event was swallowed by the per-pane horizontal viewers before it could reach the shared vertical viewer).
2. **Step size matches chrome exactly:** each notch is 48px — identical to wheeling over hunk headers / separators, which always worked; with the fix in place, wheeling over a header still scrolls exactly once (no double scroll).
3. **Both directions round-trip:** N notches down then N up returns to the exact original position.
4. **Per-pane horizontal scrolling is unchanged:** each pane's own horizontal scrollbar still appears when a line overflows and drag/click works as before; wheeling never scrolls horizontally (it never did — WPF has no Shift+wheel mapping).
5. **No-op when content fits:** for an entry whose lines fit in the viewport (no vertical scrollbar), wheeling does nothing — same as before.

**Expect:** wheeling anywhere in the three-way viewer — data rows or chrome — scrolls vertically by one framework step per notch, and horizontal scrolling is untouched.
- Gates: build **0 errors / 339 warnings** (baseline); engine tests **528/528** (no engine change this round — render-side only).

**Note:** WPF-only (`LSBReImportDiffUI.ThreeWay.cs`). Mechanism: the shared vertical ScrollViewer in `MakeThreeWayViewer` now handles `PreviewMouseWheel` — when `e.Delta != 0` and `sv.ComputedVerticalScrollBarVisibility == Visibility.Visible`, it calls `sv.ScrollToVerticalOffset(sv.VerticalOffset ± 48)` (mirroring `ScrollContentPresenter.MouseWheelUp/Down`'s fixed 48px-per-event step, decompiled from PresentationFramework 9.0.23) and marks the event Handled so the per-pane horizontal viewers' bubbling `OnMouseWheel` can no longer swallow it. Preview tunnels root→target, so this fires before any inner viewer sees the event; delta == 0 (trackpad pan) is left to bubble — unchanged from baseline.

---

### R61 — Merge pane: single-line row height matching the diff pane + multi-line editing restored (D12)

**Setup:** a project imported with sub-panels on; re-import so at least one row is CONFLICT or GENERATED_UPDATED (the decidable classes whose merge lines are editable), ideally including an aux whole-file entry (e.g. `name=(load-master-panel)` — where the spacing bug was reported) plus one element entry to compare against its diff pane side by side.

**(a) Spacing matches the diff pane:**
1. Merge-pane rows are single-line height — no large uniform vertical gaps between lines (the reported symptom on aux whole-file entries). The phantom gap came from rendering each row's stored terminator as a trailing newline, which added an empty line to every row; display now strips only the final terminator, so every row is exactly one visual line tall.
2. Typography matches the three-way diff pane: Consolas 11 in both editable and read-only rows (was 12), with cell margins / padding tightened to the diff pane's rhythm — side by side, merge-pane rows are the same height as diff-pane rows.

**(b) Multi-line editing works:**
1. Click an editable row (CONFLICT / GENERATED_UPDATED entry): it is a live TextBox; pressing Enter inserts a newline WITHIN that edit — the box grows and later lines shift down instead of committing or escaping the edit.
2. Every keystroke commits into state: the row restyles in place to gold ✎ (no rebuild), so the caret stays where you left it and every other line keeps its styling and text; the decision label + merge-pane badge update live.
3. Round-trip is byte-exact: on commit, user newlines are normalized to the original line's terminator and appended after EVERY visual line — a plain single-line edit still ends up terminated in storage (empty input keeps a blank line). Stored / provenance text keeps terminators per D10.
4. Right-click menu: **Revert this line** clears the row's edit and re-renders so it re-derives from its pick/default (disabled when the row carries no edit); **Copy line text** copies the box's current text.
5. Read-only rows (non-decidable classes) render as TextBlocks — same single-line height, not editable (D8).

**Expect:** merge-pane rows are one visual line tall and match the diff pane's rhythm; multi-line edits work within a row with caret-preserving in-place restyle, revert/copy menu, and byte-exact round-trip.
- Gates: build **0 errors / 339 warnings** (baseline); engine tests **528/528** (no engine change this round — render-side only).

**Note:** WPF-only (`LSBReImportDiffUI.MergePane.cs`). Mechanism: new `DisplayLineText` strips only the final terminator for display (stored text keeps terminators per D10); both the TextBox and TextBlock paths use it. FontSize 12→11 Consolas to match ThreeWay's MakeCell; cell Margin(0,1)→(0,0.5), TextBox Padding(2,1,8,1)→(2,0,8,0), TextBlock Margin likewise. `CommitMergeLineEdit` now appends the terminator after every visual line unconditionally (previously only when the box text already ended with one — which it never did once display strips terminators, so single-line edits lost their terminator in storage); the gold ✎ restyle stays a no-rebuild in-place patch, preserving the caret.

---

### R62 — Re-import sees unsaved source edits (sync + save prologue; bug fix)

**Setup:** a project imported from an LSB service (snapshot stored). Open `main.xenon` in the source tabs, and one aux file in a tab for the multi-file shape. Plus one run with no open tabs / nothing edited as the regression gate.

1. **Unsaved edits are now visible to re-import.** Make an identifiable edit in an open source tab (do NOT render or save) → start Re-Import LSB Service… and pick the same HTML: the CURRENT pane shows the edit — before the fix it showed pre-edit text and the edit was absent from the diff entirely.
2. **Apply preserves them.** Apply defaults/selection → the merged file contains the edit where applicable, and the refreshed editor tab still shows it (nothing clobbered by `RefreshAllTextViews`).
3. **Undo round-trips them.** Undo the re-import → restores the pre-merge state INCLUDING the edit (the pre-merge backup is now captured from the synced project).
4. **Cancel is clean.** Cancel at the diff window → project byte-identical; the edit remains in both buffer and `_proj`; status bar returns to Ready.
5. **Pre-run save feedback.** In non-aggressive autosave mode, a "Saving current state…" sub-label shows while the full autosave runs before the engine starts; in default aggressive mode it flashes briefly (background autosave) — either way the engine's phase labels ("Re-import: Parsing…") take over immediately after.
6. **No unsaved edits → unchanged.** With no open tabs / nothing edited, the prologue is a no-op and the run proceeds exactly as before.

**Expect:** re-import always diffs against what the operator actually has in their editor — no render-first workaround needed; apply/undo/cancel all preserve unsaved edits.
- Gates: build **0 errors / 339 warnings** (baseline); engine tests **528/528** (no engine change this round — render-side only).

**Note:** WPF-only (`MainWindow.xaml.cs`). Mechanism: `ClickReImportLSBService` now runs the RenderSlides:321–331 prologue after the file picker and before any CURRENT-side read — `_editorTabManager.UpdateProjectSourceFromEditors()` (buffers → `_proj`; SourceEditorTabManager.cs:178) + `TryAutoSave()` (+ awaited `TryFullAutoSave()` in non-aggressive mode), with a "Saving current state…" sub-label around the save. Re-import reads `_proj.SourceCode` / `ExtraSourceFiles` as CURRENT (`ResolveTargetText`, the `currentAuxFiles` loop), so without this the diff was computed against pre-edit text and an apply silently dropped unsaved edits (ProjectWriter writes in-memory + `RefreshAllTextViews` clobbered the buffers; the pre-merge backup captured the same stale state). Known limitation (documented): edits typed DURING review — the diff window is non-modal — are still not in the report; follow-up candidates in reimport-unsaved-edits.plan.md.

---

### R63 — Clean import: no marker lines anywhere; output identical to legacy unmarked (v2 emission)

**Setup:** a fresh project directory and an LSB service HTML previously imported under v1 with provenance markers off (so the known-good unmarked output exists for comparison), or any bundled fixture.

1. **No markers in the target.** Import the service → open the generated `main.xenon` and every aux file, search for `@lsb-import`: zero hits — v2 emission is always clean; there is no provenance option to turn it on (the old `EmitProvenance` setting is gone).
2. **Compiles identically.** Build/render the project: identical result to the legacy unmarked output of the same service + options (G1: pipeline output is byte-identical to the `-legacy.xenon` goldens).
3. **Snapshot stored as v2.** Open the project's `.trusty.zip` in an archive tool: `xtra/lsbimport.json` carries `"formatVersion": 2`, a `$schema` of `lsbimport/2`, and a `trackedUnits[]` index (one unit per element, region, and aux file); no marker text anywhere in the zip either.

**Expect:** import output is indistinguishable from today's clean output — markers exist only as an internal index inside the snapshot, never in generated code; single-file projects show identical diff chrome to before.
- Gates: build **0 errors / 339 warnings**; engine tests **576/576** (+48 vs R62's 528 — element-tracking-v2 Phases A–D).

**Note:** WPF + engine (emission side, Phase A): the generator always emits clean chunks; `PipelineRunner` builds NewElements/BaseElements from the chunk list + index and a concatenation consistency check replaces the marker gate. Engine half unit-tested: G1 golden byte-exactness (`IdempotenceG6Tests`) + schema v2 codec round-trip / integrity tests.

### R64 — Edit tracking: USER_EDITED with span tinted at its shifted position (v2 re-anchor)

**Setup:** a project imported from an LSB service (snapshot stored); `main.xenon` open in the source tab.

1. **Shift positions first.** Insert a few free lines near the top of the file (above the element you'll edit), so every element's line numbers move away from their snapshot positions; save.
2. **Edit one element by hand.** Change one line inside one hymn element's body; save.
3. **Re-import shows it USER_EDITED at its new position.** Start Re-Import LSB Service… with the same HTML: the entry is classified USER_EDITED and in the three-way viewer the tinted span sits at the element's CURRENT position — the line numbers match your editor, not the old snapshot positions (the span now comes from the report's per-side ranges; no marker text scanning).
4. **Keep-current preserves the edit byte-exact.** Apply keep-current for that entry → the merged file contains your edited line exactly and nothing else in the element changed (diff against pre-merge: only your intended lines); undo restores the pre-merge state.

**Expect:** edits are tracked across position shifts; the tinted span is exact on every side; keep-current never rewrites user bytes.
- Gates: build **0 errors / 339 warnings**; engine tests **576/576**.

**Note:** WPF + engine (`LSBReImportDiffUI.ThreeWay.cs` `LocateFileContext` now reads the report's per-side ranges — `entry.BaseStartLine/BaseEndLine`, `CurrentStartLine/CurrentEndLine`, `NewStartLine/NewEndLine`; 0/0 = absent side; the old `XenonMarkerParser.TryFindSpan` + stored-hint fallback is retired). Engine half unit-tested: `ElementTrackerTests` edit scenarios (regions at shifted positions) + `ThreeWayChunkDifferTests` USER_EDITED rows.

### R65 — Move tracking: no false REMOVED+ADDED pair, "moved" badge, structure follows NEW order (v2 relocation fallback)

**Setup:** a project imported from an LSB service with at least three elements in `main.xenon`.

1. **Move an element.** Cut one element's whole block and paste it later in the file (e.g., last); while you're there, change one line inside it; save.
2. **Re-import pairs it — no false pair.** Start Re-Import with the same HTML: exactly ONE entry for that element (no REMOVED + ADDED pair), classified by its text (USER_EDITED here), carrying the "moved in your project" badge — on the sidebar row's meta line and as a Details-tab chip explaining the relocation guess.
3. **Keep-current keeps the edit; structure follows NEW.** Apply keep-current → the merged file contains your edited line byte-exact, and the element's POSITION follows the new service order (its generated slot), not where you pasted it — bodies follow decisions, placement follows report order. Leaving it in Auto state gives the same result: §D8 never auto-adopts on a relocation guess alone (the default is forced to KeepCurrent).
4. **Unmoved neighbors are clean.** The other elements show no badge and classify as usual.

**Expect:** cut-and-paste moves are recognized by the relocation fallback; worst case degrades to today's REMOVED+ADDED pair the user re-associates — never data loss.
- Gates: build **0 errors / 339 warnings**; engine tests **576/576**.

**Note:** WPF + engine (`ElementTracker.Reanchor` relocation fallback — strict 0.9 Dice threshold + proximity tie-break; the badge is the additive `ElementDiff.Relocated` flag set in `ThreeWayChunkDiffer.MakePairEntry`/`MakeRemovedEntry`; §D8 rail forces KeepCurrent for a relocated unit whose default would adopt-new or delete). Engine half unit-tested: `ElementTrackerTests.PureMove_Relocated_OthersExact` + the new `ThreeWayChunkDifferTests.Relocated_*` rows.

### R66 — User-owned text survives an adopt-new merge verbatim (v2 user-owned runs)

**Setup:** a project imported from an LSB service; two adjacent elements in `main.xenon`.

1. **Insert free lines between two elements.** Type a few lines of your own text directly between element A's last line and element B's first line (not inside either body); save.
2. **Re-import shows a USER_OWNED entry.** Start Re-Import with the same HTML: your lines appear as their OWN row (USER_OWNED), attributed to neither neighbor; the neighbors classify normally.
3. **Adopt NEW for both neighbors, apply.** Set A and B to adopt-new (the service changed them — or force the pick) and apply → the merged file contains BOTH adopted bodies AND your free lines verbatim at their position between them (spliced by the slot algorithm anchored on current-side ranges).

**Expect:** user text typed between elements is never swallowed, reordered away, or re-wrapped — it survives an all-adopt merge byte-exact.
- Gates: build **0 errors / 339 warnings**; engine tests **576/576**.

**Note:** WPF + engine (`ElementTracker.Reanchor` emits unmapped current lines as user-owned runs; `MergeRunner` splices them via the slot algorithm — after the nearest preceding surviving unit, else before the nearest following one, else append with a "could not be placed" warning). Engine half unit-tested: `MergeRunnerTests` user-owned-splicing rows + `ElementTrackerTests` insertion scenarios.

### R67 — Aux-file edits far apart → one whole-file entry, separate hunks (unified tracking)

**Setup:** a project imported from an LSB service that generates at least one aux file (`LSBImport-Panels.xenon`); open it in the source tab.

1. **Edit two distant sections.** Change one line near the top of the panel file and insert a block near the bottom (far apart, so they are separate hunks under any diff); save.
2. **One whole-file entry with separate hunks.** Start Re-Import: exactly ONE aux row for that file (the whole file is the diff unit), whose changes render as two separate hunk regions in the three-way viewer / merge pane — not one fused change and not per-section rows.
3. **Per-hunk picks work over the panel file.** In the merge pane, adopt NEW for one hunk and keep CURRENT for the other → apply: the merged panel file contains exactly that mix (R55 behavior, now produced by unified tracking instead of marker parsing).

**Expect:** aux files behave as whole-file diff units with git-style hunks; per-hunk decisions compose correctly.
- Gates: build **0 errors / 339 warnings**; engine tests **576/576**.

**Note:** WPF + engine (auxfile units in `TrackedUnits[]` — Phase A; the differ's file pass classifies whole-file texts and computes hunks over them). Engine half unit-tested: `ThreeWayChunkDifferTests` aux-file rows (whole-file classification matrix, separate hunks) + `MergeRunnerTests` aux apply.

### R68 — Idempotence: second run shows zero changed units, zero user-owned deltas (G6 via v2)

**Setup:** a project imported from an LSB service with no local edits since the last apply (or straight after a fresh import).

1. **Apply all defaults.** Re-import + Apply defaults → merged output equals the current file byte-for-byte (nothing to change).
2. **Second run is empty.** Start Re-Import again: every entry UNCHANGED, zero USER_OWNED rows — summary bar reads "N elements: N unchanged"; no changed units, no user-owned deltas.
3. **Output stable.** Apply defaults on the second run → project byte-identical (G6 idempotence through the v2 path).

**Expect:** re-import is a fixed point on an unedited project — running it twice changes nothing.
- Gates: build **0 errors / 339 warnings**; engine tests **576/576**.

**Note:** WPF + engine (v2 merge of all-defaults over an unchanged project = identity). Engine half unit-tested: `IdempotenceG6Tests` v2-path identity over all three fixtures + `ReImportApplyTests` run-2 idempotence pin (all UNCHANGED / zero USER_OWNED).

### R69 — Degradation rails: sabotaged element keeps user content; corrupt snapshot blocks re-import (§D8)

**Setup:** a project imported from an LSB service (snapshot stored); keep a copy of the project file for the zip-corruption half.

1. **Sabotage an element.** Replace one whole element's body with unrelated text (paste a paragraph of prose in its place); save. The unit no longer maps and relocation fails → absent.
2. **Same HTML → USER_EDITED row, user content preserved.** Re-import from the same service: the entry is classified USER_EDITED (the deleted-chunk rule for T==B); apply defaults → your replacement text survives verbatim as its own USER_OWNED entry, and the element itself is restored from the snapshot's BASE — nothing auto-adopted over unrecognizable content.
3. **Changed HTML → CONFLICT row.** Save a copy of the service HTML with one line changed inside that same element; re-import from it → the entry is CONFLICT (both sides differ from base); keep-defaults still preserves your replacement text verbatim — never auto-adopted, never auto-deleted over unrecognizable content.
4. **Corrupt the snapshot zip.** In a copy of the project, open `<project>.trusty.zip` with an archive tool and flip one hex character inside any `sha256` field of the `xtra/lsbimport.json` entry (or truncate it); save. Start Re-Import on that project → blocked before the diff window with a clear "Import snapshot integrity check failed … the snapshot is corrupt; re-import is unavailable until the service is imported again" message; the project is untouched and re-import stays disabled (§10.5) until a fresh import stores a new snapshot.

**Expect:** every §D8 failure mode degrades to a safe, user-visible outcome — never guessed, never data loss: unrecognizable content is never auto-adopted or auto-deleted over, and a corrupt index blocks the run with a clear message instead of guessing.
- Gates: build **0 errors / 339 warnings**; engine tests **576/576**.

**Note:** WPF + engine (read-time integrity check in `ImportSnapshotCodec` — sha256/range/order/companion checks; the guard form surfaces the message via `TryReadFromProject` → §10.5 block in `MainWindow.ClickReImportLSBService`). Engine half unit-tested: schema v2 integrity tests + `ElementTrackerTests.DegradedMapping_AllUnitsTrackingDegraded_NoOwnedRuns` (cap degradation) — the absent-unit rows are pinned by the differ's deleted-chunk matrix tests (`UserEdited_WhenUserDeletedChunkAndTheirsEqualsBase`, `Conflict_WhenUserDeletedChunkAndTheirsDiffers`).

### R70 — Image normalization: consistent hymn-image widths + stored audit report (fix-import-image-sizes)

> Needs a **real LSB service save with multi-line image hymns** (the bundled fixtures are text-only). Verifies the shared import/re-import normalization pathway: local-first loading, largest-variant web fallback, downscale-only normalization to each element's consistent width, non-blocking issue surfacing, and the audit report stored on the project.

**Steps:**
1. **Import.** `Import → Import from LSB Service` → a real service HTML with multi-line image hymns (ideally whose `<img>` tags carry matching `width` attributes).
   - If any line could not be reconciled to its element's target width, a warning dialog appears: title **`Import LSB Service — Image Normalization Issues`**, body starting `Image normalization finished with N issue(s).` and pointing at the stored audit. The import completes regardless (never blocked).
2. **Verify the assets.** In the asset panel / rendered slides, every image line of each hymn now shares one consistent width (downscale only — no upscaled lines); undersized lines were re-fetched from their largest web variant and downscaled.
3. **Open the report.** `Debug → View Import Normalization Report` → the user's default text editor opens `%TEMP%\lsbimport-normalization-report.txt` showing: the header (`LSB Import — Image Normalization Report`, UTC timestamp, source HTML name), per-element sections (target width + reason — nominal consensus / most common loaded width / largest available), one line per asset (provenance `local:<path>` or `web:<url>`, original → final size, action: kept / downscaled / re-downloaded… / DEGRADED…), and either the issues list (`Issues (the import/re-import proceeded anyway):`) or `Issues: none`.
4. **Save + reopen.** `File → Save` (Trusty save) → close the app → reopen the project → `Debug → View Import Normalization Report` again — the same report comes back (it is stored on the project as a file inside the `.trusty.zip`).
5. **Re-import.** `Import → Re-Import LSB Service…` → the same HTML → if this run has issues, the warning dialog appears **before** the diff window; complete the apply (`Apply defaults…` → Yes → Yes) → the report now reflects this run's audit (verify via the Debug menu).
6. **Old project (optional).** Open a project saved by an older build (no stored report): `Debug → View Import Normalization Report` shows the informational dialog `No normalization report is stored on this project yet.` — no crash.

**Expect:**
- Every element's image lines share one consistent width; undersized lines were re-sourced from their largest web variant and downscaled (never upscaled); irreconcilable lines keep their original bitmap, appear in the issues list, and never block import/re-import.
- The report is stored on the project (`xtra/lsbimport-normalization-report.txt` inside the `.trusty.zip`) and viewable from the Debug menu in the user's preferred text editor — right after an import, after a Trusty save + reopen, and refreshed by each successful re-import apply.
- Gates: build **0 errors / 339 warnings**; engine tests **554/554** (the pre-existing 545 plus the nine new `ImageNormalizationTests`).

**Fallback (authoritative coverage):** `LutheRunTests.ImageNormalizationTests` — nominal-consensus target, mode-of-actuals target, no-consensus re-download via a local HttpListener serving the largest variant, degrade-without-web, single-line no-op, screen-first sourceurl chain through the shared pathway, largest-variant loader fallback, disposed-bitmap never-throws + rescale guards (downscale only), and the report `ToText` audit.

---

### R71 — Image normalization v2: single-resample render + nominal-width metadata (fix-import-image-sizes-v2)

> Supersedes R70 for projects imported with this build: the import **no longer rescales** assets — high-res bytes are kept on disk, each line's nominal width rides in `xtra/lsbimport-image-normalization.json`, and the renderer does exactly one resample per line at render time. R70 still applies to v1-era projects (the report menu item is unchanged).

**Setup:** the user's actual failing service file — `D:\Main\tmp\lsb reimport demo\CHROME_Second Sunday in Advent - CK _ Lutheran Service Builder.html` (the v1 repro: multi-line image hymns whose lines were rescaled inconsistently under v1). For step 3, a project imported by an older build (v1-era snapshot) if one is at hand.

**Steps:**
1. **Regular import (online).** `Import → Import from LSB Service` → the user's file. Hymn #343 "Prepare the Royal Highway": every stanza slide shows **uniform line sizes** (the v1 symptom stays fixed). Open any delivered asset PNG in an image viewer: it is the **largest available variant** (web print when reachable and larger than local; local otherwise) — the import no longer rescales, so on-disk bytes are original quality. Rendered slides are crisp (single resample from original quality at render time). Verse structure intact or improved per D8 — spot-check at least one hymn whose music lines were ~50px tall under v1: they should now get proper verse structure via the relative-height classifier; sources that set `minMusicHeight`/`maxWordHeight` keep legacy behavior exactly.
2. **Offline check.** Disable the network and import again: the import still succeeds — local copies used for every line. Time it: after K=3 consecutive failed download attempts the short-circuit kicks in (D2) and remaining lines use local immediately; rendering still normalizes relative sizes (metadata-driven) with zero successful web traffic.
3. **Re-import of a v1-era project.** Open a project imported by an older build → `Import → Re-Import LSB Service…` → the same HTML: the asset-delta panel shows the affected assets as **Replaced** (staged high-res bytes vs. v1's downscaled files); after apply, slides render uniform and the project now carries `xtra/lsbimport-image-normalization.json` — verify via an archive tool on the `.trusty.zip`.
4. **Report + menu.** `Debug → View Import Normalization Report` opens the v2 audit: per-asset provenance (`local:<path>` / `web:<url>` / `local+web: kept larger — local A×B vs web C×D → winner`) and "kept high-res … nominal width recorded" where applicable; the issues dialog wording is unchanged for lines that genuinely couldn't be re-sourced (the import/re-import proceeds anyway).

**Expect:**
- Every element's image lines share one consistent display width at render time — computed from stored nominal widths, not from on-disk bytes; degraded lines (smaller than nominal) are never upscaled and center in their slot.
- On-disk assets hold the largest available variant (never rescaled by the import); a second re-import of the same HTML stages byte-identical high-res bytes (G6 idempotence improves — no resampling nondeterminism).
- The metadata JSON rides on the project (`xtra/lsbimport-image-normalization.json` inside the `.trusty.zip`) and is read at compile time; a missing/corrupt entry degrades to today's behavior (legacy render path) without blocking.
- Gates: build **0 errors / 339 warnings** (baseline); LutheRunTests **560/560**; `SlideCreaterTests` **38/38** (+20 new: fifteen `StitchedLineClassifierTests` — relative-height classifier, v1 absolute-threshold pin, Compile-time selection precedence; five `StitchedImageRendererNormalizationTests` — single-resample normalized blocks, legacy-path byte-identity, degraded-line centering, identity-resize pixel-exactness, missing-asset skip).

**Fallback (authoritative coverage):** `LutheRunTests.ImageNormalizationTests` (rewritten for the v2 contract — procurement D1/D2 + metadata JSON persistence) · `SlideCreaterTests.StitchedLineClassifierTests` 15/15 (classifier semantics + selection precedence through Compile) · `SlideCreaterTests.StitchedImageRendererNormalizationTests` 5/5 (single-resample render path).

---

## 4. Deferred items visible in this matrix (for the log, not failures)

- **W5.1 options-delta review panel (plan §10.3, row :482):** still deferred — see R7's v1-rule note. The W5.1 *progress* fragment (status-bar phase labels) **is** in this build (R17).
- **Conflict hand-merge:** now **shipped** (W5.3) — per-hunk checkboxes, Adopt all / Keep all, and the hand-merge editor live behind the CONFLICT rows (R15). The default for CONFLICT remains **keep-current** (the project's text wins) when you click `Apply defaults…` or leave the row in its `Auto` state. The bundled fixtures are conflict-free, so the happy paths still assert `conflicts = 0`; R15 exercises the path with hand-crafted HTML.
- **W5.3 / W5.4:** both shipped in this build (per-element decisions, 3-pane diff, hunk UI, asset panel with thumbnails, source-HTML preview) — R14/R15/R16 are their gate rows.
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
| R11b gate blocked → override (Yes) | | | |
| R11c pilot preset-Errors exempt | | | |
| R12 asset add/replace | | | |
| R13 plain-import regression | | | |
| R14 W5.3 decisions + Apply selection | | | |
| R15 W5.3 conflict + per-hunk (best-effort) | | | |
| R16 W5.4 asset panel + source preview | | | |
| R17 W5.1 status-bar progress | | | |
| R18 item-1 layout (splitter / compact rows / panes fill) | | | |
| R19 item-2a context combo (3/10/50/All + reset-on-change) | | | |
| R20 item-4 rendered source preview (CSS shell + raw debug) | | | |
| R21 item-2b line coloring + BASE/CURRENT/NEW reference selector | | | |
| R22 item-5 default-action bubble on sidebar rows | | | |
| R23 item-3 hover preview on asset thumbnails | | | |
| R24 ui-improvement R2-1: splitter visible + both panes | | | |
| R25 ui-improvement R2-6: merge defaults (unedited→REMOVE, user-edited→CONFLICT) | | | |
| R26 ui-improvement R2-5: rendered HTML main display + raw-debug button | | | |
| R27 ui-improvement R2-4: scrollable panes + context ±10 | | | |
| R28 ui-improvement R2-2: intra-line character highlighting | | | |
| R29 ui-improvement R2-3: magnifier cursor + click-to-open asset preview | | | |
| R30 ui-improvement R2-5 (rework): previews populated by default | | | |
| R31 ui-improvement R2-4 (rework): whole-file view + cross-pane scroll sync | | | |
| R32 ui-improvement R2-2 (rework): strong KDiff3-like palette + direction-aware reference-keyed coloring | | | |
| R33 fix-ui R3-3: in-app preview tracks selection (P0) | | | |
| R34 fix-ui R3-2: preview column order BASE \| NEW | | | |
| R35 fix-ui R3-4: preview images render from the import's on-disk assets | FAIL | 2026-11-18 | real service: images broken — &lt;picture&gt;/srcset and %20-encoded folder names unresolved (diagnosis in fix-preview-images.plan.md); fixed by R4-1, re-verified in R38 (R35's shape — plain unencoded src= — was the only shape the old code handled) |
| R36 fix-ui R3-5: diff-color picker (Added / Modified / Removed) | | | |
| R37 fix-ui R3-1: context stepping past element bounds (Element \| Whole file toggle removed) | | | |
| R38 fix-preview-images R4-1: preview images from &lt;picture&gt;/srcset and %20-encoded sidecars | | | |
| R39 fix-preview-images R4-2: sidecar-CSS url(…) refs (backgrounds/fonts) render in the preview | | | |
| R40 round 6: BASE \| NEW previews show the full source markup for every element (real service pair) | | | engine half unit-tested: 3/3 `ReImportDiffPreviewTests` on the `reimport-demo` pair (419/419 suite) |
| R41 round 7: multi-source titlepage (CopyTitle) shows ALL source blocks in the NEW preview | | | engine half unit-tested: `Bridge_MultiSourceElement_FullMarkupCarriesAllSources` + `Run_DemoPair_Titlepage_NewMarkup_CarriesAllThreeSources` (422/422 suite); render-side fix in `FullNewHtml` (WPF, manual) |
| R42 Proposal A: diff-first rework (grouped sidebar · decision bar · chips · tabs · preview) | | | WPF-only (render + interaction); gates: build 0/339, tests 422/422 |
| R43 S1 enhancement: sidebar sort-mode toggle (Grouped ↔ Source order) | | | WPF-only; gates: build 0/339, tests 422/422 |
| R44 W5.3 Round-4 Style B: 3-pane row-triple viewer + split + cards | | | WPF-only (render + interaction); engine half unit-tested (`ThreeWayLineDiffTests` 34/34, `ThreeWayChunkDifferTests`); gates: build 0/339, tests 464/464 |
| R45 Round 5 Phase A: decision state model + merge-product composition | | | WPF manual (window opens; bulk actions apply byte-exact); composition half unit-tested (`MergeProductComposerTests` 18/18 in the new `SlideCreaterTests` project); gates: build 0/339, engine tests 464/464 |
| R46 Round 5 Phase B: right-click split menu (R5-1) + partitioned hunk windows after splits (D11) | | | WPF-only (menu + clamping are render-side; `CanSplit` semantics unit-tested in the engine); gates: build 0/339, engine tests 464/464, SlideCreaterTests 18/18 |
| R47 Round 5 Phase C: per-hunk version pick in hunk headers (R5-2) + live unresolved count (D6) | | | WPF-only (controls are render-side; `EffectivePick` / D4 defaults unit-tested via `MergeProductComposerTests`); gates: build 0/339, engine tests 464/464, SlideCreaterTests 18/18 |
| R48 Round 5 Phase D: live MERGE RESULT pane (R5-3/R5-4) + per-line editing (D12) + canonical gutters (D13) | | | WPF-only (pane is render-side; its content = `ComposeMergeProvenance` output, unit-tested via `MergeProductComposerTests`); gates: build 0/339, engine tests 464/464, SlideCreaterTests 18/18 |
| R50 round 6 F2: equal-width three panes with linked per-pane horizontal scrolling — one scrollbar set (REVISED ×2 after first implementation) | | | WPF-only (render-side); gates: build 0/339, engine tests all passing (528/528 at writing) |
| R51 round 6 F3: default reference side is CURRENT (SPEC CHANGE — one-line initializer) | | | WPF-only; gates: build 0/339, engine tests 464/464 |
| R52 round 6 F5: flat control restyle (no default WPF chrome) | | | WPF-only (render-side); gates: build 0/339, engine tests 464/464 |
| R53 round 6 F1: context control — [±N] [−10] [+10 lines] [Whole file] replaces the dropdown | | | WPF-only (render-side); gates: build 0/339, engine tests 464/464 |
| R54 round 6 F4: per-element selections persist across element switches + ↺ Reset (SPEC CHANGE) | | | WPF-only; gates: build 0/339, engine tests 464/464 |
| R55 round 6 F6: Details-tab asset list is a sortable 3-column table grouped by action | | | WPF-only (render-side); gates: build 0/339, engine tests 464/464 |
| R56 Phase A aux-file data model (aux BASEs in snapshot + result carry) | | | engine-only (no UI change); gates: build 0/339, engine tests 478/478 (+14 vs R55's 464) |
| R57 Phase B aux-file rows in the diff report (D2/D3 file pass) | | | engine-only (rows visible via the entry-agnostic round-5 UI; transitional keep-default rows until Phase C passes the CURRENT side); gates: build 0/339, engine tests 498/498 (+20 vs R56's 478) |
| R58 Phase C apply generalization (whole-file-set apply: batch write + deletions, multi-file gate, aux rebaseline) | | | engine-only (glue already wired); gates: build 0/339, engine tests 528/528 (+30 vs R57's 498) |
| R59 Multi-file UI polish (aux-row file identification · source-order file separators · per-stretch ±10 context controls; supersedes R53's global stepper) | | | WPF-only (render-side); gates: build 0/339, engine tests 528/528 (no engine change this round) |
| R60 three-way viewer: wheeling over data rows scrolls vertically (bug fix — per-pane horizontal viewers swallowed the wheel event) | | | WPF-only (render-side); gates: build 0/339, engine tests 528/528 (no engine change this round) |
| R61 merge pane: single-line row height matching the diff pane + multi-line editing restored (D12; display strips only the final terminator, commit re-terminates every visual line) | | | WPF-only (render-side); gates: build 0/339, engine tests 528/528 (no engine change this round) |
| R62 re-import sees unsaved source edits (sync + save prologue before the CURRENT-side read; bug fix — no render-first workaround needed) | | | WPF-only (render-side); gates: build 0/339, engine tests 528/528 (no engine change this round) |
| R63 clean import: no `@lsb-import` lines anywhere; output identical to legacy unmarked (v2 emission) | | | WPF + engine (Phase A); gates: build 0/339, engine tests 576/576 (+48 vs R62's 528 — element-tracking-v2 Phases A–D) |
| R64 edit tracking: USER_EDITED with span tinted at its shifted position (v2 re-anchor; report per-side ranges replace TryFindSpan) | | | WPF + engine (Phase B/D); gates: build 0/339, engine tests 576/576 |
| R65 move tracking: no false REMOVED+ADDED pair, "moved in your project" badge, structure follows NEW order (relocation fallback + §D8 rail) | | | WPF + engine (Phase B/D); gates: build 0/339, engine tests 576/576 |
| R66 user-owned text survives an adopt-new merge verbatim (user-owned runs spliced by the slot algorithm) | | | WPF + engine (Phase C); gates: build 0/339, engine tests 576/576 |
| R67 aux-file edits far apart → one whole-file entry, separate hunks (R55 behavior via unified tracking) | | | WPF + engine (Phases A/C); gates: build 0/339, engine tests 576/576 |
| R68 idempotence: second run shows zero changed units, zero user-owned deltas (G6 via v2) | | | WPF + engine (Phase C); gates: build 0/339, engine tests 576/576 |
| R69 degradation rails: sabotaged element keeps user content; corrupt snapshot zip blocks re-import with a clear message (§D8) | | | WPF + engine (Phases A/D); gates: build 0/339, engine tests 576/576 |
| R70 image normalization: consistent hymn-image widths + stored audit report (fix-import-image-sizes) | | | WPF + engine; gates: build 0/339, engine tests 554/554 (pre-existing 545 + nine new `ImageNormalizationTests`); engine half unit-tested: `LutheRunTests.ImageNormalizationTests` 9/9 |
| R71 image normalization v2: single-resample render + nominal-width metadata (fix-import-image-sizes-v2) | | | WPF + engine; gates: build 0/339, LutheRunTests 560/560, SlideCreaterTests 38/38 (+20 new); engine half unit-tested: `StitchedLineClassifierTests` 15/15 + `StitchedImageRendererNormalizationTests` 5/5 |

**Sign-off (Phase 4 exit gate):** all of R0–R9 (incl. R1b), R13–R17 PASS, and R10–R12 (incl. R11b/R11c) PASS or SKIP-with-cited-unit-test → **Phase 4 CLOSED**.
