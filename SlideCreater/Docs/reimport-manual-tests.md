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

**Sign-off (Phase 4 exit gate):** all of R0–R9 (incl. R1b), R13–R17 PASS, and R10–R12 (incl. R11b/R11c) PASS or SKIP-with-cited-unit-test → **Phase 4 CLOSED**.
