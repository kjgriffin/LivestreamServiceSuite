# Re-import: unsaved source edits are not seen — bug report + fix scheme (for review)

Status: **implemented** in `MainWindow.xaml.cs` (`ClickReImportLSBService`) — see the
Implementation section below. Reported workflow problem: during a re-import, any changes made to
source code (in the open editor tabs) are not seen unless the project is first re-rendered. This
documents the traced cause, evaluates the proposed fix ("save any changes in the same manner as
render does as the first part of the re-import"), analyzes its implications, and considers
alternatives.

## Symptom

An operator edits source in an open editor tab (`main.xenon` or an aux file), then starts a
re-import without rendering (or saving) first:

- The three-way diff's CURRENT pane shows the **pre-edit** text — the edit is nowhere visible.
- The merge product is computed against that stale text, so **applying silently drops the unsaved
  edits**: `ProjectWriter.WriteBatch` writes the merged text into `_proj`, and the apply bookkeeping
  (`MarkDirty()` + `RefreshAllTextViews()`) then overwrites the open editor buffers with the merged
  text — the edit is gone from memory AND from the UI. Even Undo does not recover it (the pre-merge
  backup was captured from the same stale `_proj`).

The operator-discovered workaround — render first — works, which is why this reads as "the project
isn't saved until a render." That is half right: disk persistence of the project file IS deferred to
save/render. But the direct mechanism of THIS bug is in-memory staleness (below), and it is fixed by
the same step that makes rendering first work.

## Repro

1. Import an LSB service (or open a previously imported project — one with a stored snapshot).
2. Open `main.xenon` in the source tabs; make an identifiable edit (e.g. change a line of text).
   Do NOT render or save.
3. **File → Re-Import LSB Service…** and pick the same HTML file.
4. Observe: the CURRENT pane shows the pre-edit text; the edit is not in the diff at all.
5. Apply defaults/selection → the merged file lands without the edit, and the refreshed editor tab
   no longer contains it either.

## What actually happens (trace)

| # | Step | Where | Effect |
|---|------|-------|--------|
| 1 | Operator types in an editor tab | `SourceEditorTabManager.Editor_TextChanged` (`Controllers\SourceEditorTabManager.cs:333`) | fires `OnTextEditDiry` — a **dirty flag only**. The text stays in the AvalonEdit buffer; `_proj.SourceCode` / `_proj.ExtraSourceFiles` are NOT updated. |
| 2 | Buffer → project sync happens ONLY at: render (`MainWindow.xaml.cs:321`), TrustySave (`:2114`, "perhaps we should forcibly take the latest changes to the source"), and the non-aggressive autosave-JSON path (`:1141`) — all via `_editorTabManager.UpdateProjectSourceFromEditors()` | `SourceEditorTabManager.cs:178` (main → `SourceCode` :244, BMD → `SourceConfig` :247, CCU skipped by design :249–251, aux files → `ExtraSourceFiles` :262) | the only paths that materialize typed edits into `_proj`. **The re-import path has none of them.** |
| 3 | Re-import reads the CURRENT side from memory: `ResolveTargetText(targetFile)` (`MainWindow.xaml.cs:1852` → `_proj.SourceCode` :1856 / `_proj.ExtraSourceFiles` :1860) and the `currentAuxFiles` loop over `_proj.ExtraSourceFiles` (:1662–1674), passed to `LSBReImportEngine.RunAsync` (:1676–1688) | engine is project-blind by design (plan §D4) — it diffs exactly what the caller hands it | stale text in → stale diff out: BASE × **stale CURRENT** × NEW |
| 4 | Apply: `ProjectWriter.WriteBatch` writes merged texts into `_proj` — an **in-memory assignment only** ("persistence to disk is TrustySave's job on save", `LutheRun\ReImport\ProjectWriter.cs:104–109`) | glue adds `MarkDirty()` + `RefreshAllTextViews()` (`MainWindow.xaml.cs:1961–1962`) | merged text (without the unsynced edits) replaces `_proj` AND is pushed into the open editor buffers — the edit is clobbered in both places |
| 5 | Pre-merge backup captured from `_proj` at apply time (`CapturePreImportBackup`, :1536 → `PreImportBackupCodec.Capture(_proj, targetFile)` :1541) | in-memory capture + optional zip | the backup is stale too — Undo restores pre-edit state, not the operator's edits |

**Root cause:** editor buffers and `_proj` are two copies of the source text that only converge at
render/save; re-import reads `_proj` without converging them first. The disk-save deferral the
operator noticed is a separate (real) property of the app — the project file is written on explicit
save / close-save / autosave — but it is not what makes the diff stale.

## Why "render first" works

`RenderSlides` (`MainWindow.xaml.cs:321–331`) begins with exactly:

```csharp
_editorTabManager.UpdateProjectSourceFromEditors();   // buffers → _proj
TryAutoSave();                                        // recovery copy (aggressive mode: background trusty zip)
if (!m_agressive_autosave_enabled) { await TryFullAutoSave(); }  // non-aggressive: full autosave, awaited
```

After that, `_proj` carries the operator's edits, so a subsequent re-import reads current text. The
proposed fix is to give re-import this same prologue.

## Proposed fix (the suggestion): render-style sync + save as the first part of re-import

Insert in `ClickReImportLSBService`, after the file picker returns (:1638) and before the macros /
engine run — i.e. once the operator has committed to a run, but before any CURRENT-side read:

```csharp
// Re-import reads _proj as the CURRENT side; editor buffers only flow back at render/save
// (RenderSlides:321). Converge them first or the diff is computed against pre-edit text and an
// apply silently drops unsaved edits. Same sequence as RenderSlides:321-331.
_editorTabManager.UpdateProjectSourceFromEditors();
TryAutoSave();
if (!m_agressive_autosave_enabled)
{
    await TryFullAutoSave();
}
```

Optionally a status-bar sub-label ("Saving current state…") around the awaited save in
non-aggressive mode, where it can take seconds on large projects.

### Implications of this workflow (analyzed)

1. **Invariant safety.** Re-import's §D4 "never mutates the project" governs the engine and the
   pre-apply flow: nothing changes source content until Apply. The prologue does not change content —
   it materializes text the operator already typed into the canonical in-memory state, exactly as
   render / autosave / TrustySave already do. No new mutation surface.
2. **Dirty state unchanged.** Edits were already marked dirty when typed (`OnTextEditDiry`); syncing
   does not call `MarkDirty()` and does not clear it — `ProjectState` stays Dirty until a real save,
   same as after a render today (render also never flips to Saved).
3. **Autosave cost.** Aggressive mode (the default, `m_agressive_autosave_enabled = true`, :2235)
   fires the full trusty zip on a background task — identical to render, negligible. Non-aggressive
   mode awaits the full autosave on the UI thread before the engine starts — also identical to
   render's "always do it pre-render just to be safe." Bonus: the operator's edits get a crash-
   recovery copy even if they never render or save.
4. **Broken mid-edit code.** A half-typed line syncs into CURRENT and is diffed as-is; the engine
   treats current text opaquely, and the compile gate validates the merged output at apply time, so a
   broken merge is blocked there (R9). No new failure mode versus render, which also syncs-then-
   compiles without rolling back on failure.
5. **CCUConfig.json.** `UpdateProjectSourceFromEditors` skips CCU by design ("auto updated on its
   own"); re-import consumes only xenon source files — no effect.
6. **Files with no open tab.** Their text already lives in `_proj`; the sync is a no-op for them. The
   fix changes nothing for projects where everything was rendered/saved before editing (the common
   case) — it only closes the gap.
7. **Pre-merge backup becomes correct.** Captured from the synced `_proj` at apply time, the backup
   now includes the operator's edits — Undo/restore round-trips them instead of restoring stale text.
8. **Post-apply refresh no longer clobbers.** Because buffers == `_proj` when the run starts,
   `RefreshAllTextViews()` after Apply overwrites buffers with merged text that already contains the
   pre-re-import edits — nothing is lost in step 4 of the trace.

### Known gap: edits made DURING review (out of v1 scope)

The diff window opens non-modal and source tabs stay editable while reviewing. Edits typed after the
engine run are not in the report, and applying would still merge against pre-review text — the same
loss class through a narrower window. Syncing at apply time alone would NOT fix this (the backup
would be current but the merge product was computed from stale text) — it would only create false
reassurance. Follow-up candidates:

- **(a)** At apply, compare each open buffer against the CURRENT text captured for the run; if any
  differ, warn and offer to re-run the engine with the new texts (the report is stale by definition).
- **(b)** Disable the source tabs while the diff window is open (simplest; costs a little flexibility).
- **(c)** Re-sync + silently re-run at apply time (rejected: applying something different from what
  was reviewed is worse than warning).

### Alternatives considered

- **B — sync only, no save.** Just `UpdateProjectSourceFromEditors()` before the CURRENT-side reads.
  Fixes correctness with the smallest side-effect surface (no disk write, no latency) and keeps the
  "project isn't saved until render/save" semantics exactly as they are today. Loses the crash-
  recovery copy for edits made just before a re-import, and diverges from render's validated sequence.
  Acceptable variant if autosave cost is ever judged to matter; A is preferred because it mirrors a
  proven flow and hardens the unsaved-edits window generally.
- **C — live editor → project sync (debounced `TextChanged`).** Fixes this whole class of issue for
  every flow that reads `_proj` source, not just re-import. But per-keystroke full-text copies are
  expensive on large files, it changes dirty-state semantics, and the regression surface is broad.
  The right long-term architecture; not a v1 change.
- **D — prompt "you have unsaved edits — render first".** Puts the workaround knowledge on the
  operator, fixes nothing, and adds friction to every re-import. Rejected.

## Recommendation

**A (the suggested fix):** the render-style sync + save prologue at the start of `ClickReImportLSBService`,
exactly as sketched above. Small diff confined to `MainWindow.xaml.cs`; no engine change — the
pure/UI-free/never-throw constraints are untouched. Document the during-review gap as a known
limitation with follow-up (a) or (b); keep C as the long-term candidate.

## Implementation

Decisions made before implementing:

1. **During-review edits:** documented known limitation for v1 — no code change; follow-up
   candidates (a)/(b) stay on the table.
2. **Status-bar sub-label:** included — "Saving current state…" around the pre-run save, cleared
   before the engine's phase labels take over.
3. **Scope check:** confirmed by the operator — re-import is the only workflow that edits source and
   then acts without a render/save in between; no other flows need the prologue.
4. **Regular-import guard** (edits typed while an import runs): deferred to a follow-up using the
   same disable-tabs mechanism as during-review candidate (b).

The change: `ClickReImportLSBService` now runs, after the file picker and before any CURRENT-side
read (macros / engine run), exactly the RenderSlides:321–331 sequence —
`_editorTabManager.UpdateProjectSourceFromEditors()` + `TryAutoSave()` (+ awaited
`TryFullAutoSave()` in non-aggressive mode) — with the "Saving current state…" sub-label set around
the save and cleared before `ActionState = Building`.

Gates: build **0 errors / 339 warnings** (baseline); engine tests **528/528**. No engine change.
Manual case **R62** appended to `SlideCreater\Docs\reimport-manual-tests.md`.

## Manual verification

1. Import an LSB service; open `main.xenon` in the source tabs; make an identifiable edit; do NOT render or save.
2. Re-import the same HTML → the CURRENT pane shows the edit (before the fix it did not).
3. Apply defaults/selection → the merged file contains the edit where applicable, and the refreshed editor tab still shows it — nothing clobbered.
4. Undo the re-import → restores the pre-merge state INCLUDING the edit (the backup now captures it).
5. Cancel at the diff window → project byte-identical; the edit remains in both buffer and `_proj`; status bar returns to Ready.
6. No open tabs / no unsaved edits → behavior unchanged (sync is a no-op); the run proceeds exactly as before.
7. Non-aggressive autosave mode: a "Saving current state…" sub-label shows while the full autosave
   runs, then the engine's phase labels ("Re-import: Parsing…") take over; in default aggressive
   mode the label flashes briefly (background autosave) before the same handoff.

## Open questions — resolved as implemented

1. **During-review edits:** documented known limitation for v1 (no code change); follow-up
   candidates (a)/(b) remain on the table.
2. **Status-bar sub-label during the pre-run save:** included ("Saving current state…").
3. **Scope check:** confirmed — re-import is the only workflow that needs the prologue; no other
   flows rely on stale-then-render behavior.

## Related observations (same issue class, not part of this fix)

- **Regular import:** now that parse/compile run off the UI thread (responsive-statusbar.plan.md A+D),
  an operator could type in a source tab while an import is in flight; the import's final
  `_proj.SourceCode = parser.XenonText` + `RefreshAllTextViews()` would then clobber those edits. The
  window was narrower before (UI frozen during parse/compile) but this class of hazard deserves the
  same treatment — e.g. disable source tabs while an import runs, or re-sync after it completes.
- **Cross-flow elementID race:** regular import and re-import both reset `LSBParser`'s static
  counter; only re-import holds PipelineRunner's R7 lock (documented in responsive-statusbar.plan.md).
