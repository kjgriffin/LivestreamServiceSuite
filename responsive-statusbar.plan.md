# Responsive status bar during regular import — bug report + candidate fixes (for review)

Status: **plan only — no code change yet.** This documents the reported bug ("the main window's
status bar is not updated when starting a regular import") with the traced cause and candidate
solutions for your review. The re-import flow does NOT have this problem (W5.1, commit 436639e) —
regular import predates that mechanism and was never migrated to it.

## Symptom

Starting a **regular** import (`File → Import LSB Service`, `ClickImportService`) leaves the main
window's status bar stale for the entire parse/compile phase: between picking the file and
"Downloading resources…" appearing, the bar shows its pre-import state (e.g. blue "Ready"/empty)
and the window is unresponsive — often many seconds, longer on a slow or offline network. The user
suspects background work happens before the bar shows anything; that suspicion is correct (see
trace below).

## Repro

1. Open any project, click **Import LSB Service**, pick an `.html` service file with images.
2. Watch the status bar: it does not visibly change when the import starts; the window freezes;
   only after parse + serviceify + compile finish does it flip to orange "Downloading resources…".

## What actually happens (trace)

Entry point: `MainWindow.xaml.cs` → `ClickImportService` (~line 1311).

| # | Step | Where it runs | Status bar effect |
|---|------|---------------|-------------------|
| 0 | `await NewProject()` — save prompt if dirty, clear views, new `Project` | UI thread (dialogs yield; the rest is sync) | "New Project" / Ready |
| 1 | `OpenFileDialog` | modal dialog | unchanged while picking |
| 2 | `ActionState = ActionState.Building` → sets `tbActionStatus.Text = "Buildling…"` (note: typo), orange bar, shows `pbActionStatus` | UI thread — **setting the text does not force a paint**; WPF repaints only when the dispatcher yields | intended: "Buildling…" + progress bar |
| 3 | `await parser.ParseHTML(...)` — file read is async, but the DOM traversal (`ParseDOMElements` → `_ParseLSBServiceElement` per element) runs **synchronously on the UI thread** after the await (AngleSharp's `ParseDocumentAsync` may or may not offload the parse itself — to confirm; either way the traversal does not yield) | UI thread, CPU-bound | none painted — dispatcher never yields |
| 4 | `parser.Serviceify(options)` — normalize/filter/expand/infer elements | UI thread, CPU-bound | none |
| 5 | `parser.CompileToXenon()` — synchronous, and performs **blocking HTTP fetches via `.Result`** against online panel/season definitions (`LutheRun\Generators\XenonGenerator.cs:117,171,186`; HttpClient default timeout ≈ 100 s per request) | UI thread, network-bound | none — this is the biggest hidden cost; offline/slow network = long freeze while the bar still says (unpainted) "Buildling…" |
| 6 | `ActionState = ActionState.Downloading` → "Downloading resources…" | UI thread | first visible change of the whole run |
| 7 | `await parser.LoadWebAssets(...)` — genuinely async (`Task.WhenAll` over per-element downloads), so the dispatcher yields and the bar is live here | worker tasks + UI callbacks | live, but see #8 |
| 8 | `pbActionStatus.Value` is **never advanced anywhere** in this flow | — | the visible progress bar sits at 0 for its whole lifetime |

**Root cause:** everything between step 2 and step 6 runs on the UI thread without yielding to the
dispatcher, so (a) no repaint happens — the "Buildling…" text set before the freeze is never even
painted, and (b) there are no intermediate updates at all; the only visible transition lands at the
end of compile. The user therefore experiences: pick file → frozen window with stale bar → sudden
"Downloading resources…".

## Why re-import doesn't have this (the in-repo precedent)

W5.1 (`MainWindow.xaml.cs` ~1587–1624): `LSBReImportEngine.RunAsync` executes the pipeline on a
background task and reports phase labels through `Progress<string>` — "Parsing… / Serviceifying… /
Compiling… / LoadingAssets…" — which already lands on the UI thread (no Dispatcher needed). The bar
is accurate at every phase boundary and the window stays responsive. Regular import was written
before this mechanism and still does its pipeline inline on the UI thread.

## Candidate solutions (for review)

### A. Background pipeline + phase labels (the W5.1 pattern) — recommended target state

Run `ParseHTML → Serviceify → CompileToXenon` on a worker task (`Task.Run`) and report phases via
`Progress<string>` into `tbActionStatus`/`tbSubActionStatus` ("Import: Parsing… / Serviceifying… /
Compiling…" — plus optionally "Fetching panel definitions from web…" for step 5, since compile does
web fetches). The project mutation (`_proj.SourceCode = …`, `AddXenonFileToProj`,
`WriteImportSnapshot`, `ShowProjectAssets`) stays on the UI thread after the await, exactly as today.

- **Pros:** window responsive throughout; bar always accurate at phase boundaries; mirrors the
  validated re-import UX (R17); small surface area — mostly `MainWindow.xaml.cs`.
- **Cons / risks:** `LSBParser` is not designed for concurrent use (static `elementID` counter,
  mutable instance state) — safe only with one import at a time (disable the Import button while a
  run is in flight); `CompileToXenon`'s `.Result` fetches would block a thread-pool worker instead of
  the UI thread — acceptable interim, see C.

### B. Cooperative yields + finer labels (minimal-change stopgap)

Keep everything on the UI thread but insert `await Task.Yield()` / `Dispatcher.BeginInvoke` between
phases so pending paints flush before each heavy section, and add per-phase sub-status text.

- **Pros:** tiny diff; no threading risk at all.
- **Cons:** the window still freezes *within* each phase — labels are accurate only at boundaries;
  does not fix responsiveness during compile's web fetches on a slow/offline network.

### C. True async pipeline (larger refactor)

Make the engine genuinely async end-to-end: `await` the HttpClient calls in `XenonGenerator` instead
of `.Result`, and add per-element / per-asset progress callbacks so `pbActionStatus` actually
advances (e.g. "i/N assets").

- **Pros:** full responsiveness plus a real progress bar; no pool-thread blocking.
- **Cons:** touches LutheRun engine code shared with re-import — must preserve the pure/never-throw
  constraints (`PipelineRunner` shows how to do it within them); largest change of the three.

### D. Progress-bar wiring (orthogonal — pair with any of the above)

`pbActionStatus` is shown during Building/Downloading but its `Value` is never set in this flow.
Drive it from phase fractions or the asset-download completion count; at minimum, an indeterminate
animation while a phase runs so the bar visibly "does something".

## Recommendation

**A + D now** (mirrors W5.1, which you already validated for re-import), with **C as follow-up** if
compile-time web fetches remain the dominant cost; **B only** if A's threading risk is judged
unacceptable. While in there: fix the "Buildling…" typo and add an explicit
"Fetching panel definitions from web…" sub-label so offline/slow-network waits are explainable to
the user.

## Open questions (for you)

1. Is one-import-at-a-time acceptable — i.e. disable the Import button while a run is in flight?
   (Needed for A; re-import effectively has this already via its non-modal diff window flow.)
2. Should regular import show per-asset download progress ("i/N"), or phase labels only (parity with
   W5.1)?
3. Keep the current bar-color semantics (orange = working, green = done) as-is?
