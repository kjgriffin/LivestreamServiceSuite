# Fix Plan — Re-Import Diff Window: Preview Images (Round 4)

Date: 2026-11-18 (round 4)
Status: **OPEN** — user report from the running app: *"We've still got an issue with how html
previews render when they have images. This isn't acceptable."* The R3-4 fix (case R35) shipped
a working rewrite for one narrow shape of image reference; real saved services use two shapes it
misses (diagnosis below). Neither shape is cosmetic — the rendered image 404s.

Scope: `SlideCreater\LSBReImportDiffUI.xaml.cs` (preview zone) + **one new pure engine helper**
in `LutheRun\ReImport\` (testable, no WPF, no new dependencies) + a new test file in
`LutheRunTests\`. Nothing in `LutheRun\ReImport\` is modified except the one added file.

**Working-tree note:** round 3 (R3-3/R3-2/R3-4/R3-5/R3-1, cases R33–R37) is code-complete and
awaiting the user's manual verification on branch `re-import` (HEAD `7593532`). This round stacks
on it; the user decides commit order (recommend committing round 3 first so each round's diff
stays reviewable).

---

## Diagnosis — why the images don't render

The render mechanism itself is sound: `RefreshPreview` → `ShowPreviewInWebView`
(`LSBReImportDiffUI.xaml.cs:3224/:3363`) writes a **temp file:// page** and navigates to it;
a file:// page loads file:// subresources (the sidecar CSS `<link>`s resolve — the preview is
styled, which proves it). `BuildPreviewPage` (:3701) rewrites both columns' relative asset refs
to absolute `file:///` URIs via the R3-4 helper `RewriteImageRefs` (:3806), which resolves each
ref with `File.Exists(Path.GetFullPath(Path.Combine(sourceDir, value)))` and rewrites only on a
hit. That helper misses the two shapes real saved services use:

1. **`srcset` is never rewritten.** `RewriteImageRefs` has exactly two regexes —
   `src\s*=\s*("…"|'…')` and `url\(\s*…\s*\)` (:3874-3884). `srcset="…"` does not match the
   `src` regex (`src` is followed by `s`, not `=`) and is not `url(…)`. Real hymn markup is
   `<picture>`-based — the codebase's own regression fixture
   (`LutheRunTests\ImportAssetLoadTests.cs:109-140`) shows the shape:

   ```html
   <picture>
     <source media="print"  srcset="My%20Service_files/img.png 1x" />
     <source media="screen" srcset="My%20Service_files/img.png 1x, My%20Service_files/img_hires.png 2x" />
     <img src="My%20Service_files/img.png" />
   </picture>
   ```

   When a `<source>`'s `media` matches the environment, the browser renders **that source's
   srcset**, not the `<img src>` fallback — so the image that is actually displayed is exactly
   the reference class the rewrite never touches. Every `<picture>` hymn 404s its image even if
   the fallback `src` were fixed.

2. **No percent-decode fallback.** Saved HTML percent-encodes spaces in the sidecar folder name
   (`My%20Service_files/img.png`); the folder on disk has a real space (`My Service_files`).
   `File.Exists` on the raw combine fails → the ref is left alone → relative to the temp page's
   directory → 404. The engine already fixed this exact bug for asset loading:
   `LSBElementHymn.ResolveLocalImageFile` (`LutheRun\Elements\LSB\LSBElementHymn.cs:456-485`)
   tries the raw ref, then `Uri.UnescapeDataString(ref)` (doc :450-454), with regression test
   `ImportFlow_EncodedFolderName_LocalFile_BitmapLoads`
   (`ImportAssetLoadTests.cs:206` — "the zero image assets bug: folder/file names with spaces
   are percent-encoded ('%20') in the saved HTML"). The R3-4 UI rewrite did not mirror that rule.

Both combine: on a real service the `<source srcset>` (shape 1) is what renders, and the
`<img src>` fallback (shape 2) fails the existence check anyway. Result: exactly
"images don't show".

**Why R35 passed:** its setup used a plain relative `src=` with an unencoded name
(`service_files/photo.png`) — the one shape the current code handles.

**Secondary (same failure class):** `CollectCssFiles` (:4038-4071) copies the sidecar CSS to temp
**as-is**; `url(…)` refs *inside* that CSS (background images, fonts) then resolve against the
temp directory and 404. Not the reported headline, but the same "preview can't see local assets"
failure.

---

## Standing constraints (apply to every item)

- **Zero new build warnings.** Gate: `dotnet build SlideCreater\SlideCreater.csproj
  --no-incremental` → 0 errors, **339 warnings = pre-existing baseline**.
- **Engine stays pure/UI-free/never-throws.** The new helper is a `public static` class in
  `namespace LutheRun.ReImport` (the `LineDiff`/:31 convention) — no WPF, no new dependencies,
  no I/O outside `File.Exists` inside try/catch. The UI *calls* it. This is the round-3 plan's
  anticipated case: *"if an item's helper is moved there for testability, the 403/403 test
  baseline moves too"* — the baseline moves **up** (403 + new tests, all green), never down.
- **House style:** WPF built programmatically (no XAML bindings), non-modal windows
  `Owner = this`, no CS4014.
- **WPF can't run headless.** Gates per item: the build above + `dotnet test
  LutheRunTests\LutheRunTests.csproj --nologo` → **403 + the new `HtmlAssetRefsTests` (≈12
  planned; final count set at implementation), all green**. Everything else is verified in the
  running app and shipped with cases in `SlideCreater\Docs\reimport-manual-tests.md`
  (round-4 cases start at **R38**; the user's actual failing service file is the primary test
  input).

---

## R4-1. Core fix: `srcset` + percent-encoded names resolve in the preview

**Status (2026-11-18): OPEN.**

**Problem.** Per the diagnosis: `<picture>`/`<source srcset>` refs are never rewritten, and
percent-encoded folder/file names (`%20`) fail the existence check — so real services show
broken images in both the in-app pane and "Open in browser…".

**Fix.** (One new pure engine helper + thin UI wiring + unit tests.)

1. **New file `LutheRun\ReImport\HtmlAssetRefs.cs`** — `public static class HtmlAssetRefs`,
   `namespace LutheRun.ReImport`, pure string/file logic, never throws:
   - `bool TryResolveLocal(string baseDir, string reference, out string fullPath)`
     - `baseDir` null/empty or `reference` null/whitespace → `false`.
     - Skip (return `false`): leading `/` (root-relative) and `reference.IndexOf(':') > 0`
       (a scheme or drive letter — `http:`, `data:`, `file:`, `C:`).
     - Strip a `#fragment` / `?query` (the on-disk file carries neither).
     - Candidates, **in this order**: the raw value, then `Uri.UnescapeDataString(raw)` when it
       differs — the exact rule and order of `LSBElementHymn.ResolveLocalImageFile` (:468-482),
       so a file literally named `a%20b.png` still wins over `a b.png`.
     - Per candidate in a try/catch: `Path.GetFullPath(Path.Combine(baseDir, candidate))` →
       `File.Exists` → first hit wins → `out fullPath`, `true`.
   - `string RewriteLocalRefs(string html, string baseDir)`
     - `html` null/empty or `baseDir` null/empty → return `html` unchanged (never throws).
     - `src="…"` / `src='…'` (case-insensitive, as today) → resolve → same quotes +
       `new Uri(fullPath).AbsoluteUri` (spaces become `%20` in the URI — correct for the
       browser); unresolvable → left exactly as-is. (This also matches inside `data-src=`, as
       the current code already does.)
     - `srcset="…"` / `srcset='…'` (case-insensitive): split the value on `,`; per entry, the
       first whitespace-delimited token is the URL and the remainder (if any) is the descriptor
       (`1x`, `2x`, `100w`); resolve the URL — resolvable → replace the token only,
       descriptor preserved; unresolvable/absolute → entry unchanged. Rejoin entries with
       `", "` and restore the original quote character.
     - `url(…)` (quoted or unquoted, case-insensitive — covers `background-image`, `background`,
       `@import url(…)`): resolve; unresolvable → left as-is.
     - All regex delegates are exception-safe (the resolver never throws; `Path`/`Uri` work is
       inside try/catch).

2. **UI wiring in `LSBReImportDiffUI.xaml.cs`:**
   - `BuildPreviewPage` (:3701): the two `RewriteImageRefs(…)` calls (:3719-3720) become
     `HtmlAssetRefs.RewriteLocalRefs(…)`; the R3-4 doc comments (:3696-3699, :3713-3717) and
     the `PreviewSourceDir` doc (:3579-3584) are updated to cite the new helper.
   - **Delete** the now-unused private `RewriteImageRefs` (:3806-3885).
   - No other call sites (grep-verified: `BuildPreviewPage` is the sole caller). `PreviewSourceDir()`,
     the temp-page navigation, and the fallback path are untouched — the render mechanism stays.

3. **New tests `LutheRunTests\HtmlAssetRefsTests.cs`** (temp dirs + real files, the
   `ImportAssetLoadTests` pattern):
   1. `TryResolveLocal_RawExists_ReturnsFullPath`
   2. `TryResolveLocal_EncodedFolder_DecodedFormMatches` — `My%20Service_files/img.png` vs
      folder `My Service_files` (the reported bug's shape)
   3. `TryResolveLocal_RawCandidateWinsOverDecoded` — a file literally named `a%20b.png`
   4. `TryResolveLocal_AbsoluteRootRelativeScheme_ReturnsFalse` (`http://…`, `/…`, `data:…`)
   5. `TryResolveLocal_FragmentAndQueryStripped`
   6. `Rewrite_Src_EncodedFolder_RewrittenToFileUri`
   7. `Rewrite_Src_Missing_LeftAlone`
   8. `Rewrite_Srcset_TokensResolvedDescriptorsPreserved` (`a.png 1x, b.png 2x`)
   9. `Rewrite_Srcset_HymnFixtureShape_AllSourcesResolved` — the print+screen `<picture>`
      fixture from `ImportAssetLoadTests.cs:122-129`, encoded folder
   10. `Rewrite_Srcset_MixedResolvableAndMissing_MissingLeftAlone`
   11. `Rewrite_UrlQuotedAndBare_BackgroundsResolved`
   12. `Rewrite_AbsoluteDataRootRelativeAndNulls_UntouchedNoThrow`

**Acceptance (manual case R38 — primary input: the user's actual failing service file):**
- A `<picture>` hymn with `My%20Service_files/…`-style `srcset` renders **its image** (no
  broken-image icon) in **both** the in-app pane and "Open in browser…" — the R4-1 acceptance
  pair (both windows share `BuildPreviewPage`).
- A plain `<img src="My%20Service_files/…">` (no `<picture>`) also renders.
- A ref whose file is missing degrades to the broken-image icon — no exception, no dialog.
- `http(s)://…`, `//cdn…`, `/…`, `data:…` refs are untouched (a network image renders exactly
  as before); `srcset` descriptors (`1x`/`2x`/`w`) are preserved in the emitted page.
- Text elements, CSS sidecar styling, row switching (R33), column order (R34) are unaffected.
- Gates: build **0 errors / 339 warnings**; tests **403 + new, all green**.

---

## R4-2. (Secondary) relative assets inside the sidecar CSS

**Status (2026-11-18): OPEN.** *Cut this item if the user only wants the core fix — R4-1 is the
reported failure and stands alone.*

**Problem.** The sidecar CSS is copied to temp as-is (`CollectCssFiles` :4038-4071); `url(…)`
refs inside it (background images, fonts) resolve against the temp directory → 404.

**Fix.** In `CollectCssFiles`, after `File.Copy(file, tmp, true)`: if the original CSS text
contains `url(`, rewrite it with `HtmlAssetRefs.RewriteLocalRefs(cssText, originalCssDir)` —
resolved against the **original CSS directory** (the `<service>_files` folder's own directory,
where its images/fonts live — a CSS-relative `url(img/x.png)` is relative to the CSS file) — and
write the rewritten text to `tmp`; no `url(` or rewrite failure → the plain copy stands. The
helper never throws and leaves unresolvable refs alone, so this can only improve a ref, never
break one.

**Acceptance (manual case R39):** a service whose sidecar CSS uses `url(…)` for a background
image or font renders it in the preview (both windows); a CSS without `url(…)` is byte-identical
to today's copy. Gates as above.

---

## R4-3. Docs + manual cases

- **Case R38** (R4-1) and **case R39** (R4-2) appended to `reimport-manual-tests.md` before
  "## 4. Deferred items", house format (Setup/Steps/Expect/Note + a Gates bullet in Expect);
  `|` in case names escaped `\|`; one results-log table row each (after R37's row, ~:1024).
- **R35's results row** (:1022) records the user's 2026-11-18 report: **FAIL** — "real service:
  images broken — `<picture>`/`srcset` and `%20`-encoded folder name unresolved (diagnosis in
  `fix-preview-images.plan.md`); fixed by R4-1, re-verified in R38". (R35's setup shape — plain
  unencoded `src=` — was the only shape the old code handled.)
- **Pointer note under the R35 heading** (superseded-note convention, `> **Note (2026-11-18):**`):
  case **R38** later extended the rewrite to `srcset="…"` and percent-encoded (`%20`)
  folder/file names — R35's verified shape (plain unencoded `src=`/`url(…)`) is unchanged and
  still works (raw candidate is tried first).
- Sign-off paragraph (:1026) unchanged.

---

## Non-goals (explicit)

- `href` / `xlink:href` (inline-SVG `<image>`) and `sizes` — not present in the reported markup;
  `data-src` is already matched by the `src=` pattern. Add later only if a real service needs it.
- Rewriting `http(s)://` network refs (the browser loads them) or `data:` URIs.
- Copying images to temp — per R35's note, the import folder outlives the window, so assets are
  **referenced on disk**, not copied.
- Multi-pass decoding (`%2520` → `%20`): the raw-first candidate order already handles a literal
  `%` on disk; deeper escaping is out of scope.
- The raw-debug window and the `ShowPreviewFallback` TextBox — escaped text, nothing to render.

---

## Execution order

1. `HtmlAssetRefs` + `HtmlAssetRefsTests` → gates green (build 0/339; tests 403+new all green).
2. UI wiring (R4-1: `BuildPreviewPage` swap + delete `RewriteImageRefs`) and R4-2
   (`CollectCssFiles` CSS-internal rewrite) → build gate.
3. Docs: cases R38/R39, R35 results row (FAIL + pointer), R35 pointer note, results rows.
4. Hand off to the user: run the app on **their failing service file**, execute R38 (and R39),
   fill the results log.
5. Commit once the user signs off (round 3 first if still uncommitted — user's call).
