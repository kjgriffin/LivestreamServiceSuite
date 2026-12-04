using AngleSharp.Dom;

using LutheRun.Generators;
using LutheRun.Parsers;
using LutheRun.Parsers.DataModel;

using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace LutheRun.ReImport
{
    /// <summary>
    /// The re-import pipeline runner (feature-implementation-plan.md §D4; work item W3.4).
    /// <para>
    /// Executes one re-import run: guard (valid snapshot for the target file, §D4.1 / §10.5) →
    /// materialize an immutable options instance from the captured <see cref="OptionsSnapshot"/>
    /// (R10) → fresh <see cref="LSBParser"/> under the R7 static lock (<c>ParseHTML</c> →
    /// <c>Serviceify</c> → <c>CompileToXenon</c> → <c>LoadWebAssets</c>) with the R8 in-memory
    /// asset staging callback (no project mutation) → state-based verification (the parser
    /// swallows exceptions, so the run is judged by its state, not by throws) → the consistency
    /// gate (emitted text == verbatim concatenation of the emission chunk bodies — no in-source
    /// tracking markers, element-tracking-v2.plan.md §D1/G1) → a fully populated
    /// <see cref="ReImportResult"/> (<c>CurrentText</c> is filled by the caller — it belongs to
    /// the project, not the pipeline).
    /// </para>
    /// <para>
    /// UI-free (plan §3): no WPF, no project access — the SlideCreater <c>ReImportController</c>
    /// (W5.1) orchestrates and the merge runner (W4.x) consumes the result. This class never
    /// throws on bad input; failures surface in <see cref="ReImportResult.Errors"/>
    /// (<see cref="ReImportResult.Succeeded"/> is <c>false</c>).
    /// </para>
    /// </summary>
    public class PipelineRunner
    {
        /// <summary>
        /// Prefix of the Q7 online-fetch-failure warning (reimport-multifile.plan.md D5/Q7) — added to
        /// <see cref="ReImportResult.Warnings"/> when online panel mode was requested but zero aux files
        /// landed. Consumers (<see cref="ThreeWayChunkDiffer"/>'s REMOVED keep-by-default, the UI rail)
        /// match on this prefix, not the full sentence.
        /// </summary>
        public const string WarningOnlinePanelFetchFailed = "online panel fetch failed";

        /// <summary>
        /// R7 — the pipeline must run under the <c>LSBParser</c> static lock:
        /// <see cref="LSBParser.elementID"/> is a process-wide counter that <c>ParseHTML</c>
        /// resets, so two concurrent runs would interleave and corrupt element IDs.
        /// A <see cref="SemaphoreSlim"/> (rather than a synchronous <c>lock</c>) because the
        /// pipeline spans <c>await</c> points (<c>ParseHTML</c>, <c>LoadWebAssets</c>).
        /// </summary>
        static readonly SemaphoreSlim s_pipelineLock = new SemaphoreSlim(1, 1);

        /// <summary>
        /// Runs one re-import pipeline (§D4.3) over <paramref name="sourceHtmlPath"/> using the
        /// options captured in <paramref name="options"/> (R10: the shared, mutable options object
        /// is never read after capture) and returns the <see cref="ReImportResult"/> whose
        /// <see cref="ReImportResult.BaseText"/> came from <paramref name="snapshot"/> (§D4.4).
        /// <para>
        /// <paramref name="macros"/> is the macro map for the run (decision D6: the snapshot stores
        /// only the count + sha256 of the macros, so the live map must be injected — LutheRun has no
        /// project-layout library manager reference). <paramref name="progress"/> (optional) receives
        /// the phase labels <c>Parsing / Serviceifying / Compiling / LoadingAssets</c> (§D4.3).
        /// </para>
        /// <para>
        /// Multi-file runs (reimport-multifile.plan.md D5): the run's generated aux-file texts land in
        /// <see cref="ReImportResult.NewAuxFiles"/> (empty when none are produced), and a failed online
        /// panel fetch — online mode requested but zero files landed — lands in
        /// <see cref="ReImportResult.Warnings"/> so the UI can explain REMOVED aux rows (Q7). The
        /// OURS-side aux texts are NOT captured here: they belong to the project, and the engine's
        /// caller supplies them via <c>LSBReImportEngine.RunAsync</c>'s <c>currentAuxFiles</c>.
        /// </para>
        /// </summary>
        public async Task<ReImportResult> RunAsync(
            string sourceHtmlPath,
            OptionsSnapshot options,
            ImportSnapshot snapshot = null,
            Dictionary<string, string> macros = null,
            IProgress<string> progress = null)
        {
            var result = new ReImportResult
            {
                BaseText = snapshot?.BaseText ?? "",
                OptionsSnapshot = options,
            };

            // --- Guard (§D4.1, §10.5): a valid snapshot for the target file is required — no re-baseline path. ---
            string guardError = GuardError(sourceHtmlPath, snapshot);
            if (guardError != null)
            {
                result.Errors.Add(guardError);
                return result;
            }

            // --- Source HTML identity (§D4.4; the differ reports "source HTML: changed|identical (sha)"). ---
            byte[] htmlBytes;
            try
            {
                htmlBytes = File.ReadAllBytes(sourceHtmlPath);
            }
            catch (Exception ex)
            {
                result.Errors.Add("unable to read source HTML: " + ex.Message);
                return result;
            }

            result.SourceHtmlFileName = Path.GetFileName(sourceHtmlPath);
            result.SourceHtmlSha256 = Sha256HexBytes(htmlBytes);
            result.SourceHtmlSizeBytes = htmlBytes.Length;

            // --- BASE-side chunks (element-tracking-v2.plan.md §D3): built from the snapshot's tracked
            //     element/region units + exact BASE-text slices — no marker parsing. The differ aligns
            //     BaseElements x NewElements (§D4.4). ---
            result.BaseElements = BaseChunksFromSnapshot(snapshot);

            LSBImportOptions materialized = MaterializeOptions(options, macros);
            Action<Bitmap, string, string, string> staging = CreateStagingCallback(result.StagedAssets);

            // --- Pipeline run (§D4.3) under the R7 lock: fresh parser, immutable options. ---
            LSBParser parser = new LSBParser();
            parser.LSBImportOptions = materialized; // set before ParseHTML (production order, MainWindow.cs:1305)
            try
            {
                await s_pipelineLock.WaitAsync();
                try
                {
                    progress?.Report("Parsing");
                    await parser.ParseHTML(sourceHtmlPath);

                    progress?.Report("Serviceifying");
                    parser.Serviceify(materialized);

                    progress?.Report("Compiling");
                    parser.CompileToXenon();

                    progress?.Report("LoadingAssets");
                    await parser.LoadWebAssets(staging);

                    // FIX-5: carry the normalization audit out of the pipeline (the UI stores it on apply).
                    result.NormalizationReport = parser.NormalizationReport;
                }
                finally
                {
                    s_pipelineLock.Release();
                }
            }
            catch (Exception ex)
            {
                result.Errors.Add("pipeline run failed: " + ex.Message);
                return result;
            }

            // --- State-based verification: ParseHTML swallows exceptions (LSBParser.cs:101),
            //     so a failed parse is judged by state, not by a throw. ---
            if (parser.ServiceElements == null || parser.ServiceElements.Count == 0)
            {
                result.Errors.Add("pipeline produced no service elements (source HTML may not be a valid LSB service)");
                return result;
            }

            string newText = parser.XenonText ?? "";
            if (newText.Length == 0)
            {
                result.Errors.Add("pipeline produced no Xenon text");
                return result;
            }

            // --- Consistency gate (element-tracking-v2.plan.md §D1): the emitted text must be exactly
            //     the concatenation of its emission chunk bodies before the result is accepted — the
            //     NEW-side chunk list and every derived geometry are built on that invariant. The
            //     generated source carries no tracking markers (G1), so there is nothing to parse. ---
            StringBuilder assembled = new StringBuilder();
            foreach (EmissionChunk c in parser.EmissionChunks)
            {
                assembled.Append(c.Content ?? "");
            }
            if (assembled.ToString() != newText)
            {
                result.Errors.Add("the emitted text is not the verbatim concatenation of its emission chunk bodies — the new text is not mergeable");
                return result;
            }

            result.NewText = newText;

            // --- Aux files (reimport-multifile.plan.md D5): capture the run's generated aux-file
            //     texts (parser.ExtraFileContents — today: panel definitions) into the result. ---
            foreach (var kv in parser.ExtraFileContents)
            {
                result.NewAuxFiles[kv.Key] = kv.Value ?? "";
            }

            // Online panel fetch failed (Q7): online mode was requested but zero files landed —
            // a network failure swallowed by the generator. The run still succeeds; this warning is
            // what makes the resulting REMOVED aux rows explainable in the UI ("kept by default,
            // delete if intentional"). Consumers match on <see cref="WarningOnlinePanelFetchFailed"/>
            // (the prefix), not the full sentence.
            if (materialized.OverrideRunWithSubPanelsToUseOnlineVersions && result.NewAuxFiles.Count == 0)
            {
                result.Warnings.Add(WarningOnlinePanelFetchFailed + " — no aux files landed; existing panel files will show as REMOVED (kept by default, delete if intentional)");
            }

            // --- R2-5 (ui-improvement.plan.md): bridge the parser's live source DOM onto the
            //     NEW-side emission chunks — the Import Debugger's correlation (it walks
            //     parser.ServiceElements in order and prints each element's SourceElements),
            //     keyed the way the generator keys its chunks. Before this, chunk.Source and
            //     chunk.SourceHtmlPreview had no production writers, so the diff window's
            //     NEW-side preview (FullNewHtml) was always empty. ---
            List<ImportChunk> newElements = NewChunksFromEmission(parser.EmissionChunks);
            BridgeSourceElements(newElements, parser.ServiceElements);

            result.NewElements = newElements;
            return result;
        }

        /// <summary>
        /// R2-5: bridges the parser's live source DOM onto the NEW-side emission chunks — the same
        /// correlation the Import Debugger does (<c>LSBReCompiler.GenerateHTMLReport</c> walks
        /// <c>parser.ServiceElements</c> in order and prints each element's
        /// <c>SourceElements</c>), keyed the way the generator keys its emission chunks: each element is
        /// re-fingerprinted exactly as <see cref="XenonGenerator"/> does (skip
        /// <c>FilterFromOutput</c>; 0-based intra-type counter keyed by
        /// <see cref="ElementFingerprinter.TypeNameOf"/>) and matched against the chunk's 16-hex
        /// <c>src</c> (<see cref="ImportChunk.SourceFingerprint"/>) via
        /// <see cref="ElementFingerprinter.ShortSrc"/>.
        /// <para>
        /// For each element chunk that matches, sets <see cref="ImportChunk.Source"/> (a single
        /// live source DOM node — the element's parent when the parser set one, otherwise the
        /// FIRST of its source elements: an element that consolidates several source DOM nodes —
        /// the CopyTitle titlepage bundles the date caption, the occasion caption and the
        /// acknowledgments into one element — bridges only its first node, the type being a
        /// single <c>IElement</c>) and <see cref="ImportChunk.SourceHtml"/> /
        /// <see cref="ImportChunk.SourceHtmlPreview"/> (the FULL concatenated source-element
        /// markup — every source node — at the 4 KB bound for the preview). The diff window's
        /// NEW-side preview renders the FULL markup (<see cref="ImportChunk.SourceHtml"/>), so
        /// a multi-source element shows every block, matching the BASE column's stored markup.
        /// <c>sys:*</c> chunks and unmatched <c>el-*</c> chunks stay unbridged (no live DOM).
        /// </para>
        /// <para>
        /// Engine-pure (no UI) and never throws: null/empty arguments are a no-op and DOM
        /// serialization is best-effort (a failure just leaves the preview empty). Idempotent —
        /// chunks that already have <c>Source</c> are left alone.
        /// </para>
        /// </summary>
        internal static void BridgeSourceElements(
            IEnumerable<ImportChunk> chunks,
            IEnumerable<ParsedLSBElement> serviceElements)
        {
            if (chunks == null || serviceElements == null)
            {
                return;
            }

            // Index the elements by their generator src key — the loop XenonGenerator runs
            // (and ImportSnapshotBuilder.IndexElementsBySource mirrors): skip nulls and
            // auto-gen pseudo-elements and filtered elements; 0-based intra-type counter.
            var bySrc = new Dictionary<string, ParsedLSBElement>(StringComparer.Ordinal);
            var intraTypeCounters = new Dictionary<string, int>(StringComparer.Ordinal);

            foreach (ParsedLSBElement se in serviceElements)
            {
                if (se == null || se.LSBElement == null)
                {
                    continue;
                }
                if (se.Generator == "XenonAutoGen")
                {
                    continue; // auto-inserted pseudo-elements — never el- chunks
                }
                if (se.FilterFromOutput)
                {
                    continue; // XenonGenerator.cs:332 — filtered elements are not emitted
                }

                string typeName = ElementFingerprinter.TypeNameOf(se.LSBElement);
                int intraTypeIndex;
                intraTypeCounters.TryGetValue(typeName, out intraTypeIndex);
                intraTypeCounters[typeName] = intraTypeIndex + 1;

                string src = ElementFingerprinter.ShortSrc(
                    ElementFingerprinter.Fingerprint(se.LSBElement, intraTypeIndex));
                if (!bySrc.ContainsKey(src))
                {
                    bySrc.Add(src, se);
                }
            }

            foreach (ImportChunk chunk in chunks)
            {
                if (chunk == null || chunk.Malformed || chunk.Source != null)
                {
                    continue;
                }

                ParsedLSBElement se;
                if (string.IsNullOrEmpty(chunk.SourceFingerprint) ||
                    !bySrc.TryGetValue(chunk.SourceFingerprint, out se))
                {
                    continue; // sys:* region, or an el-* chunk whose element did not survive the run
                }

                chunk.Source = se.ParentSourceElement ?? FirstSourceElement(se);
                string sourceHtml = SourceOuterHtmlOf(se);
                chunk.SourceHtmlPreview = sourceHtml.Length <= ImportSnapshotBuilder.PreviewHtmlMaxChars
                    ? sourceHtml
                    : sourceHtml.Substring(0, ImportSnapshotBuilder.PreviewHtmlMaxChars);
                chunk.SourceHtml = sourceHtml;
            }
        }

        /// <summary>R2-5: the first non-null source DOM element of <paramref name="se"/>, or null.</summary>
        static IElement FirstSourceElement(ParsedLSBElement se)
        {
            if (se == null || se.SourceElements == null)
            {
                return null;
            }

            foreach (IElement el in se.SourceElements)
            {
                if (el != null)
                {
                    return el;
                }
            }

            return null;
        }

        /// <summary>
        /// R2-5: the element's source outer HTML. Prefers the element's <b>parent</b> source
        /// element — the full <c>lsb-service-element</c>, including its <c>lsb-caption</c> — when
        /// the parser set one (the same node this method's caller bridges onto
        /// <see cref="ImportChunk.Source"/>: <c>se.ParentSourceElement ?? FirstSourceElement(se)</c>).
        /// Keeps a <c>static</c> element (Benediction) captured as its full element — caption
        /// included — not just its inner content. Falls back to the concatenation of its source
        /// DOM elements' <c>OuterHtml</c> when no parent was set — for a MULTI-SOURCE element
        /// (the CopyTitle titlepage: date caption + occasion caption + acknowledgments bundled
        /// into one element, <c>ParentSourceElement</c> unset) that is EVERY source node, so the
        /// captured <see cref="ImportChunk.SourceHtml"/> carries the full element even though
        /// <see cref="ImportChunk.Source"/> holds only its first node — the markup the diff
        /// window's NEW-side preview renders. UNTRUNCATED — the 4 KB preview bound is applied by
        /// the caller. Empty string when there is nothing to serialize (never throws).
        /// </summary>
        static string SourceOuterHtmlOf(ParsedLSBElement se)
        {
            if (se == null)
            {
                return "";
            }

            if (se.ParentSourceElement != null)
            {
                try
                {
                    string html = se.ParentSourceElement.OuterHtml;
                    if (!string.IsNullOrEmpty(html))
                    {
                        return html;
                    }
                }
                catch
                {
                    // Serialization can throw on exotic trees — fall through to the children.
                }
            }

            if (se.SourceElements == null)
            {
                return "";
            }

            var sb = new StringBuilder();
            try
            {
                foreach (IElement el in se.SourceElements)
                {
                    if (el != null)
                    {
                        sb.Append(el.OuterHtml);
                    }
                }
            }
            catch
            {
                // Serialization can throw on exotic trees — an empty preview is a legal fallback.
            }

            return sb.ToString();
        }

        /// <summary>
        /// The guard (§D4.1, §10.5): re-import is available only when the source HTML is present
        /// and a valid snapshot (current <see cref="ImportSnapshot.FormatVersion"/>, with its BASE
        /// text paired) is stored for the target file. Returns a failure message, or <c>null</c>
        /// when the guard passes.
        /// </summary>
        internal static string GuardError(string sourceHtmlPath, ImportSnapshot snapshot)
        {
            if (string.IsNullOrWhiteSpace(sourceHtmlPath))
            {
                return "no source HTML path — re-import requires a service HTML file";
            }

            if (!File.Exists(sourceHtmlPath))
            {
                return "source HTML not found: " + sourceHtmlPath;
            }

            if (snapshot == null)
            {
                return "no import snapshot stored — re-import is unavailable (plan §10.5: no re-baseline)";
            }

            if (snapshot.FormatVersion != ImportSnapshot.CurrentFormatVersion)
            {
                return "unsupported snapshot formatVersion " + snapshot.FormatVersion
                    + " (expected " + ImportSnapshot.CurrentFormatVersion + ")";
            }

            if (string.IsNullOrEmpty(snapshot.BaseText))
            {
                return "snapshot is missing its base text — re-import is unavailable";
            }

            return null;
        }

        /// <summary>
        /// Materializes a fresh <see cref="LSBImportOptions"/> from an immutable
        /// <see cref="OptionsSnapshot"/> — the mirror of <see cref="OptionsSnapshot.Capture"/>:
        /// the same <c>[BoolSetting]</c> set, theme libs, <c>Filter</c> and <c>PlannedCameras</c>.
        /// <para>
        /// The macro map is deliberately NOT recoverable from the snapshot (D6: only count + sha256
        /// are stored), so it is injected as a parameter. The <c>Pilot*Map</c> dictionaries are not
        /// captured and not materialized (operational, not generation-affecting — plan §D3).
        /// Unknown setting keys are skipped, so a snapshot built by a different app version degrades
        /// to defaults for the unknown keys rather than failing.
        /// </para>
        /// </summary>
        internal static LSBImportOptions MaterializeOptions(OptionsSnapshot snapshot, Dictionary<string, string> macros)
        {
            var options = new LSBImportOptions();

            if (snapshot != null)
            {
                ApplyBoolSettings(typeof(LSBImportOptions), options, snapshot.Settings);

                if (!string.IsNullOrEmpty(snapshot.ServiceThemeLib))
                {
                    options.ServiceThemeLib = snapshot.ServiceThemeLib;
                }

                if (!string.IsNullOrEmpty(snapshot.ServiceThemeLibAnthems))
                {
                    options.ServiceThemeLib_Anthems = snapshot.ServiceThemeLibAnthems;
                }

                if (snapshot.Filter != null && snapshot.Filter.Count > 0)
                {
                    var filter = new LSBElementFilter();
                    ApplyBoolSettings(typeof(LSBElementFilter), filter, snapshot.Filter);
                    options.Filter = filter;
                }

                if (snapshot.PlannedCameras != null && snapshot.PlannedCameras.Count > 0)
                {
                    var cameras = new FlightPlanCameras();
                    ApplyBoolSettings(typeof(FlightPlanCameras), cameras, snapshot.PlannedCameras);
                    options.PlannedCameras = cameras;
                }
            }

            // The generator enumerates options.Macros (XenonGenerator.cs:263) — it must never be null.
            options.Macros = macros != null
                ? new Dictionary<string, string>(macros)
                : new Dictionary<string, string>();

            return options;
        }

        /// <summary>
        /// The R8 staging callback (§D4.3): records every asset the pipeline stages in memory, keyed
        /// by asset name — no project mutation. Soft-fail: a null <c>Bitmap</c> (a download that did
        /// not land) records the name with no bytes; a blank name is dropped. Never throws.
        /// </summary>
        internal static Action<Bitmap, string, string, string> CreateStagingCallback(Dictionary<string, StagedAsset> target)
        {
            return (bitmap, url, name, group) =>
            {
                if (target == null || string.IsNullOrWhiteSpace(name))
                {
                    return;
                }

                target[name] = new StagedAsset
                {
                    Bitmap = bitmap,
                    Url = url ?? "",
                    Group = string.IsNullOrEmpty(group) ? "LSB" : group,
                };
            };
        }

        /// <summary>
        /// The BASE-side chunk list (element-tracking-v2.plan.md §D3): one <see cref="ImportChunk"/>
        /// per tracked element/region unit of the main target file, in document order — the unit's
        /// identity fields plus its exact body slice from the immutable BASE text. Aux-file units are
        /// whole files, not chunks of the main text (the differ's aux-file pass covers them via
        /// <see cref="ImportSnapshot.AuxFileContents"/>). The chunks carry
        /// <see cref="ImportChunk.Marked"/> = true: they are tracked generated units — what
        /// <see cref="ChunkAligner"/> aligns on. Never throws; null/empty snapshot → empty list.
        /// </summary>
        internal static List<ImportChunk> BaseChunksFromSnapshot(ImportSnapshot snapshot)
        {
            var list = new List<ImportChunk>();
            if (snapshot == null || snapshot.TrackedUnits == null)
            {
                return list;
            }

            string baseText = snapshot.BaseText ?? "";
            foreach (TrackedUnit unit in snapshot.TrackedUnits)
            {
                if (unit == null || unit.Kind == TrackedUnit.KindAuxFile)
                {
                    continue; // aux-file units are whole files, not chunks of the main text
                }

                list.Add(new ImportChunk
                {
                    Id = unit.Id ?? "",
                    Type = unit.Type ?? "",
                    BlockType = unit.BlockType ?? "",
                    ElementOrder = unit.ElementOrder ?? 0,
                    Inferred = unit.AddedByInference ?? false,
                    // BASE-side chunk carries the 16-hex src prefix only (the aligner's exact-identity
                    // key); Fingerprint stays empty.
                    SourceFingerprint = SrcPrefix(unit.Fingerprint),
                    Generator = unit.Generator ?? "",
                    XenonCode = LineGeometry.Slice(baseText, unit.StartLine, unit.EndLine),
                    LineStart = unit.StartLine,
                    LineEnd = unit.EndLine,
                    Marked = true,
                });
            }

            return list;
        }

        /// <summary>
        /// The NEW-side chunk list from the run's ordered emission chunks (element-tracking-v2.plan.md
        /// §D1): identity fields plus each body's exact line range in the emitted text (the verbatim
        /// concatenation of the bodies). Carries <see cref="ImportChunk.Marked"/> = true — tracked
        /// generated units, what <see cref="ChunkAligner"/> aligns on. Never throws; null/empty → empty list.
        /// </summary>
        internal static List<ImportChunk> NewChunksFromEmission(IReadOnlyList<EmissionChunk> chunks)
        {
            var list = new List<ImportChunk>();
            if (chunks == null || chunks.Count == 0)
            {
                return list;
            }

            StringBuilder text = new StringBuilder();
            foreach (EmissionChunk c in chunks)
            {
                text.Append(c.Content ?? "");
            }
            List<LineSpan> lines = LineGeometry.SplitLines(text.ToString());

            int cursor = 0;
            foreach (EmissionChunk c in chunks)
            {
                string content = c.Content ?? "";
                int startOffset = cursor;
                int endOffset = cursor + content.Length;
                cursor = endOffset;

                list.Add(new ImportChunk
                {
                    Id = c.Id ?? "",
                    Type = c.Type ?? "",
                    BlockType = c.Block ?? "",
                    ElementOrder = c.Order ?? 0,
                    Inferred = c.Inferred ?? false,
                    Fingerprint = c.Fingerprint ?? "",
                    SourceFingerprint = c.Src ?? "",
                    Generator = c.Gen ?? "",
                    XenonCode = content,
                    LineStart = LineGeometry.LineOf(lines, startOffset),
                    LineEnd = content.Length == 0 ? LineGeometry.LineOf(lines, startOffset) : LineGeometry.LineOf(lines, endOffset - 1),
                    Marked = true,
                });
            }

            return list;
        }

        /// <summary>The first 16 hex of a fingerprint (the unit's <c>src</c> identity — "" when absent/short).</summary>
        internal static string SrcPrefix(string fingerprint)
        {
            if (string.IsNullOrEmpty(fingerprint))
            {
                return "";
            }

            return fingerprint.Substring(0, Math.Min(16, fingerprint.Length));
        }

        /// <summary>Applies captured <c>[BoolSetting]</c> values to a fresh instance by property name (mirror of <see cref="OptionsHasher.CaptureBoolSettings"/>).</summary>
        static void ApplyBoolSettings(Type type, object target, Dictionary<string, bool> values)
        {
            if (values == null)
            {
                return;
            }

            foreach (var kv in values)
            {
                if (string.IsNullOrEmpty(kv.Key))
                {
                    continue;
                }

                PropertyInfo prop = type.GetProperty(kv.Key, BindingFlags.Public | BindingFlags.Instance);
                if (prop == null || prop.PropertyType != typeof(bool) || !prop.CanWrite)
                {
                    continue;
                }

                prop.SetValue(target, kv.Value);
            }
        }

        /// <summary>SHA-256 hex (lowercase) of a byte array (plan §6.2 hash rule; same convention as the snapshot's <c>sourceHtml.sha256</c>).</summary>
        static string Sha256HexBytes(byte[] bytes)
        {
            using (SHA256 sha = SHA256.Create())
            {
                byte[] digest = sha.ComputeHash(bytes ?? new byte[0]);
                return BitConverter.ToString(digest).Replace("-", "").ToLowerInvariant();
            }
        }
    }
}
