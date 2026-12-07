# Re-Import LSB Service — Preview Feedback Guide

*For preview operators · ~15–20 minutes · two demo files*

You're testing a **preview** of **Re-Import LSB Service** (build **2.2.0.1-Experimental**). This is a guided
walkthrough using two demo files (an LSB service and an edited copy of it). Each step says **what to do** and
**what you should see** — so you can tell a bug from expected behavior. At the end, answer the short list of
questions. Your feedback shapes the final design, especially the **default decisions** and the **diff window**.

## Setup

1. Use a **copy** of a project you can afford to lose (or a fresh project). This feature can change your source.
2. Have the two demo files handy (a `.htm` and an *edited* `.htm`, each next to its `_files` folder):
   - **Original:** `LW-Twenty-fifth Sunday after Pentecost-…Lutheran Service Builder.htm`
   - **Edited:** `Edit LW-Twenty-fifth Sunday after Pentecost-…Lutheran Service Builder.htm`
3. Know what the revised copy changes: entrance hymn **LSB 915 → LSB 509**, generic **Creed → Apostles'
   Creed**, the whole **SACRAMENT section removed**, and a few other hymns (671/744/785/722) **re-saved with
   different page-image file references** (same text, same images). So expect a handful of hymns to also show
   as *Updated* — that's the re-save changing image references, not a content edit.

---

## The tour

### 1. Import the original

- **Do:** `Import → Import from LSB Service…` → pick the **original** `.htm`.
- **You should see:** the status bar report phases (`Import: Parsing… Serviceifying… Compiling…`), then the new
  file's tab open with generated source.
- **Stop if:** the import errors, or no source tab appears.

### 2. Save the project

- **Do:** `File → Save Project…` → save as e.g. `LW-25th-Sunday.trusty.zip`.
- **You should see:** a saved `.trusty.zip`. (The baseline is stored inside it — that's what re-import needs.)
- **Stop if:** you get a "no baseline" / **Blocked** message later — that means this save didn't record a baseline.

### 3. Make one small edit

- **Do:** in the source editor, change **one caption** inside an element (e.g. append a word to a hymn's caption),
  or insert a short note line. Save.
- **You should see:** the change in the editor.
- **Why:** this becomes an **EDITED** element in step 4 — so we can confirm your edits survive.

### 4. Re-import the edited bulletin

- **Do:** `Import → Re-Import LSB Service…` → pick the **edited** `.htm`.
- **You should see:** status bar phases (`Re-import: …`), then the **diff window** titled
  **"Re-Import LSB Service — Diff"**.
- **Check the summary bar:** it should list groups with counts, including **added**, **updated**, **edited**,
  **removed**. (For the demo: LSB 509 *added*, LSB 915 *removed*, the SACRAMENT block *removed*, the
  re-saved hymns *updated*, your edit *edited*.)
- **Stop if:** the diff window doesn't open, or the counts look wrong (e.g. nothing added/removed).

### 5. Look around the diff window

- **Do:** click the **Added** chip → verify only added elements show. Click it again → all return.
- **Do:** select the **LSB 509 (ADDED)** row → the detail pane should show it.
- **Do:** select an **UPDATED** element (e.g. a hymn) → look for the **hunk header** with **BASE / CUR / NEW**
  picks. Click **CUR** → the pill should change to `✓ from CURRENT`.
- **Do:** open the **Preview** tab (source HTML) and the **Details** tab (asset changes) for one element.
- **Tell us:** is the hunk-picking and the three-way view clear, or is it more machinery than you need?

### 6. Apply (the two-step confirm)

- **Do:** click **Apply selection…** (or **Apply defaults…**).
- **You should see:** a **Step 1** dialog (*"Re-Import LSB Service — Apply…"*) with the counts. Click **Yes**.
- **You should see:** a **Step 2** dialog (*"Re-Import LSB Service — Confirm merge"*) with the asset impact.
  **Read it, then click Yes.**
- **You should see:** the **result window** (*"Re-Import LSB Service — Result"*) saying
  **"Applied — the merge is in the project"**, with a **backup path** and an **Undo re-import** button.
- **Stop if:** you don't get a result window, or it says "Not applied."

### 7. Verify the result

- **You should see (in your project):**
  - the entrance hymn is now **LSB 509**;
  - the **SACRAMENT section is gone**;
  - **your caption edit is still there.**
- **Do (optional, recovery):** open the result window and click **Undo re-import** → verify the project reverts.
  (Then re-apply if you want to keep the changes.)

### 8. Re-baseline check

- **Do:** run **Re-Import LSB Service…** again on the **same edited** `.htm`.
- **You should see:** a diff where the summary reads **unchanged** (e.g. *76 unchanged*) and the source-HTML
  line says **"identical to the import"** — i.e. nothing new to adopt.
- **Watch for this:** your manual edit from step 3 now shows as **Updated** (not *Edited*), with a `→ NEW`
  default. That means applying it would take the bulletin's version and **drop your marker**. Click
  **Keep current** to preserve your edit. (After you apply, your edit gets folded into the baseline, so the
  next run can't tell "your edit" apart from "what was generated".)
- **Tell us:** does it make sense that a re-run *offers to revert* your local edit (default `→ NEW`), or would
  you expect your edits to always be protected (default keep-yours)? This is the single most important thing
  to react to.

---

## Please tell us (the important questions)

1. **Workflow fit.** Does "import once, then re-import as the bulletin changes" match how you actually work on a
   service? What's the one thing that still forces you to re-import from scratch?
2. **Diff window.** Are the **BASE / CUR / NEW hunk picks** and the merge result usable, or too detailed for the
   decisions you actually make? What would you cut or surface differently?
3. **Defaults.** Is **REMOVED = remove-from-project-by-default** the right default (you can keep any of them)? Is
   **UPDATED = adopt-new-by-default** right? Where would you change a default?
4. **Protecting your edits (important).** In step 8, your local edit re-appeared as *Updated* with a `→ NEW`
   default — meaning a re-run **offers to drop your edit** unless you pick "Keep current." Is that acceptable, or
   should elements you hand-tuned always default to *keep yours* (even after a re-baseline)? This is the single
   most important thing to react to.
5. **Assets.** Is "added / replaced, orphans **reported only** (never auto-deleted)" the level of safety you want?
6. **Safety feel.** Does the two-step confirm + backup + **Undo** feel safe enough to run on a live project? What
   would make you trust it more (or less)?
7. **Anything that felt confusing, risky, or missing** — including anything that surprised you.

## If something breaks

- **Screenshot** the window (including its title bar) and note which step it was.
- The **result window's backup path** is the undo point — note it down.
- Tell us the **build** (it's **2.2.0.1-Experimental**) and the **menu path** you used.
