# Documentation Plan — Re-Import Preview Release (Operator Docs)

Date: 2026-12-02 · Status: PROPOSED — awaiting owner sign-off on scope + screenshot strategy.
Applies to: preview build of branch `re-import` (feature: iterative re-import of LSB services).
Audience: **experienced operators** receiving the preview build for preliminary feedback / user acceptance.

---

## 1. Context

- The feature is implemented and unit-tested on branch `re-import` (engine in `LutheRun\ReImport`, UI in
  `SlideCreater`). It has never been released; this is the first operator-facing exposure.
- Authoritative sources for behavior (read before writing):
  - `feature-implementation-plan.md` — original spec + §10 decisions (still normative except where superseded).
  - `element-tracking-v2.plan.md` — **supersedes** in-source markers: generated files are clean; tracking is a
    hidden index inside the project file (`xtra/lsbimport.json` schema v2, `trackedUnits[]`).
  - `reimport-multifile.plan.md` — panel (aux) files are tracked as whole-file units and grouped by file in the UI.
  - `diff-conflict.ui.plan.md` + `fix-ui.plan.md` + `fix-preview-images.plan.md` — final diff-window design
    (rounds 4–6): kdiff3-style three-way viewer, per-hunk BASE/CURRENT/NEW picks, live editable MERGE RESULT pane.
  - `SlideCreater\Docs\reimport-manual-tests.md` — exact UI strings and classification table (the "quoted strings
    are exact" convention we will follow). Note: its REMOVED-default row is stale; the shipped behavior is
    **REMOVED → remove from project by default** (R2-6, verified in `LSBReImportDiffUI.xaml.cs` :4470 and
    `ThreeWayChunkDiffer.cs` :683).
- Demo services (representative of real use), in `D:\Main\tmp\lsb reimport demo`:
  - **Original:** `LW-Twenty-fifth Sunday after Pentecost-Copy- KG Test _ Lutheran Service Builder.htm` (+ its `_files` folder) — full service incl. the SACRAMENT section; entrance hymn **915 "Today Your Mercy Calls Us"**; generic **"Creed"**.
  - **Edited:** `Edit LW-Twenty-fifth Sunday after Pentecost-Copy- KG Test _ Lutheran Service Builder.htm` (+ its `_files` folder) — same service with:
    | # | Change in the edited HTML | Expected re-import classification (no manual edits) |
    |---|---|---|
    | 1 | Entrance hymn 915 → **509 "Christ Is Surely Coming"** | old hymn `REMOVED` · new hymn `ADDED` (distinct captions → no identity match) |
    | 2 | Generic **"Creed"** → **"Apostles' Creed"** | creed element(s) `GENERATED_UPDATED` (source change; prefab output differs) — or `CONFLICT` if the operator edited it locally |
    | 3 | Entire **SACRAMENT section removed** (Preface, Proper Preface ×3, Sanctus, Lord's Prayer, Words of Our Lord, Pax Domini, Agnus Dei, Distribution heading, communion hymns **611/618**, Dismissal, Nunc Dimittis, Post-Communion Thanksgiving) | ~14 `REMOVED` entries (default: remove from project; operator may keep any) |
    | 4 | Everything else identical (Benediction + recessional hymn **722** kept) | `UNCHANGED` |

  Both files are "Save Page As" exports of the LSB web service; each must stay next to its `_files` folder so
  local images resolve. The pair exercises every interesting classification in one realistic run — ideal for the walkthrough.

## 2. Deliverables

### D1 — Main user guide: **"Re-Importing LSB Services"** (the core deliverable)

Location: `Documentation\SlideCreator\reimport-preview\Re-Import-LSB-Services.md` + screenshots in
`Documentation\SlideCreator\reimport-preview\img\`. Operator-facing, screenshot-driven. Outline:

1. **What this is / why it exists** — one screen of prose. Old import was destructive (new project every time);
   re-import lets the service HTML evolve while your local edits survive. What "iterative" means in practice.
2. **How it works (conceptual, no code)** — three-way comparison: *what we generated last time* (BASE) vs
   *your current project text* (CURRENT) vs *what this new HTML would generate* (NEW); per-element decisions;
   the hidden baseline stored inside the project file (no visible markers in your source); re-baselining after each apply.
3. **Prerequisites & limitations** — project must have been imported by a build that records the baseline
   (older projects: menu entry disabled, destructive import still available); network needed for hymn images;
   both target modes (`ImportToNewFile` → `LSBImport.xenon`, off → main file); panel files are tracked too.
4. **Walkthrough with screenshots** (the demo services):
   - Step 1 — Fresh import of the original HTML: menu path, file picker title, background progress status bar,
     resulting project (source tab + assets).
   - Step 2 — Make a small manual edit in the project (e.g., tweak one caption; optionally add a free note line
     between two elements) → sets up `USER_EDITED` / `USER_OWNED` for step 3.
   - Step 3 — Re-import the edited HTML: menu path, file picker pre-filled with the last source path, status-bar
     phases (`Re-import: Parsing… Serviceifying… Compiling… LoadingAssets…`).
   - Step 4 — The diff window tour (title `Re-Import LSB Service — Diff`): summary bar counts + options delta +
     source-HTML identity; element list with badges/filters/sort, grouped by file; the demo's expected entries
     (hymn 509 ADDED, hymn 915 REMOVED, creed updated, SACRAMENT block removed); detail pane: three-way viewer,
     hunk headers with per-hunk version picks, right-click split, live MERGE RESULT pane; Preview tab (source HTML
     diff / open in browser); asset delta panel + click-to-preview.
   - Step 5 — Applying: `Apply defaults…` vs `Apply selection…`, the two-step confirm, compile-gate result window
     (`Re-Import LSB Service — Result`), backup file `<project>.prereimport-backup.zip`, `Undo re-import`.
   - Step 6 — Re-baseline check: immediately re-run the same re-import → empty diff (idempotence).
5. **Classification reference** — badge table with default action + what you can change per class
   (UNCHANGED / GENERATED_UPDATED / USER_EDITED / CONFLICT / ADDED / REMOVED / USER_OWNED, plus panel-file rows),
   verified against the shipped code at write time.
6. **What happens to assets** — added/replaced/orphans; orphans are reported, never silently deleted; replaced
   image bytes live only in the backup zip.
7. **Safety & recovery** — nothing is written until you confirm; pre-merge backup + session Undo; compile gate
   (incl. pilot-preset exemption and override); "moved in your project" badge; tracking-degraded banner behavior.
8. **FAQ / troubleshooting** — entry disabled (no baseline), image download failures, orphan reports, element
   identity guesses, what the destructive `Import from LSB Service` still does (confirm dialog when a baseline exists).
9. **Appendix: quick reference** — menu paths, window titles, button labels, badge legend (one page).

### D2 — Release notes entry for the preview build

Location: `Documentation\ReleaseNotes\<preview-version>\<ver>-Notes.md` (+ `img/`), style of `1.10-Notes.md`.
Short: feature overview paragraph + 3–5 screenshots + pointer to D1. Also note it is a **preview/experimental**
build and what feedback we want.

### D3 — UAT guide for the preview operators (feedback collection)

Location: `Documentation\SlideCreator\reimport-preview\Preview-Feedback-Guide.md`. A guided tour they can run in
~15–20 min using exactly the two demo files, with "what you should see" checkpoints per step (so they know when
something is wrong vs. expected), plus a short list of targeted questions: workflow fit, diff-window usability
(hunk picks / merge pane), default decisions (esp. REMOVED = remove-by-default), asset handling, anything that felt
unsafe or confusing. Doubles as the acceptance script for this preview round.

### D4 — Cross-links & housekeeping (small)

- Link D1 from `Documentation\SlideCreator\newdocs\Docs.Top.md` (its empty "LSB Import" section is the natural home).
- Keep D1 self-contained; do **not** duplicate internal plan docs — link to them only where an operator would want depth.
- No changes to `SlideCreater\Docs\reimport-manual-tests.md` (internal test matrix, separate audience) except fixing
  its stale REMOVED-default row if we touch it anyway.

### Not doing (out of scope for this round)

- Architecture deep-dive for operators (plans already exist internally).
- Video walkthrough (consider after UAT feedback).
- PDF exports (md + images only; the release-notes folder has a pdf convention but preview docs stay md until GA).

## 3. Screenshot plan

All screenshots are of the **actual running app** on the preview build (no mockups — `reimport-diff-mockups\` is
design history, not product UI). Required shots (IDs for file naming in `img/`):

| ID | State to capture | Used in |
|---|---|---|
| S01 | Main window with `Import` menu open showing both import entries (+ disabled state of Re-Import on a project without a baseline, if easy) | D1 §4.1, FAQ |
| S02 | File picker (`Import from save of Lutheran Service Bulletin`) pointed at the demo folder | D1 §4.1/§4.3 |
| S03 | Status bar mid-run: `Re-import: LoadingAssets…` (or Parsing) with indeterminate progress | D1 §4.3 |
| S04 | Project after fresh import: source tab showing generated Xenon + assets panel populated | D1 §4.1 |
| S05 | The manual edit in the source editor (caption tweak / inserted note line), highlighted | D1 §4.2 |
| S06 | Diff window, full view on the demo re-import: summary bar + element list showing ADDED 509 / REMOVED 915 / SACRAMENT removals; `Conflicts`/`Removed` filter states if space allows | D1 §4.4 (hero shot) |
| S07 | Detail pane on the hymn-509 ADDED entry: three-way viewer + MERGE RESULT pane | D1 §4.4 |
| S08 | Detail pane on a CONFLICT or GENERATED_UPDATED element with hunk header picks visible (BASE/CURRENT/NEW segments) | D1 §4.4 |
| S09 | Preview tab: source-HTML diff preview (`Source HTML — diff preview`) and/or `Open in browser…` window | D1 §4.4 |
| S10 | Asset delta panel with thumbnails + the shared asset-preview window (`Asset preview - …`) | D1 §4.4/§6 |
| S11 | Step-1 confirm dialog (apply summary) and/or step-2 `Confirm merge` | D1 §4.5 |
| S12 | Result window (`Re-Import LSB Service — Result`) with backup path + `Undo re-import` button | D1 §4.5/§7 |
| S13 | Second run's empty diff (idempotence) — summary bar showing zero changes | D1 §4.6 |

Capture notes: window at default size (diff window 1280×800); consistent DPI/theme; crop to the relevant region
where a full-window shot is noisy; annotate with arrows/boxes only where the text can't say it.

**Strategy options (decision needed):**
- **A — I build & run here.** `dotnet build` the solution on this machine, launch SlideCreater in the desktop
  session, drive the flow via UI Automation (PowerShell), capture with PrintWindow/BitBlt. Pros: real product
  shots, reproducible, no operator time. Cons: build + automation effort; import does network asset downloads
  (hymn images) so runs may be slow/flaky; some states (specific hunk picks) need careful scripting.
- **B — You capture, I integrate.** You run the walkthrough once in your own session and drop screenshots into
  `Documentation\SlideCreator\reimport-preview\img\` with the S01–S13 names; I write all docs around them.
  Pros: fastest, you control framing. Cons: depends on your time; naming discipline needed.
- **C — Hybrid (recommended if A is chosen).** I attempt A end-to-end; any state that resists automation falls back
  to a quick manual capture by you.

## 4. Demo scenario script (drives D1 §4 and D3)

1. Start SlideCreater (preview build). New/empty project.
2. `Import → Import from LSB Service` → pick the **original** demo `.htm` (keep default options; note
   `ImportToNewFile` is ON by default → target `LSBImport.xenon`). Wait for completion; save the project as e.g.
   `LW-25th-Sunday.trusty.zip`.
3. In the source editor, make one small edit inside an element (e.g., change a caption line of the anthem or
   "Words of Welcome") and optionally insert one free comment/text line between two elements. Save.
4. `Import → Re-Import LSB Service…` → picker is pre-filled with the original path; choose the **edited** demo `.htm`.
5. Watch status-bar phases; diff window opens. Verify against the expected table in §1 (hymn 915 REMOVED, hymn 509
   ADDED, creed GENERATED_UPDATED/CONFLICT, SACRAMENT elements REMOVED, edited element USER_EDITED, note line
   USER_OWNED).
6. Exercise: filter `Removed`; open the hymn-509 entry; toggle a hunk pick on an updated/conflict element; watch the
   MERGE RESULT pane update; preview the source HTML diff; click an asset thumbnail.
7. `Apply selection…` → step-1 summary → confirm → result window (note backup zip path). Verify project: hymn 509 in,
   SACRAMENT out, your edit intact.
8. Immediately re-run the same re-import → expect an empty diff (idempotence).
9. Optional: `Undo re-import` from a fresh apply to demonstrate recovery; optional: export the HTML report.

## 5. Conventions & quality bar

- **Exact strings.** All quoted UI text (titles, buttons, badges, status labels) must match the shipped code —
  verify each against `SlideCreater\*.xaml(.cs)` / `LutheRun\ReImport` at write time (the manual-matrix convention).
- **Style/tone.** Match `Documentation\ReleaseNotes\1.10\1.10-Notes.md` and `newdocs\Docs.Top.md`: direct, operator
  voice, short paragraphs, screenshots with one-line captions. No internal jargon (`BASE/OURS/THEIRS`, hunks,
  fingerprints) without a plain-language gloss on first use.
- **Images.** PNG, named `S01-…png` per §3, referenced relatively (`./img/S01-….png`).
- **Accuracy gate.** Every behavioral claim in D1 must trace to code or the normative plans; where plans conflict,
  the shipped code wins (as with the REMOVED default).

## 6. Open questions (for the owner)

1. **Screenshot strategy** — A / B / C (§3)?
2. **Scope** — D1+D2+D3 as proposed, or just D1 for this round?
3. **Location** — `Documentation\SlideCreator\reimport-preview\` OK (vs. directly under `newdocs\`)?
4. **Preview version label** — what build number/name should the release notes carry (e.g., "2.x Preview")?
