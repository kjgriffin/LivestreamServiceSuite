using AngleSharp.Dom;

using System.Collections.Generic;

namespace LutheRun.ReImport
{
    /// <summary>
    /// One importable chunk of generated Xenon — the generated code for a single element, or a
    /// non-element system region (header, seasonal macros, pilot block, boilerplate).
    ///
    /// Extends the shape of <see cref="LutheRun.Wizard.XenonChunkMappedToSource"/> (the chunk model
    /// precedent at <c>LutheRun\Wizard\LSBReCompiler.cs:90</c>) with tracked-unit identity
    /// (plan §D1) and diff state (plan §D5).
    ///
    /// In v2 the generated text carries no in-source markers (G1): chunk boundaries come from the
    /// snapshot's tracking index on the BASE side, the run's emission chunks on the NEW side, and
    /// the re-anchor engine against the live project files on the CURRENT side. This object is what
    /// <see cref="ChunkAligner"/>, the three-way differ and the merge runner operate on.
    /// </summary>
    public class ImportChunk
    {
        /// <summary>Unit id, e.g. "el-0007" for an element or "sys:header" for a system region. Unique within one file's index.</summary>
        public string Id { get; set; } = "";

        /// <summary>Element type name (e.g. "LSBElementHymn"); for system regions this carries the region kind.</summary>
        public string Type { get; set; } = "";

        /// <summary>LSB block type (e.g. "HYMN"); empty for system regions.</summary>
        public string BlockType { get; set; } = "";

        /// <summary>
        /// Element order in the source service. A per-run sequence number and therefore unstable
        /// across runs (plan §D2) — use <see cref="Fingerprint"/> for cross-run identity.
        /// </summary>
        public int ElementOrder { get; set; }

        /// <summary>Whether the element was added by inference (the unit record's AddedByInference flag).</summary>
        public bool Inferred { get; set; }

        /// <summary>The unit's src identity: the first 16 hex chars of the source-HTML element fingerprint (the aligner's exact-match key).</summary>
        public string SourceFingerprint { get; set; } = "";

        /// <summary>
        /// Generator string — the unit record's Generator, verbatim from the emission chunk or the
        /// snapshot index (the full string lives in the snapshot).
        /// </summary>
        public string Generator { get; set; } = "";

        /// <summary>
        /// Deterministic cross-run identity (plan §D2): the sha1 hex fingerprint. Stable across
        /// re-import generations even as unit ids and element order change.
        /// </summary>
        public string Fingerprint { get; set; } = "";

        /// <summary>The chunk's Xenon code — its verbatim body lines within the tracked range (v2 §D5).</summary>
        public string XenonCode { get; set; } = "";

        /// <summary>
        /// A single live source DOM node this chunk was generated from — the element's parent
        /// source element when the parser set one, otherwise the FIRST of its source elements.
        /// An element that consolidates several source DOM nodes (the CopyTitle titlepage: date
        /// + occasion captions + acknowledgments) bridges only its first node here; its FULL
        /// concatenated markup lives in <see cref="SourceHtml"/> (and the 4 KB
        /// <see cref="SourceHtmlPreview"/>). Pipeline-only (not part of the snapshot, which
        /// stores a <see cref="SourceHtmlPreview"/> instead).
        /// </summary>
        public IElement Source { get; set; }

        /// <summary>1-based first body line of the chunk in the file it was built from. A convenience hint for UI jump-to-position.</summary>
        public int LineStart { get; set; }

        /// <summary>1-based last body line of the chunk (or the insertion point for an empty body) in the file it was built from.</summary>
        public int LineEnd { get; set; }

        /// <summary>True when the chunk corresponds to a tracked unit (element or system region); false for user-owned text with no tracking (plan §7 R2).</summary>
        public bool Marked { get; set; }

        /// <summary>
        /// True when the chunk's identity record is incomplete or non-normative (missing/short src,
        /// id outside the <c>el-</c>/<c>sys:</c>/<c>aux:</c> shape). Flagged chunks are surfaced in
        /// the report and never auto-merged (plan §7 R2: "flagged <c>malformed</c> … never
        /// auto-merged").
        /// </summary>
        public bool Malformed { get; set; }

        /// <summary>Asset names referenced by the chunk's text (e.g. "Hymn_491_O Lord_0_7").</summary>
        public List<string> AssetNames { get; set; } = new List<string>();

        /// <summary>
        /// Normalized preview of the source-HTML element, for the UI's "why did this change?" display
        /// (plan §D5, G4).
        /// </summary>
        public string SourceHtmlPreview { get; set; } = "";

        /// <summary>
        /// The element's FULL source outer HTML (untruncated) — the untruncated twin of
        /// <see cref="SourceHtmlPreview"/>. Pipeline-only: populated by
        /// <see cref="PipelineRunner.BridgeSourceElements"/> from the live DOM. The differ's
        /// "source changed?" test compares it with the snapshot's
        /// <see cref="SnapshotElementSourceHtml.FullHtml"/> — the two 4 KB previews alone
        /// misclassify long elements (hymns with images, long readings) whose first 4 KB match.
        /// </summary>
        public string SourceHtml { get; set; } = "";

        /// <summary>
        /// The diff outcome, assigned by the three-way differ (plan §D5). Not meaningful before a diff runs.
        /// </summary>
        public ChunkClassification Classification { get; set; }

        /// <summary>
        /// True when identity was resolved by the LCS/similarity fallback rather than an exact
        /// fingerprint match (plan §D2 step 2).
        /// </summary>
        public bool IdentityGuess { get; set; }
    }
}
