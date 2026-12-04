using System;
using System.Collections.Generic;
using System.Drawing;

using LutheRun.Elements.LSB;

namespace LutheRun.ReImport
{
    /// <summary>
    /// The output of a re-import pipeline run (plan §D4.4) — the raw material for the three-way diff.
    /// Crosses the engine → UI boundary; everything left of the UI line is WPF-free (plan §3).
    ///
    /// Skeleton (W0.2): shape only — produced by W3.4 (<c>PipelineRunner</c>).
    /// </summary>
    public class ReImportResult
    {
        /// <summary>BASE: the snapshot's exact generated text (<c>xtra/lsbimport-base.xenon</c>).</summary>
        public string BaseText { get; set; } = "";

        /// <summary>OURS: the current project text of the target file (possibly user-edited).</summary>
        public string CurrentText { get; set; } = "";

        /// <summary>THEIRS: the new pipeline run's text (unmarked, v2 G1).</summary>
        public string NewText { get; set; } = "";

        /// <summary>
        /// THEIRS-side aux files — the new pipeline run's generated texts, keyed by file name
        /// (an <c>ExtraSourceFiles</c> key, e.g. "LSBImport-Panels.xenon"; reimport-multifile.plan.md D5).
        /// Empty when the run produces none (single-file project, or panels disabled/fetch failed).
        /// </summary>
        public Dictionary<string, string> NewAuxFiles { get; set; } = new Dictionary<string, string>(StringComparer.Ordinal);

        /// <summary>
        /// OURS-side aux files — the current project texts of the aux files, keyed by file name
        /// (reimport-multifile.plan.md D5). Caller-supplied: the engine is project-blind and never
        /// reads the project itself; the SlideCreater glue passes them exactly like it passes
        /// <see cref="CurrentText"/>. Empty when the caller supplies none.
        /// </summary>
        public Dictionary<string, string> CurrentAuxFiles { get; set; } = new Dictionary<string, string>(StringComparer.Ordinal);

        /// <summary>
        /// Non-fatal notes from the pipeline run (reimport-multifile.plan.md D5) — e.g. "online panel
        /// fetch failed" when online mode was requested but no aux files landed. Never an error: the
        /// run still succeeds and the diff proceeds; these explain REMOVED aux rows in the UI.
        /// </summary>
        public List<string> Warnings { get; set; } = new List<string>();

        /// <summary>BASE-side chunks, in document order (from the snapshot's tracked units over the base text).</summary>
        public List<ImportChunk> BaseElements { get; set; } = new List<ImportChunk>();

        /// <summary>THEIRS-side chunks, in document order (from the run's emission chunks).</summary>
        public List<ImportChunk> NewElements { get; set; } = new List<ImportChunk>();

        /// <summary>
        /// Assets staged in memory during the pipeline run, keyed by asset name (plan §D4.3, R8) —
        /// no project mutation until the explicit Apply step.
        /// </summary>
        public Dictionary<string, StagedAsset> StagedAssets { get; set; } = new Dictionary<string, StagedAsset>();

        /// <summary>
        /// The image-normalization audit of this run (fix-import-image-sizes.plan.md FIX-5) — built by the
        /// shared asset-load pathway inside the pipeline. Null when the run failed before asset loading ran.
        /// </summary>
        public LsbNormalizationReport NormalizationReport { get; set; }

        /// <summary>Options captured for this run (immutable copy, plan §D4.2).</summary>
        public OptionsSnapshot OptionsSnapshot { get; set; }

        /// <summary>The delta of this run's options vs. the snapshot's options (plan §D4.2).</summary>
        public OptionsDelta OptionsDelta { get; set; }

        /// <summary>
        /// The new run's source-HTML identity — the new-side counterpart of the snapshot's
        /// <see cref="SnapshotSourceHtml"/> (plan §D4.4). Drives
        /// <see cref="ReImportDiffReport.SourceHtmlChanged"/> and the diff window's
        /// "source HTML: changed|identical (sha)" summary (plan §5.2).
        /// </summary>
        public string SourceHtmlFileName { get; set; } = "";

        /// <summary>SHA-256 of the source HTML the new run was generated from.</summary>
        public string SourceHtmlSha256 { get; set; } = "";

        /// <summary>Size of the source HTML in bytes.</summary>
        public long SourceHtmlSizeBytes { get; set; }

        /// <summary>
        /// Pipeline errors (bad HTML, download failure, …). When non-empty the project is untouched
        /// and the user may retry (plan §D4.5).
        /// </summary>
        public List<string> Errors { get; set; } = new List<string>();

        public bool Succeeded => Errors.Count == 0;
    }

    /// <summary>
    /// An asset staged in memory during the re-import pipeline run instead of being written into the
    /// project (plan §D4.3; the <c>LoadWebAssets</c> staging callback, <c>LSBParser.cs:647</c>).
    /// </summary>
    public class StagedAsset
    {
        public Bitmap Bitmap { get; set; }

        /// <summary>The source URL the asset was fetched from.</summary>
        public string Url { get; set; } = "";

        /// <summary>Asset group; "LSB" for import assets (plan §D6.2).</summary>
        public string Group { get; set; } = "LSB";
    }
}
