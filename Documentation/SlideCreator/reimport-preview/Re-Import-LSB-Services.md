# Re-Importing LSB Services

*Slide Creater · preview build 2.2.0.1-Experimental*

## What this is

The original **Import from LSB Service** was *destructive*: every import started a fresh project, so
anything you'd hand-tuned in the source was gone the next time you re-imported a revised bulletin.

**Re-Import LSB Service** is the iterative path. Your LSB service HTML is allowed to *change* over time —
a hymn is swapped, a reading is revised, the communion section is dropped — and each re-import figures out
what's genuinely new versus what you've customized locally, and lets you decide element by element. Your
edits survive; the changes you want come in.

> This is a **preview/experimental** feature. It is fully implemented and unit-tested, but this is the first
> time operators see it. Please try it on a copy of a project you can afford to lose, and tell us what feels
> off (see the [feedback guide](./Preview-Feedback-Guide.md)).

## How it works (no code)

Every re-import is a **three-way comparison**:

| Side | Meaning |
|---|---|
| **BASE** | What this app *generated last time* from your bulletin. Stored inside the project file — invisible in your source. |
| **CURRENT** | The text in your project *right now* — including your hand edits. |
| **NEW** | What the app *would generate* from the bulletin you just picked. |

For each element, the app works out which side differs from which and shows you a **decision**:

- The bulletin changed and you didn't touch it → you can **take the new version** or **keep yours**.
- You changed it locally (and the bulletin didn't) → it's flagged as **your edit** and left alone by default.
- The bulletin added something new → it's offered as **added**.
- The bulletin dropped something → it's offered as **removed** (default: remove, you can keep any of them).

After you apply, the baseline is **re-baselined** to what's now in the project — so the *next* re-import
compares against your current state, and running the same bulletin again shows (essentially) nothing new to
adopt. One consequence to be aware of: your hand edits get folded *into* that new baseline, so on a later run
an element you edited can re-appear as **updated** (with a default to adopt the bulletin's version) — see the
[re-baseline check](#6--re-baseline-check-idempotence) in the walkthrough.

There are no markers in your Xenon source. The baseline lives in a hidden index inside the project file
(`xtra/lsbimport.json`), so your source stays clean.

## Prerequisites & limitations

- **The project must have been imported by a build that records a baseline.** If you re-import a project that
  was created by an older import, the menu entry is **disabled** and you get the blocked dialog below. The
  destructive **Import from LSB Service** still works for those projects.
  ![The Re-Import entry is disabled until a baseline exists.](./img/S01b-reimport-blocked.png)
- **Network is needed** for hymn images (the same download the original import does).
- **Two target modes.** With *Import to new file* (the default) the import writes `LSBImport.xenon`; with it
  off, it writes the main file. Re-import writes to whichever target the import recorded.
- **Panel/aux files are tracked too.** Generated panel files (e.g. `*Panel.xenon`) are part of the baseline
  and appear in the diff, grouped by file.
- One import/re-import at a time.

## Walkthrough

This walkthrough uses the demo service pair in `lsb reimport demo` (a real "Save Page As" export of an LSB
service, and a revised-and-resaved copy of it). The revised copy:

- swaps the entrance hymn (**LSB 915 → LSB 509**);
- changes the **Creed** to the **Apostles' Creed**;
- **removes the entire SACRAMENT section**; and
- re-saves several other hymns (671, 744, 785, 722) with **different page-image file references** — the same
  hymn text and same images, just different filenames (a normal side-effect of re-saving a service in LSB).

That last point is why a few hymns you didn't really "change" still show up as **UPDATED** — the diff tracks
the generated output (including which image files are referenced), and a re-save can change those references.

### 1 — Fresh import of the original

`Import → Import from LSB Service…`

![Import menu with both entries.](./img/S01-import-menu-open.png)

The picker opens titled **"Import from save of Lutheran Service Bulletin"** — pick the original `.htm`
(keep it next to its `_files` folder so local images resolve).

![File picker pointed at the service.](./img/S02-file-picker.png)

Import runs in the background; the status bar reports the phase
(**Import: Parsing… Serviceifying… Compiling…** then asset loading). The window stays live the whole time.

![Status bar mid-import.](./img/S03-import-statusbar-phase.png)

When it's done, the new file's tab is open with the generated Xenon and the assets panel is populated.
Save the project (e.g. `LW-25th-Sunday.trusty.zip`).

![Project after a fresh import.](./img/S04-project-after-import.png)

### 2 — Make a small manual edit

Tweak one caption inside an element — for the demo we append a marker to the recessional hymn's caption
(`Lord, Take My Hand and Lead Me`). This becomes a **USER_EDITED** element in the step-4 diff, so we can see
your edits survive the re-import.

![The source editor (LSBImport.xenon) — the manual edit is a one-word change to a hymn caption in here.](./img/S05-manual-edit.png)

### 3 — Re-import the edited bulletin

`Import → Re-Import LSB Service…` → pick the **edited** `.htm`.

> Note: the picker opens **empty** (not pre-filled with the last source path) — navigate to the edited file.

![Re-import file picker.](./img/S02b-reimport-file-picker.png)

The status bar again reports the phases, prefixed **Re-import:**

![Status bar during re-import.](./img/S03-statusbar-phase-fallback.png)

### 4 — The diff window

When the comparison is ready, the diff window opens — **"Re-Import LSB Service — Diff"**.

The **summary bar** shows the total (`{n} elements`) and a **chip per populated group** (in the demo:
`13 updated`, `1 edited`, `5 added`, `55 removed`, `58 unchanged`). Clicking a chip filters to that group;
click again to clear. The muted line reports whether the **source HTML changed** since the import and whether
**options** changed.

![Full diff window — summary bar, group chips, and the element list.](./img/S06-diff-window.png)

**The element list** is grouped by classification. Each row shows the element's caption and a
**default-action pill**:

- `+ add` (green) — **ADDED**
- `→ NEW` (green) — **GENERATED_UPDATED** (default: adopt the new version)
- `- remove` (red) — **REMOVED** (default: remove from the project)
- `keep ⚠ review` (amber) — **CONFLICT**
- `keep` (gray) — **USER_EDITED** (default: keep yours)

For the demo you should see the entrance hymn **LSB 509 as ADDED**, the old hymn **LSB 915 as REMOVED**,
the **SACRAMENT block as REMOVED**, the creed/liturgy elements as **UPDATED**, the re-saved hymns
(**671 / 744 / 785 / 722**) also as **UPDATED**, and your caption edit as **EDITED**.

> The **UNCHANGED** group starts **collapsed** — most of a service is unchanged, so it's tucked away.

![The ADDED hymn (LSB 509) selected in the detail pane.](./img/S07-added-hymn-detail.png)

**Detail pane — Diff tab.** Selecting an element that changed shows a three-way view with **hunk headers**.
Each hunk header reads `HUNK {n} · shown {lo+1}–{hi+1} · changed {rows}` and, for updatable elements, offers
**BASE / CUR / NEW** segment picks — take that whole hunk from one side or the other. The pill shows the
state: `✓ from NEW` (resolved) or `⚡ unresolved`.

![Hunk header with BASE / CUR / NEW picks (CUR selected here).](./img/S08-hunk-picks.png)

Filter to a single group with a chip — e.g. **Removed** — to see just the elements the bulletin dropped:

![Diff window filtered to the Removed group.](./img/S06b-filter-removed.png)

**Preview tab.** Shows the element's **source HTML**, rendered, with a **BASE | NEW** side-by-side view (or
**NEW only**) plus **View raw (debug)…** and **Open in browser…** options. For a *removed* element only the
BASE side has HTML — the NEW side reads **"(no HTML available for this element)"** (as in the shot below).

![Preview tab — rendered source HTML (BASE) for a removed element.](./img/S09-preview-tab.png)

> **Capture-machine note:** this machine doesn't have the full HTML rendering runtime (WebView2) installed, so
> some *complex* elements may render with reduced fidelity or fall back to a raw-markup view here. On a normal
> machine every element renders. The screenshot above is a simple element, so it renders cleanly.

**Details tab.** Element metadata — **id, type, block, order, inferred, marked, malformed, generator, line
range, change reason** — and, for elements that have assets, an **asset** table (**Added / Replaced /
Dropped / Unchanged**) with thumbnails. Click a thumbnail for a larger **Asset preview**.

![Details tab — element metadata for a removed reading (the asset table appears below for elements that have assets).](./img/S10a-details-assets.png)

### 5 — Apply

Two ways in: **Apply defaults…** (the classification defaults for everything) or **Apply selection…** (your
per-element choices). Both go through a **two-step confirm** — nothing is written until the second one:

**Step 1** — *"Re-Import LSB Service — Apply…"* — the counts and the source-HTML/options delta:

![Step-1 apply confirmation.](./img/S11-confirm-dialog.png)

**Step 2** — *"Re-Import LSB Service — Confirm merge"* — the asset impact and the backup note:

> The merge is written only after a mandatory compile check; if that check blocks, nothing is written and the
> project is left as-is.

A **pre-merge backup** is captured before the merge (the replaced image bytes live only in that backup).

The **result window** — *"Re-Import LSB Service — Result"* — reports what happened, the **backup path**, and
an **Undo re-import** button:

![Result window — "Applied — the merge is in the project", backup path, and Undo.](./img/S12-result-window.png)

Verify the project: the entrance hymn is now **509**, the SACRAMENT section is gone, and **your caption edit
is intact**.

### 6 — Re-baseline check (idempotence)

Immediately re-run the same re-import on the **same** bulletin. Because the project was re-baselined on apply,
there's **nothing new to adopt** — the summary reads **76 unchanged** and the source-HTML line says
**"identical to the import"**. Two elements still show, and this is the part worth understanding:

- **Your manual edit now reads as *updated* (not *edited*), defaulting to `→ NEW`.** Applying that would adopt
  the bulletin's version of the element — which does **not** contain your marker — so it would drop your edit.
  Use **Keep current** (or the `CUR` hunk pick) to preserve it. Re-baselining folded your edit into the
  baseline, so on the next run the diff can only see "bulletin's version" vs "your current version"; it no
  longer knows which side you hand-tuned.
- **One residual *removed* entry** — the import file's asset bookkeeping (`LSBImport.xenon`, "no longer
  generated by this run"). Harmless; the assets are reported, not deleted.

That's the expected steady state, not an error — but it does mean **re-running a re-import can offer to revert
your local edits**, so always read the diff before you apply.

![Second run of the same bulletin — 76 unchanged, source HTML "identical to the import"; the manual edit now shows as *updated* (default `→ NEW`).](./img/S13-empty-diff.png)

## Classification reference

| Badge | What it means | Default action | You can |
|---|---|---|---|
| **UNCHANGED** | Same in your project and the new bulletin | keep | leave it (it's collapsed by default) |
| **UPDATED** | The bulletin changed it, you didn't | **→ NEW** (adopt) | keep yours instead |
| **EDITED** | You changed it locally, bulletin didn't | **keep** yours | take the bulletin's version instead |
| **CONFLICT** | Both you and the bulletin changed it | **keep ⚠ review** | resolve per hunk, or pick a side |
| **ADDED** | New in the bulletin | **+ add** | exclude it |
| **REMOVED** | Dropped from the bulletin | **"- remove"** | keep any of them in the project |
| **USER-OWNED** | Text only you have (not from the bulletin) | keep (display only) | leave it |

*Replaced image bytes are saved only in the pre-merge backup; orphaned assets are **reported, never deleted**.*

## What happens to assets

- **Added** — new images from the bulletin are pulled in.
- **Replaced** — if an image's bytes changed, the new bytes are used; the old bytes live in the backup.
- **Dropped / orphaned** — assets no longer referenced are **reported only**. Nothing is silently deleted.

> **Why "orphaned" can pile up even when nothing looks different.** Assets are tracked by *filename*, not by
> image content. If a service is re-saved and an image comes back with a **different filename but identical
> bytes** (which is exactly what happened to the re-saved hymns in the demo — `…_tV04.png` → `…_UMW.png`),
> the app sees a **new** asset (added) and an **old** one (orphaned), not a *replacement*. That's why the demo's
> result window read **82 added · 0 replaced · 164 orphaned** for hymn images that are visually unchanged. The
> orphans are never deleted — they're reported so you can clean them up if you want.

## Safety & recovery

- **Nothing is written until you confirm the second step.** Cancel any time and the project is byte-identical.
- **Pre-merge backup** is captured before the merge. **Undo re-import** (in the result window) restores the
  project to its pre-merge state.
- **Compile gate.** The merge is written only if it compiles. If the gate blocks, *nothing* is written — unless
  you explicitly override, in which case the result window tells you to fix the listed errors manually.
- **"moved in your project"** badge — shown when an element's text is present but in a different place than the
  baseline expected.
- If the baseline is missing or unreadable, re-import **degrades safely**: the entry is disabled and the
  destructive import remains available.

## FAQ / troubleshooting

- **The menu entry is greyed out.** The project has no baseline — it was imported by a build that didn't record
  one, or the snapshot is unreadable. Re-import a fresh import (which records a baseline) to enable it.
- **Images won't load / import stalls on assets.** The hymn images download over the network; a blocked or slow
  connection will slow or fail that phase.
- **I see "orphaned" assets I expected to keep.** Orphans are reported, never deleted — re-add or keep them as
  you like.
- **An element's identity looks guessed.** The app matches elements across the bulletin and your project by
  content and structure; close-but-not-identical captions can be an *identity guess* (noted in the row tooltip).
- **I want the old behavior.** **Import from LSB Service** is unchanged and still does a fresh, destructive
  import.

## Quick reference

- **Menus:** `Import → Import from LSB Service…` · `Import → Re-Import LSB Service…`
- **Windows:**
  - `"Import from save of Lutheran Service Bulletin"` (file picker)
  - `"Re-Import LSB Service — Diff"` (comparison)
  - `"Re-Import LSB Service — Apply…"` → `"Re-Import LSB Service — Confirm merge"` (two-step confirm)
  - `"Re-Import LSB Service — Result"` (outcome + Undo)
  - `"Re-Import LSB Service — Blocked"` (no baseline)
- **Status bar:** `Import: {phase}…` / `Re-import: {phase}…` (Parsing · Serviceifying · Compiling · LoadingAssets)
- **Row pills:** `+ add` · `→ NEW` · `- remove` · `keep ⚠ review` · `keep`
- **Hunk picks:** `BASE` · `CUR` · `NEW` → `✓ from …` / `⚡ unresolved`
- **Assets:** Added · Replaced · Dropped · Unchanged
