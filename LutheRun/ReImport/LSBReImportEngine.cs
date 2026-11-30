using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Threading.Tasks;
using Xenon.AssetManagment;

namespace LutheRun.ReImport
{
    /// <summary>
    /// The re-import engine (feature-implementation-plan.md §3; work item W3.5) — the UI-free
    /// facade the SlideCreater controller (W5.1) calls: one run executes the W3.4 pipeline
    /// (<see cref="PipelineRunner"/>) over the new source HTML and assembles the complete
    /// <see cref="ReImportDiffReport"/> (W3.2 three-way diff + W3.3 asset delta + the run's
    /// options delta), ready for the diff UI to bind to.
    /// <para>
    /// The engine never mutates the project: the pipeline stages assets in memory (R8) and the
    /// diff is computed against the caller-supplied <c>currentText</c> / <c>currentAssets</c> —
    /// the project is touched only at the explicit Apply step (W4.2, plan §D6.5).
    /// </para>
    /// <para>
    /// Never throws: pipeline failures (bad HTML, download failure, …) surface via
    /// <see cref="ReImportDiffReport.Result"/>.Errors / <see cref="ReImportResult.Succeeded"/>;
    /// on a failed run the report's element list and asset delta are left empty — a failed run has
    /// no diff to show (plan §D4.5: surface the errors, offer a retry).
    /// </para>
    /// </summary>
    public class LSBReImportEngine
    {
        /// <summary>
        /// Runs one re-import (plan §D4): pipeline over <paramref name="sourceHtmlPath"/> with
        /// the options captured in <paramref name="options"/> (R10), against the persisted
        /// <paramref name="snapshot"/> (§D4.1 guard), diffing the project's current text
        /// (<paramref name="currentText"/>) and assets (<paramref name="currentAssets"/>).
        /// <para>
        /// <paramref name="macros"/> is the macro map for the run (D6: the snapshot stores only
        /// the count + sha256 of the macros, so the live map is injected). <paramref name="progress"/>
        /// (optional) receives the phase labels <c>Parsing / Serviceifying / Compiling / LoadingAssets</c>.
        /// </para>
        /// <para>
        /// Multi-file runs (reimport-multifile.plan.md D5): <paramref name="currentAuxFiles"/> is the
        /// OURS-side aux texts — the current project text of each aux file, keyed by file name —
        /// supplied exactly like <paramref name="currentText"/>: the engine is project-blind and never
        /// reads the project itself. Null (the default) means no CURRENT-side aux files; existing
        /// callers are unchanged. The run's NEW-side aux texts come from the pipeline
        /// (<see cref="ReImportResult.NewAuxFiles"/>).
        /// </para>
        /// </summary>
        public async Task<ReImportDiffReport> RunAsync(
            string sourceHtmlPath,
            string currentText,
            IEnumerable<ProjectAsset> currentAssets,
            OptionsSnapshot options,
            ImportSnapshot snapshot,
            Dictionary<string, string> macros = null,
            IProgress<string> progress = null,
            Dictionary<string, string> currentAuxFiles = null)
        {
            // --- W3.4: the pipeline run (guard §D4.1/§10.5, options materialization R10, fresh
            //     parser under the R7 lock, in-memory staging R8, state verification, compile
            //     gate). Never throws — failures land in result.Errors.
            var runner = new PipelineRunner();
            ReImportResult result = await runner.RunAsync(sourceHtmlPath, options, snapshot, macros, progress);

            // OURS side: the current project text (user edits preserved) — the caller knows it;
            // the engine (WPF-free) never reads the project.
            result.CurrentText = currentText ?? "";

            // OURS-side aux files (reimport-multifile.plan.md D5): same contract as CurrentText —
            // caller-supplied, null → empty set. Copied so a later mutation of the caller's
            // dictionary cannot change what was captured for this run.
            if (currentAuxFiles != null)
            {
                foreach (var kv in currentAuxFiles)
                {
                    result.CurrentAuxFiles[kv.Key] = kv.Value ?? "";
                }
            }

            // The run's options delta vs. the persisted snapshot (plan §D4.2) — the same delta
            // the differ reports, so the report and the result agree.
            result.OptionsDelta = ThreeWayChunkDiffer.ComputeOptionsDelta(snapshot?.Options, result.OptionsSnapshot);

            // A failed run has no diff (plan §D4.5) — return an empty report carrying the failure
            // state rather than an all-REMOVED illusion.
            if (!result.Succeeded)
            {
                return new ReImportDiffReport { Result = result, Assets = new AssetDelta() };
            }

            // --- W3.2: the three-way diff (counts, option-change rows, hunks, per-element decisions).
            ReImportDiffReport report = ThreeWayChunkDiffer.Diff(result, snapshot);

            // --- W3.3: the asset delta (plan §D6.2) — referenced names in the new text vs. the
            //     project's assets; the staged bitmaps are encoded to the exact bytes a merge
            //     would save.
            report.Assets = AssetDeltaResolver.Resolve(result.NewText ?? "", currentAssets, StagedAssetBytes(result.StagedAssets));

            return report;
        }

        /// <summary>
        /// Encodes each staged bitmap to PNG — the exact bytes the merge would save (see
        /// <see cref="AssetDeltaResolver.Resolve"/>) — keyed by asset name. A bitmap that cannot
        /// be encoded (disposed, corrupt) is skipped: the resolver then sees no staged bytes for
        /// it and reports no replacement (R8 — staging degrades, it never fails the run).
        /// </summary>
        internal static IReadOnlyDictionary<string, byte[]> StagedAssetBytes(Dictionary<string, StagedAsset> stagedAssets)
        {
            var bytes = new Dictionary<string, byte[]>(StringComparer.Ordinal);
            if (stagedAssets == null)
            {
                return bytes;
            }

            foreach (KeyValuePair<string, StagedAsset> entry in stagedAssets)
            {
                if (entry.Value == null || entry.Value.Bitmap == null)
                {
                    continue;
                }

                byte[] png = TryEncodePng(entry.Value.Bitmap);
                if (png != null)
                {
                    bytes[entry.Key] = png;
                }
            }

            return bytes;
        }

        static byte[] TryEncodePng(Bitmap bitmap)
        {
            try
            {
                using (var ms = new MemoryStream())
                {
                    bitmap.Save(ms, ImageFormat.Png);
                    return ms.ToArray();
                }
            }
            catch
            {
                // R8: staging degrades, it never fails the run.
                return null;
            }
        }
    }
}
