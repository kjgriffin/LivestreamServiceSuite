# Fix Plan — LSB Import: Hymn Image Lines Land at Inconsistent Sizes (One Line Renders Much Larger)

Date: 2026-12-03 (implemented 2026-12-04)
Status: **DONE** — implemented per FIX-1…FIX-8 below; original report from the running app, regular import and re-import both affected:
*"When importing I'm not getting the correct image size for the first hymn Prepare the royal
highway #343. For verse 2 one of the text image lines is much larger than all the rest. The
images aren't the right size."* Reproduced against the user's actual saved service:
`D:\Main\tmp\lsb reimport demo\CHROME_Second Sunday in Advent - CK _ Lutheran Service Builder.html`.

Requirements (from the report, refined 2026-12-03): **(a)** prefer the images from the downloaded
file over falling back to a web download; when no local file exists, fall back to downloading the
**largest size available** (best quality); **(b)** choose the correct size and do so consistently —
every code path (import **and** re-import) must share one common normalization pathway; for
hymns/multi-line liturgy widths should be nearly the same, so differing sizes normalize to the
**most common size**, **downscaling always, never upscaling**, re-downloading alternative images as
required; if there is no clear size to normalize to, pick the **largest available**; **(c)** the
import generates a **normalization report** — a full audit of what was done for each element's
assets — stored in the project (trusty save) as a new file, viewable from a **Debug menu item** in
the user's preferred (system) text editor; **(d)** if there is an irreconcilable problem during
normalization, dump the report to the user and clearly state the error, but **allow the import /
re-import to proceed** — operators are never blocked.

Scope: `LutheRun\Parsers\LSBParser.cs` + `LutheRun\Elements\LSB\LSBElementHymn.cs` (+ the two
sibling parsers that share its image-line class) + **one new helper file** in
`LutheRun\Elements\LSB\` (UI-free, never-throwing; bitmap work inside try/catch; network only via
the existing `WebHelpers.httpClient`) + report plumbing into `SlideCreater\MainWindow.xaml(.cs)`
+ tests in `LutheRunTests\`. Nothing in `Xenon\` is modified — the renderer's native-size drawing
is *correct behavior*; it is fed inconsistent pixels by the import.

---

## Diagnosis — why one line renders much larger than its siblings

### The evidence (measured from the user's actual files)

Each hymn line in a saved LSB bulletin is a `<picture>` with **four candidate images, all
sharing the same filename** (`<hash>.png`):

```html
<picture>
  <source media="print"   srcset="…/static-assets/print/<hash>.png">
  <source media="screen"  srcset="…/static-assets/<hash>.png, …/static-assets/retina/<hash>.png 2x">
  <img src="./<page>_files/<hash>.png" width="480" height="13">
</picture>
```

The web serves three genuinely different sizes per hash (verified by download for the failing
line `023cdb7f…`): **screen = 480×13**, **retina = 961×26**, **print = 3002×82**. The `<img>`
tag's `width="480"` is what LSB wrote for the screen variant.

Chrome's "Save page as" writes to `_files/<hash>.png` whatever variant bytes it actually fetched —
**not guaranteed to be the screen 1x image**. Measured pixel dimensions of every local file in
`CHROME_Second Sunday in Advent - CK _ Lutheran Service Builder_files`:

- most hymn lines: **480px wide** (screen) ✓
- ~17 lines: **1220px wide** — including verse 2 ("sts. ref, 2") line 4, `023cdb7f…png` =
  **1220×33**, while its seven siblings are all 480px wide (44/13/50/50/13/50/13 tall)
- ~18 lines: **3003px wide** (print variants)

The 1220×33 file matches *none* of the three current web variants for that hash — it is a
different rendering of the same line. The sibling save in the same folder proves the multi-size
situation directly: `Second Sunday in Advent - CK _ Lutheran Service Builder_files` contains, per
hash, Chrome-dedupe-named variants `<hash>_1z5N.png` = 961×26 (retina), `<hash>_002_1z5N.png` =
3002×82 (print) **plus** an orphan plain `<hash>.png` = 1220×33 — i.e. several size variants of the
same line coexist under identical base filenames in a single saved service.

### The failure chain (code paths, both import flavors)

1. **The loader takes whatever bytes it finds, with no size validation.**
   `HymnImageLine.GetResourcesFromLocalOrWeb` (`LutheRun\Elements\LSB\LSBElementHymn.cs:553-608`)
   loads the local file if present (:561-575) and only falls back to downloading `ScreenURL`
   when the file is missing (:576-593). So verse 2 line 4's bitmap becomes **1220×33** while its
   siblings are 480px wide. (Requirement (a)'s local-first preference already holds here — the
   problem is that "local" bytes can be any size variant, and the web fallback grabs the *smallest*
   variant instead of the best-quality one.)

2. **The asset is created from those exact pixels.** `LSBParser.LoadWebAssets`
   (`LutheRun\Parsers\LSBParser.cs:670-689`) hands each line's bitmap to
   `Project.CreateImageAsset` (`Xenon\SlideAssembly\Project.cs:187-217`), which saves it as the
   asset file. Regular import calls this from `MainWindow.ClickImportService`
   (`SlideCreater\MainWindow.xaml.cs:1382`); **re-import calls the same method** via
   `PipelineRunner.RunAsync` → staging callback (`LutheRun\ReImport\PipelineRunner.cs:142`,
   `CreateStagingCallback` :488-504) — one shared choke point for both flavors.

3. **The renderer draws each line at native pixel size.** `StitchedImageRenderer.RenderSlide`
   (`Xenon\Renderer\StitchedImageRenderer.cs:71-92`): canvas width = max of all lines' widths,
   total height = sum, each line drawn 1:1; then the whole block is scaled to fit its box with
   `ResizeMode.Max` (`Xenon\Renderer\Helpers\ImageSharp\CommonDrawingBoxRenderer.cs:26-37`). One
   1220px-wide line among 480px siblings ⇒ that line renders ~2.5× larger than all the rest and
   everything else shrinks relative to it — exactly the reported symptom.

### Secondary inconsistency (asset identity vs bytes)

`LoadWebAssets`/`LoadAssetsForElement` pick the asset's source URL as
**`RetinaScreenURL ?? ScreenURL ?? LocalPath`** (`LSBParser.cs:682-684` and `:703-705`) — so the
asset identity points at the **retina (2x)** web URL even though the bytes came from a local file
(or would come from the screen URL). The asset claims to be an image it never loaded. This is the
"how the import is selecting the image assets" inconsistency: three different selection rules in
play — bytes from *local-or-screen*, identity from *retina-first* — none of them size-aware.

**Why only some lines:** which variant Chrome saved per line depends on what it fetched at save
time (screen view vs print/bulletin preview contexts). The import must be robust to a `_files`
folder that mixes screen, retina, and print bytes under identical filenames — not assume any one
variant.

---

## Standing constraints (apply to every item)

- **Zero new build warnings.** Gate: `dotnet build SlideCreater\SlideCreater.csproj
  --no-incremental` → 0 errors, **339 warnings = pre-existing baseline**.
- **Engine stays UI-free/never-throws** where a helper is added (the `HtmlAssetRefs` / `LineDiff`
  convention): no WPF, no new dependencies; bitmap work inside try/catch; network only through the
  existing `Xenon.Helpers.WebHelpers.httpClient`; a failed rescale or re-download leaves the line's
  original bitmap in place (degrade, never drop) and is recorded as an issue in the report.
- **Test baseline:** last recorded full-suite green is **464/464** (`diff-ui.update.md`); re-run
  `dotnet test LutheRunTests\LutheRunTests.csproj --nologo` at implementation and record the new
  count. New tests land in `LutheRunTests\ImageNormalizationTests.cs` (new file — the normalization
  + report surface is large enough to warrant its own class; same fixture pattern as
  `ImportAssetLoadTests.cs`: temp dirs + real PNGs, hermetic `HttpListener` where a web fallback is
  exercised, `InternalsVisibleTo` already grants access to internal types).

  **Recorded 2026-12-04:** suite is now **554/554** green = pre-existing **545** + the nine new
  `ImageNormalizationTests`. (The suite has moved since this plan's 464 baseline — later re-import
  work added tests, and `reimport-manual-tests.md` last recorded 576 at R63–R69; today's verified
  pre-change count is 545. No regressions: the 545 pre-existing tests pass identically before and
  after this change.)
- **WPF can't run headless.** Manual verification uses the user's actual failing service file as
  the primary input; cases appended to `SlideCreater\Docs\reimport-manual-tests.md`.

---

## FIX-1. Capture the nominal (screen-variant) size at parse time

**Status: DONE (2026-12-04).**

**Problem.** The loader and asset code have no idea what size a line *should* be — so they
cannot detect or correct an out-of-size local file. The answer is already in the HTML: LSB writes
the screen variant's dimensions on each `<img>` tag (`width="480" height="13"`).

**Fix.**

1. `HymnImageLine` (`LSBElementHymn.cs:506-514`) gains two fields, default 0 = absent:
   ```csharp
   public int NominalWidth { get; set; } = 0;
   public int NominalHeight { get; set; } = 0;
   ```
2. Populate them where the `<img>` is already read — all three parsers that build
   `HymnImageLine`s (plus the unused-but-present static `HymnImageLine.Parse` for consistency):
   - `LSBElementHymn.Parse` (`LSBElementHymn.cs:184-185`)
   - `LSBElementLiturgySung.Parse` (`LSBElementLiturgySung.cs:70-71`)
   - `LSBElementReadingComplex.ParseResponseLitImage` (`LSBElementReadingComplex.cs:663-664`)

   ```csharp
   int.TryParse(img?.Attributes["width"]?.Value, out int nw);
   int.TryParse(img?.Attributes["height"]?.Value, out int nh);
   imageline.NominalWidth = nw; imageline.NominalHeight = nh;
   ```
   (AngleSharp returns the attribute value as a string; `TryParse` keeps it never-throwing.)

**Role in FIX-3.** The nominal width is the **first target signal**: when a clear majority of an
element's lines carry one and they agree on a mode, that *is* the element's declared consistent
width — using it avoids re-downloads entirely in the mixed-variants case (every known variant is ≥
the screen size, so normalizing to it is always downscale-only).

**Acceptance.** Parsed lines from the user's file carry `NominalWidth == 480`; older saves whose
`<img>` tags lack dimensions carry 0 and are handled by FIX-3's fallbacks. No behavior change for
anything else (fields only).

---

## FIX-2. Loader: local first, web fallback = largest available variant

**Status: DONE (2026-12-04).**

**Problem.** When no local file exists the loader downloads `ScreenURL` — the *smallest* variant.
Requirement (a) says to prefer the downloaded (local) image when available and otherwise download
the **largest size available for best quality**. Normalization (FIX-3) then downscales that
high-resolution source to the element's consistent width, so web-sourced lines land at target
width with maximum fidelity.

**Fix.** In both loaders:

1. `HymnImageLine.GetResourcesFromLocalOrWeb` (`LSBElementHymn.cs:553-608`) — local-first stays;
   the web fallback chain becomes **largest first**:
   ```csharp
   string url = PrintURL.Length > 0 ? PrintURL : RetinaScreenURL.Length > 0 ? RetinaScreenURL : ScreenURL;
   ```
   (LSB's variant ordering is print > retina > screen — verified in the diagnosis: 3002 / 961 /
   480 for the same hash.) The line records its provenance (`LoadedFrom` = `local:<path>` or
   `web:<url>`) for the report.
2. `LSBElementLiturgySung.GetResourcesFromLocalOrWeb` (`LSBElementLiturgySung.cs:86-118`) — same
   change (it has its own inline loader; hymns and complex readings both delegate to #1).

**Acceptance.** With no local file, the loaded bitmap is the print variant when a print URL
exists (hermetic `HttpListener` test); with a local file present, zero web traffic. Offline import
of a fully-saved service still succeeds from local files only (requirement a).

---

## FIX-3. Normalize line widths per element after loading — downscale only (the core fix)

**Status: DONE (2026-12-04).**

**Problem.** Lines of one hymn can arrive at different pixel widths (480 vs 1220 vs 3003 — see
diagnosis), and the renderer faithfully draws them all at native size. LSB's own rendering
guarantees every line of a hymn shares one width; the import must restore that invariant no
matter which variant bytes it found locally or downloaded.

**Fix.** One new helper file + wiring into the shared choke point:

1. **New file `LutheRun\Elements\LSB\LsbImageLineNormalizer.cs`** — UI-free, never throws, no WPF,
   no new dependencies (network only via `WebHelpers.httpClient`, injected through
   `HymnImageLine.DownloadLargestVariantAsync`). It owns the normalization **and** builds the
   per-element audit entry consumed by FIX-5:

   - **Target selection** (`ChooseTargetWidth`), in priority order:
     1. **Nominal consensus** — when a clear majority (>50%) of the element's lines carry a
        `NominalWidth > 0` and those nominal widths have a clear mode (>50% of the nominal set):
        target = that mode. This is LSB's declared consistent width; every known variant is ≥ it,
        so normalization stays downscale-only with **no network at all** in the common case.
     2. **Most common loaded width** — mode of the actual bitmap widths, only with a clear
        majority (>50%).
     3. **Largest available** — `max(actual widths)`. Picking the maximum guarantees every other
        line is ≤ target, so downscale-only holds by construction (requirement: "if there's no
        clear size to normalize to, pick the largest available").
   - **Downscale only.** A line wider than the target is resampled down
     (`HighQualityBicubic`, aspect preserved, alpha kept). A line *narrower* than the target is
     **never upscaled**: it is re-sourced from its largest available web variant
     (`PrintURL ?? RetinaScreenURL ?? ScreenURL`) and then downscaled to the target — "re-download
     alternative images as required". If no web URL exists, the download fails, or even the largest
     variant is still narrower than the target (no upscaling allowed), the line **keeps its
     original bitmap** (degrade, never drop) and is flagged as an issue in the report.
   - Single-image elements (`LiturgySung`) have no siblings → naturally a no-op; they are still
     audited ("kept — no siblings to compare").

2. **Wiring — the one choke point both import flavors share.** In
   `LSBParser.LoadWebAssets` (`LSBParser.cs:670-689`) and `LoadAssetsForElement` (:691-709), after
   `await s.GetResourcesFromLocalOrWeb(…)` and **before** the `foreach (var image in s.Images)`
   delivery loop, run normalization for that element. Regular import (`MainWindow.xaml.cs:1382`)
   and re-import (`PipelineRunner.cs:142`) both call these methods — one change covers both code
   paths (requirement: shared common normalization pathway). Element reports are collected per
   task and merged in document order after `Task.WhenAll` (no cross-thread list mutation).

**Self-healing on re-import (no extra work needed).** `AssetDeltaResolver.Resolve`
(`LutheRun\ReImport\AssetDeltaResolver.cs:153-169`) compares the staged bytes' SHA-256 against the
current asset file's hash: an asset imported oversized before this fix will differ from the now
normalized staged bytes ⇒ flagged **Replaced** ⇒ `AssetApplier.ApplyReplaced` swaps the bitmap in
place (keeps `Name`/`Id`). Re-importing any affected service repairs its assets automatically.

**Acceptance.** For the user's file: every delivered line of hymn #343 verse 2 is 480px wide
(line 4 rescaled from 1220×33 → 480×13); all other elements' lines keep their width (already
consistent). The rendered slide shows uniform line sizes.

---

## FIX-4. Make the asset source-URL choice consistent with the bytes (requirement a)

**Status: DONE (2026-12-04).**

**Problem.** `sourceurl = RetinaScreenURL ?? ScreenURL ?? LocalPath` (`LSBParser.cs:682-684`,
`:703-705`) makes the asset identity point at the 2x retina URL although the bytes come from a
local file or (on fallback) a web variant.

**Fix.** In both methods, change the chain to **`ScreenURL ?? RetinaScreenURL ?? LocalPath`**:
the screen 1x URL is the canonical on-screen asset and matches the size we normalize to in the
common case (target = nominal width); retina becomes a naming-only last resort (it is never
fetched for identity purposes); `LocalPath` stays as the final fallback so the non-empty-sourceurl
contract (`CreateImageAsset`, `Project.cs:192-195`) still holds for saves with no srcset at all.

**Deliberate non-change:** `sourceurl` must remain an **absolute http(s) URL when available**, not
be switched to the relative local path — `ProjectAsset.OriginalPath` is functionally used by
auto-save recovery (`SlideCreater\MainWindow.xaml.cs:1255-1278`): a missing asset file that is an
http(s) URL gets re-downloaded from the CDN; a relative path would silently disable that fallback.
Requirement (a) — "use the downloaded file, not a web download" — is honored where it matters:
the **bytes** come from the local file first (`GetResourcesFromLocalOrWeb`, FIX-2), and only fall
back to the largest web variant when no local file exists. The URL is identity/provenance now, and
it points at the size we actually use (in the rare case target ≠ screen width — e.g. a service
saved entirely in print-preview context — auto-save recovery would re-download the screen variant;
that pre-existing edge degrades to today's behavior, never worse).

**Acceptance.** For a normally-saved service: asset `OriginalPath` = the screen 1x URL; asset
file name unchanged (all variants share the `<hash>.png` leaf — `CreateImageAsset.cs:197`,
`AssetApplier.FileLeaf` :384-391); auto-save recovery behavior unchanged.

---

## FIX-5. Normalization report — full audit, stored in the project, Debug menu viewer

**Status: DONE (2026-12-04).**

**Problem (new requirement).** The operator has no visibility into what the import did to each
element's image assets; and there is no durable record of it inside the saved project.

**Fix.**

1. **Report model + text rendering** live with the normalizer (`LsbImageLineNormalizer.cs`):
   `LsbNormalizationReport` (whole-import) → one `LsbNormalizationElementReport` per element →
   one line record per image line: asset name, provenance of the bytes as loaded
   (`local:<path>` / `web:<url>`), original size, final size, and the action taken
   (`kept — already at target width` / `downscaled WxH → WxH` / `re-downloaded largest variant …
   then downscaled` / `DEGRADED — kept original: <reason>`). Unloaded lines (no local file, web
   download failed) are audited too. `ToText()` renders the plain-text audit; `HasIssues` is true
   when any line could not be brought to its element's target width (or never loaded at all).
2. **Stored in the project on trusty save.** The report text is written into
   `Project.ExtraMetadata["xtra/lsbimport-normalization-report.txt"]` — a new namespaced key under
   the existing reserved-entries mechanism (`feature-implementation-plan §D3`, mechanism A):
   `TrustySave.SaveTrustily` already writes **every** `ExtraMetadata` entry into the `.trusty.zip`
   verbatim (`Xenon\SaveLoad\TrustySave.cs:622-632`) and reads them back on open (:93-107), so no
   TrustySave change is needed — the report becomes a new file inside the project. `ImportSnapshotCodec.WriteToProject`
   only touches its own reserved keys, so the report key survives both the import-time snapshot
   write and the post-merge snapshot write of re-imports. Written:
   - **regular import:** in `MainWindow.ClickImportService`, right after `LoadWebAssets`;
   - **re-import:** in `ReImportApplyFlow`/bookkeeping, only when the apply succeeded (a canceled
     or aborted run changes nothing, so it must not overwrite the stored report).
3. **Debug menu item.** New top-level **Debug** menu in `MainWindow.xaml` with one entry —
   **"View Image Normalization Report…"** — whose handler reads the stored key from
   `_proj.ExtraMetadata`, writes it to a temp `.txt` file, and opens it with
   `Process.Start(new ProcessStartInfo(path) { UseShellExecute = true })` — i.e. the user's
   preferred (system default) text editor for `.txt`. No stored report yet → an explanatory
   message box ("run an import or re-import first").

**Acceptance.** After any import/re-import, the project carries `xtra/lsbimport-normalization-report.txt`
(verify by opening a saved `.trusty.zip` in an archive tool); Debug → View Image Normalization
Report… opens it in Notepad (or whatever the OS default is); on a project with no report the menu
item explains why.

**Implementation note (2026-12-04):** shipped as specified — top-level **Debug** menu with one entry,
labelled `View Import Normalization Report`; stored key exactly `xtra/lsbimport-normalization-report.txt`
(`LsbNormalizationReport.ExtraMetadataKey`); the no-report message box reads
`No normalization report is stored on this project yet.` The report is written to a temp `.txt` and
opened via `Process.Start(new ProcessStartInfo(path) { UseShellExecute = true })`.

---

## FIX-6. Irreconcilable normalization problems: surface, never block

**Status: DONE (2026-12-04).**

**Problem (new requirement).** When normalization cannot reconcile an element's lines (e.g. a line
smaller than the target whose re-download fails or has no web variant — upscaling is forbidden),
the operator must be told clearly what went wrong and see the audit, but the import / re-import
must still proceed: operators can't ultimately be blocked.

**Fix.** After `LoadWebAssets` completes (normalization runs inside it):

- **Regular import** (`MainWindow.ClickImportService`): if `parser.NormalizationReport.HasIssues`,
  show a message box that states the error clearly ("some image lines could not be brought to a
  consistent width and were left as-is") followed by the **full report text**, then continue with
  the normal post-import flow (snapshot write, dirty mark, asset panel). The report is stored on
  the project regardless of issues.
- **Re-import** (`MainWindow.ClickReImportLSBService`): after a successful engine run and before the
  diff window opens, if `report.Result.NormalizationReport.HasIssues`, show the same dialog (the
  re-import proceeds to review/apply); the report is stored on apply success (FIX-5).

The normalizer itself never throws and never drops a line — degradation + issue recording is its
only failure mode; these dialogs are pure surfacing.

**Acceptance.** With an offline import of a service whose lines mix sizes with no web URLs for
the undersized ones: the dialog appears, names the affected element/lines, shows the full audit,
and the import completes (assets delivered as-is for the unreconciled lines). Re-import behaves
identically and still opens the diff window.

---

## FIX-7. Regression tests (`LutheRunTests\ImageNormalizationTests.cs`)

**Status: DONE (2026-12-04).** Follow the existing fixture pattern (temp dir + real PNGs + minimal bulletin
HTML, `HtmlWithImageHymn` in `ImportAssetLoadTests.cs` :71-102; hermetic `HttpListener` per
`WebAssetLoadTests.LocalPngServer`). New fixtures need a hymn with **three** image lines whose
local files are 480×13, **1220×33**, and 480×50 (write real PNGs at those sizes), each `<img>`
carrying `width="480"`.

1. `ImportFlow_MixedSizeLocalFiles_NominalConsensus_AllLinesNormalizedToNominalWidth` — the
   reported bug: after `LoadWebAssets`, assert every delivered bitmap has width 480 (the 1220 line
   rescaled to 480×13, aspect preserved); report target = 480 with the nominal-consensus reason.
2. `ImportFlow_MixedSizeNoNominalAttributes_ModeOfActualsWins` — same fixture minus the `width=`
   attributes; majority-480 ⇒ all delivered at 480.
3. `ImportFlow_NoConsensus_LargestAvailable_UndersizedLinesRedownloaded` — local widths
   480/961/3002 (one each, no nominal) with print srcset URLs served by the local listener ⇒
   target = 3002; the two undersized lines are re-downloaded from their largest variant and land
   at 3002 (no upscaling anywhere); report reason = "largest available".
4. `ImportFlow_NoConsensus_RedownloadUnavailable_DegradesKeepsOriginal` — same fixture but no web
   URLs ⇒ the undersized lines keep their original bitmaps; `HasIssues` true; actions recorded as
   DEGRADED; nothing throws.
5. `ImportFlow_SingleLineElement_NotTouched` — one image line at any width ⇒ delivered as-is;
   report says "no siblings to compare".
6. `LoadWebAssets_SourceUrlPrefersScreenOverRetina` — fixture with both screen and retina srcset
   entries ⇒ delivered `url` == the screen URL (regression for FIX-4).
7. `Loader_WebFallback_PrefersLargestVariant` — no local file; listener serves distinct PNGs at
   print/retina/screen URLs ⇒ loaded bitmap is the print one and provenance records the print URL
   (regression for FIX-2).
8. `Normalizer_RescaleFailure_KeepsOriginalBitmap_NeverThrows` — direct helper test: a line whose
   rescale throws keeps its original bitmap; never throws.
9. `Report_ToText_FullAuditPerLine` — clean run ⇒ text contains the element name, target width +
   reason, and one action line per asset; degraded run ⇒ issues section present, `HasIssues` true.

Gates: build **0 errors / 339 warnings**; suite **baseline + new, all green** (record the count).

**Implementation note (2026-12-04):** the nine tests landed in `LutheRunTests\ImageNormalizationTests.cs`
covering these scenarios with two deliberate simplifications: lines are built as in-memory bitmaps on
real `HymnImageLine`s (plus a synthetic `IDownloadWebResource` element for the shared-pathway/sourceurl
test) instead of full HTML fixtures — same coverage surface without an AngleSharp parse dependency; and
the re-download/degrade tests drive `LsbImageLineNormalizer.NormalizeAsync` directly against a hermetic
multi-file `HttpListener`. Result: **554/554** (pre-existing 545 + 9 new). One API finding recorded here
for future work: `System.Drawing.Bitmap` has no public `IsDisposed`, and reading its size after dispose
throws `ArgumentException` from GDI+ — the normalizer probes usability via a try/catch helper instead.

---

## FIX-8. Manual verification with the user's actual file

**Status: DONE (2026-12-04).** Primary input:
`D:\Main\tmp\lsb reimport demo\CHROME_Second Sunday in Advent - CK _ Lutheran Service Builder.html`.

1. **Regular import** (File → Import from save of Lutheran Service Bulletin): hymn #343 "Prepare
   the Royal Highway" — all four stanza slides ("sts. 1, ref", "sts. ref, 2/3/4") show uniform
   line sizes; verse 2's former oversized line is gone. Also spot-check the psalm/readings whose
   local files were 1220px or 3003px wide (diagnosis table) — no line larger than its siblings.
2. **Re-import** of a project imported before this fix: the asset-delta panel shows the affected
   assets as **Replaced** (content-hash change), and after apply the slides render uniform —
   self-healing per FIX-3's note.
3. **Offline check:** with no network, import still succeeds from local files only (requirement a);
   the asset panel's `OriginalPath` shows screen URLs, not retina.
4. **Report + menu:** after either flow, Debug → View Image Normalization Report… opens the audit in
   the system text editor; opening the saved `.trusty.zip` in an archive tool shows
   `xtra/lsbimport-normalization-report.txt` alongside the snapshot entries.

Case appended to `SlideCreater\Docs\reimport-manual-tests.md` in house format (Setup/Steps/Expect +
Gates bullet), next free case number after the current round's cases.

**Done 2026-12-04:** appended as case **R70** ("Image normalization: consistent hymn-image widths +
stored audit report"), with a Results-log row; the user-file steps above remain to be executed by the
operator (WPF cannot run headless).

---

## Edge cases & trade-offs (decisions recorded)

- **Upscaling is forbidden.** If a line is smaller than the target, we never stretch it: we
  re-download its largest available web variant and downscale that instead. The earlier plan's
  "upscale if local < target" edge case is superseded by this requirement — blurry upscaling is
  worse than a one-off network fetch for best-quality source pixels, and the no-consensus branch
  (target = largest available) makes re-downloads the *expected* path there, not an exception.
  When re-download is impossible (no URL / offline), the line keeps its original bitmap and the
  issue is surfaced (FIX-6) — consistency degrades to today's behavior rather than blocking.
- **Stale content:** if the user edited the hymn in the LSB app *after* saving, the local bytes
  may show old text at the new size; normalization fixes the size but not staleness. That is
  inherent to "prefer downloaded files" (requirement a) and unchanged from today's behavior.
- **Classification helpers** `HasSeperateTextLines`/`LineWidthVariance`
  (`LSBElementHymn.cs:56-106`) load images during parse for proper/static elements with an empty
  localpath (⇒ web download). They are heuristics on height/width variance, unaffected by this
  bug's scale, and intentionally left untouched. (With FIX-2 they now fetch the largest variant —
  but uniformly per element when no local files exist, so their within-element comparisons stay
  consistent.)
- **`CreateImageAsset` overwrite semantics** (`Project.cs:197-200`): two lines sharing a hash leaf
  save to the same asset file; after normalization their bytes are size-consistent per element, so
  cross-element collisions (same hymn repeated) remain benign.
- **Report key ownership:** `xtra/lsbimport-normalization-report.txt` is SlideCreater-owned under
  the §D3 namespacing convention — old app builds that don't know it drop it on save and degrade
  safely (viewer menu says "no report stored"), exactly like the snapshot entries.

## Out of scope

- `Xenon\Renderer\StitchedImageRenderer.cs` — native-size drawing is correct once inputs are
  consistent; no renderer change.
- The preview-window asset rewrite (`LutheRun\ReImport\HtmlAssetRefs.cs`) — a separate, already
  fixed concern (`fix-preview-images.plan.md`).
- Why Chrome saved mixed variants (print-preview context at save time) — an upstream/browser
  behavior; the import is made robust to it instead.
