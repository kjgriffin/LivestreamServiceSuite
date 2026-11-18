# Re-Import LSB Service — Manual Test Matrix

**Work item:** W5.6 — `feature-implementation-plan.md` row :487 (the "documented manual matrix" deliverable, plan §8.2 row :423); this revision covers **W5.2–W5.4** — the diff-window shell (plan row :483, spec §5.2), the detail pane with the 3-pane diff + per-hunk / per-element decisions (plan row :484, W5.3), and the asset delta panel + source-HTML preview (plan row :485, W5.4) — which now sit in the apply flow between the engine run and the two-step confirm. The W5.1 progress status (plan row :482) also landed (see R16); the W5.1 options-delta review panel (§10.3) remains deferred (see R7's v1-rule note).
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

**Sign-off (Phase 4 exit gate):** all of R0–R9 (incl. R1b), R13–R17 PASS, and R10–R12 (incl. R11b/R11c) PASS or SKIP-with-cited-unit-test → **Phase 4 CLOSED**.
