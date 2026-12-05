# Fix Plan v2 — LSB Import: Keep High-Res Image Assets; Normalize Sizes ONCE at Render Time

Date: 2026-12-04 (plan, revised)
Status: **PLAN** — supersedes the import-time rescaling half of `fix-import-image-sizes.plan.md` (v1, implemented 2026-12-04). The v1 *diagnosis* and *reporting* stand; this plan changes where sizing happens and how lines are classified.

## Problem statement (from the user)

> "We've had a drop in output quality. Scaling png's (raster graphics) twice
> (once at import, another at render) is bad for quality. Can we come up with a way to
> maintain the fix (normalized sizes) without having to rescale multiple times?"

**Requirements:**
- **(R1)** No double rescaling of image assets.
- **(R2)** A single resizing pass, performed **at render time**, where the final layout size is known.
- **(R3)** The normalization feature keeps its purpose — related images (one hymn / one liturgy) must
  render at correct relative sizes to each other — but import must **not** arrive at a final size:
  assets may be used in multiple layouts, so the end target size is unknowable at import and must not
  be attempted. Instead import should (a) identify the normalization sizes required and record them as
  **metadata piped through the render pipeline**, and (b) procure the **highest-resolution copies** of all
  images: prefer a downloaded variant over the local copy **when the downloaded option is larger**; accept
  additional network traffic; offline imports fall back to local copies (quality hit accepted — other parts
  of import already require network).
- **(R4)** The workflow triggers on **both import and re-import**, exactly like v1.
- **(R5, added 2026-12-04)** With high-res assets on disk, the compile-time **music-vs-text line heuristic**
  (hardcoded pixel-height thresholds) must be replaced by a **normalized-size-aware algorithm comparing
  relative sizes**, and designed so it can later be exposed as a configurable import/re-import setting.

## Diagnosis — where the two resamples happen today (v1 behavior)

Both resamples are real and both hit the same pixels:

1. **Import-time resample.** `LsbImageLineNormalizer.NormalizeAsync`
   (`LutheRun\Elements\LSB\LsbImageLineNormalizer.cs:159-299`) downscales every line wider than the
   element's target width to that width (GDI+ `HighQualityBicubic`, `RescaleToWidth` :341-365) and swaps
   the bitmap in place (`SwapBitmap` :385-393). The resized bytes are then saved as the asset file by
   `Project.CreateImageAsset` (`Xenon\SlideAssembly\Project.cs:187-217`) via the shared choke point
   `LSBParser.LoadAndNormalizeElementAsync` (`LutheRun\Parsers\LSBParser.cs:720-741`).

2. **Render-time resample.** `StitchedImageRenderer.RenderSlide`
   (`Xenon\Renderer\StitchedImageRenderer.cs:34-153`) loads each asset from disk at its (already
   downscaled) native size, stacks them 1:1 onto a canvas of max-width × total-height (:71-103), then
   `CommonDrawingBoxRenderer.Render` (`Xenon\Renderer\Helpers\ImageSharp\CommonDrawingBoxRenderer.cs:21-141`)
   resizes that whole canvas to fit the music box with `ResizeMode.Max` (:26-37).

So a 3002px-wide print line is resampled **twice**: 3002 → 480 at import, then 480 → display size at
render. Each resample loses fidelity; the second one works from already-degraded pixels. The v1 fix was
*correct for consistency* but destroyed quality that a single render-time pass could have preserved.

**Why the renderer can do it in one pass.** At render time the layout is resolved: `musicbox.Box` gives
the final target rectangle, and each line's normalization metadata (its nominal width) tells the renderer
how wide the line *should* be relative to its siblings. The effective scale for a line is therefore
known up front: `(nominalWidth / nativeWidth) × boxFitScale`. Drawing the high-res source directly at that
combined size is **one resample** from original quality — no intermediate 480px generation needed.

## Diagnosis — why the music/text heuristic breaks with high-res assets (R5)

The compiler classifies each line of a `#stitchedimage` block as music or text by its **on-disk pixel
height**: `> MinMusicHeight (95)` → music, `< MaxWordHeight (45)` → word, else "unconfident" and dropped
from the verse structure (`Xenon\Compiler\AST\XenonASTStitchedHymn.cs:325-357`; defaults at :35-36,
overridable via optional source-text params `minMusicHeight=`/`maxWordHeight=`, parsed at :100-118).

Those thresholds were calibrated on **v1's import-time-normalized** assets (~480px wide: text lines ~13px
tall, music lines ~50px tall — note the 50px case already lands in the old "unconfident" band). With v2's
high-res assets on disk (print variants: a text line is ~3002×82 → **82px tall**), every text line falls in
the [45,95] unconfident band and is silently dropped from collation; only >95px lines survive as music. Net
effect: virtually every hymn degenerates to the "undifferentiated image block" path — a total loss of verse
structure. The classifier must therefore work on **relative sizes that are invariant to procurement
resolution**, not absolute pixels.

## Standing constraints (apply to every work item)

- **Zero new build warnings.** Gate: `dotnet build SlideCreater\SlideCreater.csproj --no-incremental` →
  0 errors, **339 warnings = pre-existing baseline** (re-verify at implementation; the v1 plan recorded
  this as of 2026-12-04).
- **Engine stays UI-free / never-throws** where helpers are added: no WPF in `LutheRun`; bitmap work inside
  try/catch; network only through the existing `Xenon.Helpers.WebHelpers.httpClient`. A failed download, a
  parse failure of the metadata JSON, or an unclassifiable line degrades to *today's behavior* — never blocks,
  never drops an asset.
- **Test baseline:** last recorded full-suite green is **554/554** (`fix-import-image-sizes.plan.md` FIX-7 note);
  re-run `dotnet test LutheRunTests\LutheRunTests.csproj --nologo` at implementation and record the new count.
   _Recorded 2026-12-04 (implementation): **560/560** after RW-1/RW-2/RW-3 + test rewrites (+6: four RW-1e loader tests, two RW-7b metadata tests)._
   _Recorded 2026-12-04 (RW-7 complete): LutheRunTests **560/560**; SlideCreaterTests **38/38** (+20: fifteen `StitchedLineClassifierTests` + five `StitchedImageRendererNormalizationTests`).
  The nine existing `ImageNormalizationTests` (v1) assert import-time downscaled widths — they are **rewritten**,
  not deleted, to assert the v2 contract. New renderer/classifier tests land in `SlideCreaterTests\` (see RW-7).
- **WPF can't run headless.** Manual verification uses the user's actual failing service file as primary input;
  cases appended to `SlideCreater\Docs\reimport-manual-tests.md`.

## Design overview — data flow (v2)

```
IMPORT / RE-IMPORT (shared choke point: LSBParser.LoadAndNormalizeAsync, unchanged entry points)
│
├─ 1. PROCURE (RW-1, CHANGED): for each line — load local if it resolves; ALSO download the largest web
│     variant (print > retina > screen fallback chain) when a URL exists; keep whichever is LARGER by area
│     (tie → local). Offline / no URL / failed download → local copy only. Bytes kept AS-IS — no rescaling.
├─ 2. PLAN (RW-2, was "normalize"): same target-width selection as v1 (nominal <img> consensus → mode of
│     loaded widths → largest available). The result is NOT applied to the bitmaps — it is recorded:
│       • per-line audit record (report, human-readable)          [as in v1]
│       • assetName → nominalWidth map (machine metadata)         [NEW]
└─ 3. DELIVER (unchanged): high-res bytes + sourceurl + name → CreateImageAsset / staging callback.

PERSISTENCE (RW-3): Project.ExtraMetadata["xtra/lsbimport-image-normalization.json"] =
   {"format":1,"assets":{"name":480,...}} — written at the SAME two points as the v1 report: regular import
   (MainWindow :1387) and re-import apply success (:1845). TrustySave round-trips every xtra/* entry verbatim;
   old builds drop it safely.

COMPILE (RW-4): XenonASTStitchedHymn.Generate reads the JSON from project.ExtraMetadata, attaches each line's
   nominal width to its LSBImageResource, and classifies lines via a PLUGGABLE classifier (default: new
   relative-height algorithm; legacy absolute thresholds preserved for sources that set them). Warnings use
   nominal-aware sizes.

RENDER (RW-5): StitchedImageRenderer.RenderSlide — when every line of a block carries the same nominal width
   W: compute boxFitScale f = min(boxW/W, boxH/ΣnominalHeights) and draw each high-res line ONCE at combined
   scale f·(W/nativeWidth), onto an exact-box-size canvas; then the existing CommonDrawingBoxRenderer pass
   (identity resize + positioning + key inference). Any block without a consistent nominal width renders via
   the UNCHANGED legacy path.
```

**Backward compatibility.** Projects imported by v1 (assets already downscaled, no metadata JSON) take the
legacy render path — byte-identical to today's rendering. Re-importing such a project self-heals: staged
high-res bytes differ from the stored downscaled bytes ⇒ asset flagged **Replaced** (unchanged
`AssetDeltaResolver` hash logic), apply swaps in high-res bytes and writes fresh metadata.

## Decision points (recorded)

- **D1 — Procurement prefers the LARGER of local vs downloaded, by area.** For each line with a web URL:
  load the local file if it resolves AND download the largest web variant; keep whichever has the greater
  pixel area (`width × height`); on equal area keep local (deterministic). Area — not width — is the size
  proxy so a wider-but-shorter rendering can't outvote a genuinely higher-resolution one. No URL / offline /
  failed download → local copy only (quality hit accepted per user; other import steps already need network).
  This changes v1's "local first, web only when missing" rule — **accepted additional network traffic**.
  Consequences handled in RW-1: provenance recording for the report, offline latency mitigation (D2), and
  parse-time heuristics that share this loader (RW-1d).
- **D2 — Offline short-circuit (recommended; implement with D1).** The shared `WebHelpers.httpClient`
  retries transient errors AND 404s up to 3× with 1s/2s/4s waits (`Xenon\Helpers\WebHelpers.cs:57-62`) — so a
  failed download costs ~7+ seconds *per line*. Under D1, an offline import of a service with N image lines
  would otherwise burn ~N×(7–15)s before falling back to local copies. Mitigation: track consecutive hard
  failures (connection exceptions) within one import run; after K=3 consecutive, skip further download attempts
  for that run and use local copies immediately (reset the counter at parse start). Online behavior is
  unchanged (a single transient failure still retries via the policy). If rejected, D1 still works — just slow
  offline. **Default: implement.**
- **D3 — Metadata lives in `Project.ExtraMetadata`, not on `ProjectAsset`.** Same mechanism A namespacing as
  the v1 report and the import snapshot (`xtra/*` keys, TrustySave verbatim round-trip, drop-is-safe for old
  builds). No save-format change; no asset-manifest change. The renderer never sees `Project` — it receives
  the metadata already attached to slide data by the compiler (RW-4), so nothing in Xenon depends on
  LutheRun.
- **D4 — Metadata is a flat JSON map, versioned.** `{"format":1,"assets":{"<assetName>":<nominalWidth>}}`.
  Flat because both sides can use plain `Dictionary<string,int>` (Xenon already uses System.Text.Json).
  `format` guards future schema changes; any parse failure → empty dict → legacy rendering (never throws).
- **D5 — Every line of a normalized element gets metadata, including degraded lines.** If a line's procured
  bytes are smaller than the nominal width (re-source failed), it still carries the nominal width so its
  siblings stay consistent; the renderer draws such a line at native size × box-fit scale, centered in its
  slot — **never upscaled** (D6). Without metadata for that one line, the whole block would fall back to the
  legacy path and lose consistency for all seven good lines.
- **D6 — Never upscale, anywhere.** Import re-sources small lines from their largest web variant instead of
  stretching them (v1 rule preserved); the renderer draws undersized lines at native size centered rather
  than upscaling. Consistency degrades to v1's behavior for those lines; nothing is ever stretched.
- **D7 — The normalizer keeps its name and signature.** `LsbImageLineNormalizer.NormalizeAsync(string,
  IEnumerable<HymnImageLine>) → Task<LsbNormalizationElementReport>` is unchanged as a contract; what
  changes is that it no longer rescales bitmaps wider than the target and now emits per-line nominal-width
  metadata on the element report. The re-import staging path (`PipelineRunner.CreateStagingCallback`,
  `LutheRun\ReImport\PipelineRunner.cs:491-507`) and both parser entry points are untouched — R4 holds by
  construction (both flavors flow through `LoadAndNormalizeAsync`).
- **D8 — The relative classifier is the NEW DEFAULT; legacy thresholds remain an explicit opt-in.** Sources that
  set `minMusicHeight=`/`maxWordHeight=` today keep exactly the old absolute behavior (backward-compat escape
  hatch); an explicit `lineClassifier=relative|absolute` param forces either way. Defaulting to relative CHANGES
  rendering for some existing v1 projects: hymns whose music lines sit in the old [45,95]px band at nominal
  width (~50px — common!) previously rendered as undifferentiated blocks (music lines dropped as "unconfident");
  they now get proper verse structure. That is the intended quality improvement of R5; it is documented here,
  pinned by tests, and spot-checked in manual verification against the user's file.

---

## RW-1. Procurement — prefer the larger of local vs downloaded (D1)

**Files:** `LutheRun\Elements\LSB\LSBElementHymn.cs` (`HymnImageLine.GetResourcesFromLocalOrWeb`,
:574-635), `LutheRun\Elements\LSB\LSBElementLiturgySung.cs` (its inline loader, :90+ — v1's FIX-2 changed both;
keep them in lockstep).

### 1a. The procurement rule

In `HymnImageLine.GetResourcesFromLocalOrWeb(localpath)`:

```
1. Load local file if it resolves (existing ResolveLocalImageFile logic, :582-596). → localBmp
2. If LargestWebUrl is non-empty: download the largest variant with the existing print > retina > screen
   fallback chain (the inline fetch at :597-619 / DownloadLargestVariantAsync :643-662), honoring D2's
   offline short-circuit counter. → webBmp, webUrl
3. Choose:
   - both loaded  → keep the one with greater area (w×h); equal area → local
   - exactly one  → keep it
   - neither      → soft-fail as today (no bitmap)
4. Record LoadedFrom provenance for the report, e.g.:
   "local:<path>" / "web:<url>" / "local+web: kept larger — local <a>×<b> vs web <c>×<d> → <winner>"
```

Notes:
- Local is loaded first (fast; offline never blocks on a download that can't succeed before the local read).
- The comparison uses **area**, not width, so a wider-but-shorter rendering cannot outvote a higher-resolution
  one. All known variants of a line share similar aspect ratio, so area is a safe proxy for "more detail".
- `DownloadLargestVariantAsync` (used by the normalizer's re-source step) keeps its own semantics; D2's
  short-circuit counter applies to it too (a run that went offline mid-normalization shouldn't keep retrying).

### 1b. Offline short-circuit (D2)

A small static failure tracker (e.g., on `HymnImageLine` or a dedicated internal helper), reset at
`LSBParser.ParseHTML` start (`:106-123`, where `m_elementID = 0` already resets): count consecutive hard
failures (connection exceptions — NOT HTTP 4xx, which the policy already retries then surfaces); after K=3
consecutive, subsequent lines in this run skip the download attempt entirely and use local copies. Never throws;
a counter reset means a later online run behaves normally.

### 1c. Target-selection note (no code change)

`LsbImageLineNormalizer.ChooseTargetWidth` is unchanged, but its inputs shift distributionally: loaded widths are
now more uniform (all high-res when web is reachable). The nominal-consensus rule still fires first in the common
case (target = <img> width), so typical targets are unchanged. For elements without nominal attrs, target becomes
the mode/max of high-res widths (~3002) instead of mixed local sizes — self-consistent and visually equivalent
(all lines at that width ⇒ no per-line scaling needed; see RW-5). No code change required.

### 1d. Parse-time heuristics that share this loader (analysis + one fix)

`LSBElementHymn.HasSeperateTextLines` / `LineWidthVariance` (`LSBElementHymn.cs:56-106`) are called during
parse by `ParsePropperAsFullMusic` (`LSBParser.cs:567, 574`).

- **`HasSeperateTextLines` — no change needed.** It is called with the default `localpath=""`, so its local
  resolution is CWD-relative (almost never resolves) and it has already been downloading the largest web variant
  since v1's FIX-2 — D1 does not alter that path. Its absolute `Height < 45` check therefore behaves exactly as
  under current v1; left untouched deliberately.
- **`LineWidthVariance` — MUST be made resolution-invariant.** It is called with the real service directory, so
  under D1 it now sees high-res trimmed widths (~3002px scale) while its caller's threshold stays absolute
  (`variance > 10 * Lines`, `LSBParser.cs:575`) — a ~6× more likely misfire into the "lots of sung liturgy"
  parse path. Fix: normalize each trimmed width by its line's `NominalWidth` (>0) before accumulating variance,
  so values are in nominal-width units (the same scale v1 saw on disk, since v1 assets were downscaled to
  nominal). Lines without a nominal keep raw widths. Adjust the caller threshold proportionally and **pin with a
  unit test** that feeds synthetic v1-sized fixtures through both old and new formulas and asserts equivalent
  decisions (the constant is chosen so behavior matches under v1-era on-disk sizes).

### 1e. Tests for RW-1 (in `LutheRunTests\ImageNormalizationTests.cs`)

- `Loader_LocalSmaller_WebLarger_DownloadedWins` — local 480×13 + listener-served print 3002×82 → procured
  bitmap is the 3002 one; provenance records "web won".
- `Loader_LocalLarger_WebSmaller_LocalWins` — local area > served web variant → local kept, zero replacement.
- `Loader_EqualArea_LocalKept` — identical areas → deterministic local preference.
- `Loader_Offline_ShortCircuitAfterKFailures_UsesLocalCopies` — no server / dead port: first K lines attempt
  (and fail), the rest skip immediately; all lines end with their local bitmaps; import never throws.
- Existing `Loader_NoLocalFile_FallsBackToLargestVariantFirst` still passes unchanged (no local → download).

**Acceptance.** A service whose `_files` folder holds screen variants (480px) imports with **print-variant bytes
on disk** when the web is reachable; offline, it imports from local copies only and completes in bounded time
(short-circuit); every procured line's report provenance names the winner.

---

## RW-2. Normalizer becomes a planner — no import-time rescaling

**Files:** `LutheRun\Elements\LSB\LsbImageLineNormalizer.cs` (+ doc comments).

### 2a. Stop downsampling; keep the procured bytes

In `NormalizeAsync` (:159-299), replace the per-line action block:

- **`w == target`** → unchanged ("kept — already at nominal width").
- **`w > target`** → **delete the `RescaleToWidth` + `SwapBitmap` call.** Record the line as kept with its
  original size and the element's nominal width; action text:
  `"kept high-res {w}x{h} — nominal width {target} recorded for render-time sizing"`. No bitmap mutation.
- **`w < target`** → re-source from the largest web variant (existing `DownloadLargestVariantAsync` path,
  :237-283) but **drop the subsequent downscale**: if the downloaded variant is usable and ≥ target, swap it
  in as-is (`SwapBitmap`) with provenance `"web:<url> (re-sourced for normalization)"`, action text
  `"re-sourced largest variant ({dw}x{dh}) — kept as-is, nominal width {target} recorded"`; if the download
  fails or even the largest variant is < target, keep the original bitmap and flag `IsIssue` with a DEGRADED
  action (v1 wording retained). This preserves v1's "never upscale" procurement rule while removing the
  second resample.

### 2b. Emit per-line nominal-width metadata on the element report

- `LsbNormalizationElementReport` gains:
  ```csharp
  /// <summary>assetName → nominal width for every line of this element; empty when no normalization was computed.</summary>
  public Dictionary<string, int> NominalWidthByAsset { get; set; } = new();
  ```
- The normalizer populates it after `ChooseTargetWidth` succeeds (`target > 0`): one entry per **loaded**
  line (usable bitmap — lines that never loaded have no asset to size and are excluded), mapping
  `line.InferedName → target`. Single/zero-line elements keep an empty dict (no siblings, no normalization).

### 2c. Remove the now-dead rescaler

- Delete `RescaleToWidth` (:341-365) — import-time rescaling is exactly what this plan eliminates; the
  renderer does its own ImageSharp resize and needs no GDI+ helper from LutheRun. Keep `BitmapUsable`,
  `SwapBitmap`, `Mode`, `ChooseTargetWidth`. Update the class doc comment: the pathway now *plans* sizing
  (target selection + metadata) rather than performing it.

### 2d. Report records and text

- `LsbNormalizationLineRecord` gains `public int NominalWidth { get; set; }` (0 = none).
- `LsbNormalizationReport.ToText()` (:81-136): update the rule lines to state that lines are **not resized at
  import** — nominal widths are recorded as metadata and applied once at render time; per-line size line gains
  the nominal width when present (e.g. `(900x45, nominal 800) — kept high-res …`). `HasIssues`/`IssueCount`
  semantics unchanged.

**Acceptance.** For a mixed-size element (lines at 480 / 1220 / 3003 wide, nominal consensus 480): after
`NormalizeAsync`, all three bitmaps are **byte-identical to their inputs** (no resample happened), the report's
`NominalWidthByAsset` maps all three asset names → 480, and every line record carries `NominalWidth == 480`.

---

## RW-3. Metadata persistence — one JSON entry on the project

**Files:** `LutheRun\Elements\LSB\LsbImageLineNormalizer.cs` (serialize), `SlideCreater\MainWindow.xaml.cs`
(write points). No TrustySave change.

### 3a. Serialize helper

On `LsbNormalizationReport`:

```csharp
/// <summary>The reserved xtra/* key the machine-readable normalization metadata is stored under.</summary>
public const string MetadataExtraMetadataKey = "xtra/lsbimport-image-normalization.json";

/// <summary>{"format":1,"assets":{"<assetName>":<nominalWidth>,…}} — union over all elements' NominalWidthByAsset. Never throws; "" when nothing to record.</summary>
public string BuildMetadataJson() { /* try/catch → "" on any fault */ }
```

Compact JSON, no base64 (the base64 convention belongs to `ImportSnapshotCodec`, not a global rule — the v1
report is stored as plain text too). Empty/absent map ⇒ `{"format":1,"assets":{}}`.

### 3b. Write points — both import flavors, same two call sites as the v1 report

Extend `StoreNormalizationReport` (`MainWindow.xaml.cs:2028-2042`) so it writes **both** entries when
`report != null`:

```csharp
_proj.ExtraMetadata[LsbNormalizationReport.ExtraMetadataKey] = report.ToText();          // v1, unchanged
string metaJson = report.BuildMetadataJson();
if (!string.IsNullOrEmpty(metaJson))
    _proj.ExtraMetadata[LsbNormalizationReport.MetadataExtraMetadataKey] = metaJson;
```

- **Regular import:** `MainWindow.xaml.cs:1387` — already calls this method right after `LoadWebAssets`. ✓
- **Re-import apply success:** `MainWindow.xaml.cs:1845` (`result.Succeeded && report.Result != null`) — same
  call. A canceled/aborted run still writes nothing, exactly like the v1 report. ✓ R4 satisfied with zero new wiring.

### 3c. Round-trip & old-build safety (no code needed)

TrustySave writes every `ExtraMetadata` entry into the `.trusty.zip` verbatim (`Xenon\SaveLoad\TrustySave.cs:622-632`)
and reads them back on open (:93-107). Old app builds that don't know the key drop it on save — safe degradation,
identical to the v1 report's behavior.

**Acceptance.** After any import/re-import, `Project.ExtraMetadata` carries both keys; opening the saved
`.trusty.zip` in an archive tool shows `xtra/lsbimport-image-normalization.json`; a project saved by this build
reopens with the map intact (covered by RW-7 tests).

---

## RW-4. Compile-side plumbing + pluggable line classifier

**Files:** `Xenon\LayoutEngine\StitchedImageHymnStanza.cs` (`LSBImageResource`),
`Xenon\Compiler\AST\XenonASTStitchedHymn.cs`, **new** `Xenon\Compiler\AST\StitchedLineClassifier.cs`.

### 4a. Carry the nominal width on the line resource

`LSBImageResource` (:136-154) gains:

```csharp
/// <summary>Nominal (consistent) width for this line, from import-time normalization metadata. 0 = no normalization recorded.</summary>
public int NominalWidth { get; set; } = 0;
```

Public setter is deliberate (the compiler attaches it after construction); default 0 keeps every existing
constructor/call site behavior-identical.

### 4b. Parse the metadata once per Generate call

In `XenonASTStitchedHymn.Generate` (`:197`), right after the `ImageSizes` loop (:209-234):

```csharp
Dictionary<string, int> nominalByAsset = ReadNominalWidths(project);   // never throws; missing/corrupt → empty dict
```

`ReadNommalWidths` (new private static helper in the same file): reads `project.ExtraMetadata[<key>]`,
defensively parses `{"format":1,"assets":{…}}` with System.Text.Json (`JsonDocument`; Xenon already uses it),
accepts only positive ints, ignores unknown keys/entries, and returns an empty dict on any failure with a
`Debug.WriteLine`. The key string is duplicated here as a literal with a cross-reference comment to the
LutheRun constant (Xenon must not reference LutheRun).

### 4c. Attach at every resource construction site

Replace direct `new LSBImageResource(name, size)` constructions with a small instance helper that copies the
nominal width from `nominalByAsset`:

```csharp
LSBImageResource Res(string name, Size size) => new LSBImageResource(name, size) { NominalWidth = nominalByAsset.TryGetValue(name, out int nw) ? nw : 0 };
```

Sites: `:274` (StitchAll), `:340`/`:346` (music/text collation loop — resources flow into verses/refrains via
the ordering functions and must carry the width with them), `:409` (numverses==0 path), and
`BuildFromManualStitch` `:641`. All other code paths that build `LSBImageResource` for stitched slides are covered;
`XenonASTReStitchedHymn.Generate` (`:244`) sets only the legacy `DATAKEY_IMAGES` key (not box-assigned images)
and is **out of scope** — it renders nothing through the box path.

### 4d. The pluggable line classifier (R5 core)

**New file `Xenon\Compiler\AST\StitchedLineClassifier.cs`** (UI-free, never throws):

```csharp
public enum StitchedLineKind { Music, Word, Unconfident }   // "Word" = text line; matches v1's three outcomes

/// <summary>Classifies each line of a stitched image block. Implementations must be pure and deterministic.</summary>
internal interface IStitchedLineClassifier
{
    /// <param name="sizes">Per-line sizes in input order (native on-disk dimensions).</param>
    IReadOnlyList<StitchedLineKind> Classify(IReadOnlyList<SixLabors.ImageSharp.Size> sizes);
}

/// <summary>NEW DEFAULT — resolution-invariant relative-height bimodality split.</summary>
internal sealed class RelativeHeightLineClassifier : IStitchedLineClassifier { ... }   // 4d.1

/// <summary>LEGACY — v1 absolute thresholds (minMusicHeight/maxWordHeight). Kept for backward compat.</summary>
internal sealed class AbsoluteThresholdLineClassifier : IStitchedLineClassifier { public int MinMusicHeight; public int MaxWordHeight; ... }  // 4d.2
```

#### 4d.1 — `RelativeHeightLineClassifier` (the new default)

**Signal.** Compare lines by **aspect ratio** `r = height / width` (guard `width > 0`). This is exactly the
"post-normalization relative size": normalizing every line to any common width W gives effective heights
`h·W/w`, whose pairwise ordering is identical to the `h/w` ordering — so the comparison is invariant to the
resolution at which each asset was procured (screen/retina/print/local/weird rendering) and needs no metadata.

**Algorithm.**
1. Sort lines by `(r, originalIndex)` ascending — stable/deterministic on ties.
2. Scan candidate split points k ∈ [1, n−1] (text = indices ≤ k, music = > k). The tightest cross-group
   separation in a sorted list is at the boundary, so score each split by its **boundary ratio**
   `margin_k = r[k+1] / r[k]`. Track the largest margin ≥ `MinSplitRatio` (default **2.0**; tunable — see 4e).
3. If found: lines ≤ k* → `Word`, > k* → `Music`. If multiple splits tie on margin, take the smallest k*
   (deterministic; document it).
4. If no split reaches the ratio (all heights similar — e.g., a uniform sung liturgy): every line →
   `Unconfident` and the caller logs the existing "Autogen Unconfident" warning (reworded, see 4e) — the exact
   fallback path v1 takes when nothing collates.
5. **n < 2** (single-line elements have no siblings to compare): delegate to `AbsoluteThresholdLineClassifier`
   with the node's configured thresholds — preserves v1's single-line behavior exactly.

**Why this is safe on real data.** LSB renders all text lines of an element at one font size and all music
lines consistently, so within-group aspect-ratio variation is small while the music/text separation is several×
(typically 3–8×) — comfortably above the 2.0 default. The old absolute thresholds are recovered as a special
case (4d.2), never the only option.

#### 4d.2 — `AbsoluteThresholdLineClassifier` (legacy, behavior-pinned)

Exactly v1's rule: `height > MinMusicHeight → Music; height < MaxWordHeight → Word; else Unconfident`.
Unit tests pin it against synthetic fixtures so hand-edited sources that set the numeric params render
byte-identically to today.

### 4e. Selection & configuration surface (extensibility)

In `XenonASTStitchedHymn.Compile` (`:82-167`), extend the optional named-args list at :100 with two new names —
**`lineClassifier`** and **`minSplitRatio`** — alongside the existing `minMusicHeight`/`maxWordHeight`:

```csharp
var fargs = Lexer.ConsumeOptionalNamedArgsUnenclosed_WithFlags(
    new string[] { "minMusicHeight", "maxWordHeight", "lineClassifier", "minSplitRatio" });
// lineClassifier: "relative" (default) | "absolute"; minSplitRatio: positive number, default 2.0
```

Precedence (deterministic): **explicit `lineClassifier`** > **presence of either legacy numeric param ⇒ absolute**
(backward compat for hand-edited sources — D8) > **default relative**. The chosen classifier is stored on the node
and consumed in `Generate`, replacing the hardcoded height comparisons at :325-357 with:

```csharp
IReadOnlyList<StitchedLineKind> kinds = _classifier.Classify(ImageSizes.Values.ToList());   // input order preserved
// collation loop then switches on kinds[i] instead of the two height comparisons; Unconfident lines are
// dropped from collation + logged exactly as today (badlines list, warning) — same downstream paths.
```

The unconfident-fallback warning message is reworded to suggest `minSplitRatio=` or `lineClassifier=absolute`
instead of the now-legacy numeric params.

**Future import/re-import configuration path (documented follow-up — NOT implemented in this plan).** The
compiler already receives per-command config through source-text params, and the generator emits them: a future
change adds int/bool settings to `LSBImportOptions` (`LutheRun\Parsers\LSBImportOptions.cs`) and appends e.g.
`(lineClassifier=relative)` / `(minMusicHeight=95,maxWordHeight=45,minSplitRatio=2)` in the single emission site
`LSBElementHymn.XenonAutoGenImageHymn` (`LSBElementHymn.cs:436`) — the parser above then picks it up with zero
further changes. Re-imports keep whatever params live in the merged source text (they travel with BASE/NEW),
consistent with every other option-driven emission. This is why the classifier must be a pluggable object
rather than inline logic: the future setting only chooses which implementation `Generate` asks for.

### 4f. Nominal-aware sizes for warnings (classification no longer needs them)

Build an `effectiveSizes` dictionary alongside `ImageSizes` in `Generate`: for each asset with nominal width W > 0
and known actual size → `(W, max(1, round(h·W/w)))`, else the actual size. Used **only** by the over-height
warnings (`WarnVerseOverheight` :655, `WarnVerseOverheightStitchAll` :666) and the one-slide-vs-per-verse check
(`MaxHeightForImages = 1200`, :479-486), which approximate *display* height — nominal-aware sizes are the right
proxy. The classifier itself works on native aspect ratios (4d.1); `LSBImageResource.Size` keeps real pixel
dimensions for the renderer. Sanity checks that count lines are untouched.

**Acceptance.** A hymn whose assets are all print variants (no local files) compiles with correct music/text
classification and verse/refrain split — where v2's old thresholds would have dropped every text line as
"unconfident"; `LSBImageResource.NominalWidth` is populated on every line of its slides; a source that sets
`minMusicHeight=95,maxWordHeight=45` classifies byte-identically to v1 (pinned test).

---

## RW-5. Renderer — single combined resize at render time

**File:** `Xenon\Renderer\StitchedImageRenderer.cs` (`RenderSlide`, :34-153). This is the only file whose
rendering behavior changes; everything else in the pipeline is untouched.

### 5a. Block-level decision: normalized path or legacy (unchanged)

Inside the `foreach (var musicbox in layout.AllMusicBoxes)` loop, before building the canvas (:71-74):

```csharp
bool normalized = imageresources.Count > 0
    && imageresources.All(i => i.NominalWidth > 0)
    && imageresources.Select(i => i.NominalWidth).Distinct().Count() == 1;
int nominalW = normalized ? imageresources[0].NominalWidth : 0;
```

- `normalized == false` → **the existing code runs verbatim** (native-size canvas + box-fit resize). This is the
  path for v1-era projects, non-LSB assets, single-line elements, and any anomaly — byte-identical to today.
- `normalized == true` → the new single-resample path below.

### 5b. The single-resample path (pseudocode)

```csharp
int boxW = musicbox.Box.Rectangle.Size.Width;   // same fields CommonDrawingBoxRenderer uses
int boxH = musicbox.Box.Rectangle.Size.Height;

// nominal geometry — what the block looks like once every line is at width W
int hnomTotal = 0;
foreach (var i in imageresources) hnomTotal += Math.Max(1, (int)Math.Round(i.Size.Height * (double)nominalW / i.Size.Width));

// box-fit factor — exactly what ResizeMode.Max would compute on a nominalW × hnomTotal canvas
double f = Math.Min((double)boxW / nominalW, (double)boxH / hnomTotal);

Image<Bgra32> hibmp = new Image<Bgra32>(boxW, boxH);   // EXACT box size → Render()'s resize is identity (verified by test 5e)
int ox = 0; switch (musicbox.HorizontalAlignment) { Center/Centered: ox = (boxW - Math.Max(1,(int)Math.Round(nominalW*f))) / 2; Right: … }
int oy = 0; switch (musicbox.VerticalAlignment)   { Center: oy = (boxH - Math.Max(1,(int)Math.Round(hnomTotal*f))) / 2; Bottom: … }

int y = oy;
foreach (var image in imageresources) {
    Image<Bgra32> src;
    try { src = Image.Load<Bgra32>(projassets.GetProjectAssetByName(image.AssetRef).CurrentPath); }
    catch (Exception ex) { messages.Add(… "Error loading image …"); continue; }   // skip the line, never abort the slide

    double s = f * nominalW / src.Width;          // THE combined effective resize: normalization × box-fit
    int dw, dh, x = ox;
    if (src.Width >= nominalW) {
        dw = Math.Max(1, (int)Math.Round(src.Width  * s));   // the normal case — one downscale from original quality
        dh = Math.Max(1, (int)Math.Round(src.Height * s));
    } else {                                            // degraded line (D5/D6): never upscale
        dw = Math.Max(1, (int)Math.Round(src.Width  * f));   // native size × box-fit only
        dh = Math.Max(1, (int)Math.Round(src.Height * f));
        x  = ox + (Math.Max(1,(int)Math.Round(nominalW*f)) - dw) / 2;   // centered in its nominal slot
    }
    hibmp.Mutate(ctx => ctx.DrawImage(src, new Point(x, y), 1f));
    y += dh;
}

if (musicbox.InvertAll) hibmp.Mutate(ctx => ctx.Invert());
CommonDrawingBoxRenderer.Render(ibmp, ikbmp, musicbox, hibmp);   // identity resize + alignment + key inference — no content resample
```

Notes:
- **One resample per line.** `ctx.DrawImage(src, …)` at the combined scale is the only time any line's pixels are
  transformed. The subsequent `CommonDrawingBoxRenderer.Render` receives a canvas already exactly box-sized, so
  its internal `Resize(ResizeMode.Max, Box.Size)` is an identity operation (scale factor 1.0) — it still does the
  background fill, alignment bookkeeping, and alpha→key inference, all of which we must keep. Test 5e pins the
  identity-resize claim; if ImageSharp ever resamples at scale 1.0, that test fails loudly and the fallback is to
  draw inline via `CommonDrawingBoxRenderer.Mutate_OverlayImage` (already internal-static, accessible) plus a
  replicated key-inference loop — noted here so the implementer knows the escape hatch exists.
- **Rounding drift** between per-line `round(h·s)` and the nominal canvas is sub-pixel; visually invisible, and it
  can only *improve* fidelity versus v1 (which resampled a pre-rounded intermediate).
- **Degraded lines** render exactly as v1 rendered its DEGRADED case: native size × box-fit scale, centered in the
  nominal-width slot — smaller than siblings, never stretched. The import-time report already flags them; no new
  surfacing needed at render time.
- **Robustness:** wrap the whole normalized block in try/catch → on any unexpected fault, log a message and fall
  back to the legacy rendering of that block (never throw out of `RenderSlide`, never drop the slide).

### 5c. What does NOT change

`VisitSlideForRendering`, `GetPreviewForLayout` (layout preview draws box icons only), all other renderers, and the
legacy branch of `RenderSlide`. `XenonASTReStitchedHymn` slides set no box-assigned images and are unaffected.

**Acceptance.** For a block whose assets are 480×13 / 1220×33 / 3003×82 (nominal 480) in a 960×540 box: the
rendered slide shows all three lines at **equal display width** (the normalization invariant), each line's height
proportional to its original aspect ratio, and — pixel-level — no intermediate 480px-wide generation occurred
(the delivered asset files on disk are still 480/1220/3003 wide).

---

## RW-6. Report & Debug menu (surface only)

**Files:** `SlideCreater\MainWindow.xaml.cs` / `.xaml` — no change needed beyond RW-3's one-line-per-key write;
the existing **Debug → View Import Normalization Report…** item (`ClickViewNormalizationReport`, :2048-2079) keeps
reading the v1 text key. The report text itself gains the new provenance cases from RW-1a ("local+web: kept larger…")
and the RW-2d wording; no UI change.

**Acceptance.** After any import/re-import the stored report reflects v2 actions and procurement winners; the Debug
viewer still works unchanged.

---

## RW-7. Tests

### 7a. Rewrite the nine v1 `ImageNormalizationTests` (LutheRunTests\ImageNormalizationTests.cs) to the v2 contract

| # | Existing test | Change |
|---|---|---|
| 1 | `NominalConsensus_TargetIsNominalWidth_AllLinesDownscaled_NoNetwork` | Assert bitmaps **unchanged** (900×45, 1200×60 stay as-is), `entry.NominalWidthByAsset` == both names → 800, actions contain "kept high-res", no issues. Rename to `…_AllLinesKeptHighRes_MetadataRecorded_NoNetwork`. |
| 2 | `NoNominal_MostCommonLoadedWidth_IsTarget` | Same pattern: widths unchanged (400/400/900), metadata maps all three → 400. |
| 3 | `NoConsensus_LargestIsTarget_UndersizedLineReDownloadedFromLargestVariant` | Small line is re-sourced from the listener's print variant and **kept as-is** (3002×82, no downscale); large line untouched; metadata maps both → 3002. |
| 4 | `UndersizedLine_NoWebVariant_DegradesKeepsOriginalBitmap` | Unchanged assertions + degraded line still carries `NominalWidth == 3002` in its record and in `entry.NominalWidthByAsset`. |
| 5 | `SingleLine_NoNormalization` | Add: `entry.NominalWidthByAsset` is empty. |
| 6 | `SharedPathway_SourceUrlScreenFirst_ThenRetina_ThenLocalPath` | Add: `parser.NormalizationReport.BuildMetadataJson()` parses back to the expected asset→width map (single-line fakes ⇒ empty assets). |
| 7 | `Loader_NoLocalFile_FallsBackToLargestVariantFirst` | Unchanged (still true under D1 — no local file present). |
| 8 | `DisposedBitmap_NeverThrows_And_RescaleGuards` | Drop the `RescaleToWidth` guard block (method deleted, RW-2c); keep the disposed-bitmap audit assertions. Rename to `DisposedBitmap_NeverThrows`. |
| 9 | `Report_ToText_FullAudit` | Update expected strings for v2 wording + nominal width in line records; add a clean-run assertion that metadata JSON is well-formed and empty-assets when no element was normalized. |

### 7b. New LutheRun tests (same file) — see RW-1e for the loader set

- `BuildMetadataJson_RoundTrips_And_NeverThrows` — built from a report with two elements (one normalized, one
  single-line): output parses to the exact expected dict; garbage/missing input → "" / empty, no throw.
- `NormalizeAsync_MixedSizes_DoesNotMutateAnyBitmap` — byte-level: capture each line's PNG bytes before and after
  `NormalizeAsync`; assert equality for every line (the core R1 proof at the import layer).

### 7c. New classifier tests — `SlideCreaterTests\StitchedLineClassifierTests.cs`

Prerequisite (one-time, small): Xenon has no `InternalsVisibleTo` today; add
`[assembly: InternalsVisibleTo("SlideCreaterTests")]` to a new `Xenon\AssemblyInfo.cs` so the test project can reach
the internal classifier types and `StitchedImageRenderer`/layout info (same pattern as LutheRun's existing
`InternalsVisibleTo("LutheRunTests")`).

- **RelativeHeightLineClassifier:** clear bimodality ([13×4, 50×3] → four Words + three Musics); multi-cluster
  ([13×4, 50×3, 90×2] → split at the largest margin); tie-on-margin determinism (smallest k wins); no-bimodality
  fallback (all-equal heights → all Unconfident, never throws); n<2 delegates to absolute thresholds; zero-width
  input guard; large-input performance sanity (10k lines).
- **AbsoluteThresholdLineClassifier:** pins v1 exactly — height >95 Music / <45 Word / else Unconfident across the
  boundary values 44/45/46 and 94/95/96, plus custom thresholds.
- **Selection precedence (through `XenonASTStitchedHymn.Compile` or direct node setup):** no params → relative;
  `minMusicHeight=` present → absolute; explicit `lineClassifier=relative` overrides legacy-param implication;
  malformed `minSplitRatio` ignored safely.

### 7d. New renderer tests — `SlideCreaterTests\StitchedImageRendererNormalizationTests.cs`

Fixtures: real PNGs written to a temp dir (reuse the v1 test helper style), a fake `IAssetResolver` returning
`ProjectAsset { CurrentPath = … }`, and a minimal `StitchedImageSlideLayoutInfo` with one music box (one
`DrawingBoxLayout` with known Box/alignment) — construct it via its public surface / existing JSON path; if any
required member is internal-only beyond what the InternalsVisibleTo covers, build the layout from JSON through
the existing parse path.

1. `RenderSlide_NormalizedBlock_SingleResample_EqualDisplayWidths` — two lines 960×24 and 1280×32, nominal 480,
   box 960×540 → assert both lines occupy **equal** display width in the rendered bitmap (sample row pixels: find
   each line's non-background run; widths equal within ±1px) — the invariant v1 achieved by pre-resampling, now
   achieved without touching the files. Also assert on-disk asset widths are still 960/1280.
2. `RenderSlide_NoMetadata_LegacyPathUnchanged` — same assets, `NominalWidth = 0` → rendered bitmap differs from
   test 1 (lines have different display widths) and matches the pre-change rendering (golden-pixel compare against
   a reference produced by the legacy branch, or assert unequal widths).
3. `RenderSlide_DegradedLine_NeverUpscaled_CenteredInSlot` — one line 300×15 among nominal-480 siblings → its
   display width < slot width and centered (sampled), while sibling widths stay equal.
4. `IdentityResize_IsPixelExact` — ImageSharp `Resize(ResizeMode.Max, sameSize)` returns a pixel-identical image
   (pins the RW-5 "no second resample" assumption).
5. `RenderSlide_MissingAssetFile_SkipsLine_NeverThrows` — one asset path pointing at nothing → slide still renders
   with the remaining lines; message logged; no exception escapes.

### 7e. Gates

- `dotnet build SlideCreater\SlideCreater.csproj --no-incremental` → 0 errors, **339 warnings** (baseline).
- `dotnet test LutheRunTests\LutheRunTests.csproj --nologo` and `dotnet test SlideCreaterTests\SlideCreaterTests.csproj --nologo`
  → all green; record the new full-suite count in this file.

---

## RW-8. Manual verification (human task — WPF cannot run headless)

Primary input: `D:\Main\tmp\lsb reimport demo\CHROME_Second Sunday in Advent - CK _ Lutheran Service Builder.html`
(the v1 repro). Case appended to `SlideCreater\Docs\reimport-manual-tests.md` as the next free R-number, house format
(Setup/Steps/Expect + Gates bullet):

1. **Regular import (online)** of the user's file: hymn #343 "Prepare the Royal Highway" — all stanza slides show
   uniform line sizes (the v1 symptom stays fixed); open any delivered asset PNG in an image viewer → it is the
   **largest available variant** (web print when reachable and larger than local; local otherwise) — import no longer
   rescales; rendered slides are crisp (single resample from original quality). Verse structure intact or improved
   per D8 (spot-check at least one hymn whose music lines were ~50px tall under v1).
2. **Offline check:** with network disabled, the import still succeeds — local copies used for every line; time it:
   after K=3 failed download attempts the short-circuit kicks in and remaining lines use local immediately (D2);
   rendering still normalizes relative sizes (metadata-driven) with zero successful web traffic.
3. **Re-import** of a project imported by v1: asset-delta panel shows the affected assets as **Replaced**; after
   apply, slides render uniform and the project now carries `xtra/lsbimport-image-normalization.json`
   (verify via archive tool on the `.trusty.zip`).
4. **Report + menu:** Debug → View Import Normalization Report… opens the v2 audit ("kept high-res … nominal width
   recorded"; "local+web: kept larger…" provenance where applicable); issues dialog wording unchanged where lines
   genuinely couldn't be re-sourced.

**Gates bullet:** build 0 errors / 339 warnings; full suite green (count recorded); all four manual steps pass on
the user's file.

---

## Edge cases & trade-offs (decisions recorded)

- **Network traffic is now the default path.** D1 downloads a largest variant for every line with a URL, even
  when a local copy exists — accepted per user ("willing to accept additional network traffic"). Bandwidth on a
  typical service import: ~100 lines × ~50–150KB ≈ several MB. The offline short-circuit (D2) bounds the cost of
  being wrong about connectivity.
- **Offline quality hit.** When downloads fail, procured bytes are the local variants (often screen-size) — the
  renderer still normalizes relative sizes via metadata, but from lower-quality sources; accepted per user since
  other import steps already require network.
- **Asset size on disk grows.** High-res PNGs are larger than v1's downscaled ones (a service with ~100 hymn lines
  may add a few MB to the `.trusty.zip`). Accepted — that is the price of keeping original quality, and it is what
  makes the single render-time resample possible.
- **Known behavior change — verse structure (D8).** Hymns whose music lines sit in the old [45,95]px band at
  nominal width (~50px — common!) previously rendered as undifferentiated blocks; the relative classifier now gives
  them proper verse structure. Sources that set `minMusicHeight`/`maxWordHeight` keep legacy behavior exactly.
  Pinned by tests + spot-checked in RW-8 step 1.
- **Known behavior shift — parse-time variance heuristic (RW-1d).** `LineWidthVariance` now sees high-res widths;
  the normalization-by-NominalWidth fix keeps its decision scale equivalent to v1, pinned by a unit test.
  `HasSeperateTextLines` is unaffected (its CWD-relative local path almost never resolves; it already downloaded
  web variants under v1).
- **Stale metadata after undo.** `RestorePreImportState` restores text/assets but not `ExtraMetadata` (a pre-existing
  gap that also affects the v1 report key). Stale metadata degrades gracefully: restored assets are either already at
  nominal width (render = legacy-equivalent) or high-res (single downscale — better than v1). Fixing the backup to
  capture xtra keys is out of scope here.
- **User swaps an asset file on disk.** The renderer reads actual pixel sizes at compile time and combines them with
  the stored nominal width, so a replaced image still gets sized relative to its siblings (scaled by
  `f·W/nativeWidth`); if it's smaller than nominal it takes the degraded centered path. No import re-run needed.
- **Classification thresholds stay meaningful.** The classifier is resolution-invariant by construction (aspect
  ratios), so no recalibration is needed when procurement resolution changes; the tunable knob is `minSplitRatio`.
- **Re-import idempotency (G6) improves.** Two pipeline runs stage byte-identical high-res bytes (no resampling
  nondeterminism); staged-hash comparison against a v1-era project still flags Replaced, so self-healing works both
  directions in time.
- **`XenonASTReStitchedHymn`** sets only the legacy `DATAKEY_IMAGES` key and is not box-rendered — no metadata
  attached, renders exactly as today. Out of scope by construction.

## Out of scope

- Exposing classifier settings through import/re-import options (the RW-4e follow-up path is documented; this plan
  ships the pluggable seam + source-text params only).
- Changing `HasSeperateTextLines`'s absolute `< 45px` check — behavior-pinned under current v1 semantics; revisit
  only if manual verification surfaces a real misparse.
- Normalization for single-image elements (`#litimage`/`#fullimage`, `LiturgySung`) — no siblings, nothing to
  normalize; v1 already treated them as a no-op and they keep the legacy render path.
- The preview-window asset rewrite (`fix-preview-images.plan.md`) and why Chrome saved mixed variants (upstream).
- Making `RestorePreImportState` capture xtra/* metadata keys (pre-existing gap, degrades safely — see edge cases).

## Implementation order & dependencies

1. **RW-2** (normalizer → planner) + its test rewrites — self-contained in LutheRun; buildable/testable alone.
2. **RW-3** (metadata JSON + write points) — depends on RW-2's `BuildMetadataJson`.
3. **RW-1** (procurement D1 + short-circuit + variance fix) — touches the loader both RW-2's re-source step and the
   parse-time heuristics use; land before manual verification so offline behavior is settled.
4. **RW-4** (compile plumbing + classifier) — depends on RW-3's key/shape; Xenon-only after that.
5. **RW-5** (renderer) — depends on RW-4's `LSBImageResource.NominalWidth`; the only behavior change users see.
6. **RW-6/RW-7/RW-8** — surface, tests, manual matrix; gates close the plan.
