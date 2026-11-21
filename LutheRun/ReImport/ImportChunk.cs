using AngleSharp.Dom;

using System.Collections.Generic;

namespace LutheRun.ReImport
{
    /// <summary>
    /// One importable chunk of generated Xenon — the generated code for a single element, or a
    /// non-element system region (header, seasonal macros, pilot block, boilerplate).
    ///
    /// Extends the shape of <see cref="LutheRun.Wizard.XenonChunkMappedToSource"/> (the chunk model
    /// precedent at <c>LutheRun\Wizard\LSBReCompiler.cs:90</c>) with provenance-marker identity
    /// (plan §D1) and diff state (plan §D5).
    ///
    /// The <c>/// @lsb-import v1</c> markers in the text are the source of truth for chunk
    /// boundaries (plan §D1); this object is what the marker parser, the three-way differ and the
    /// merge runner operate on.
    /// </summary>
    public class ImportChunk
    {
        /// <summary>Marker id, e.g. "el-0007" for an element or "sys:header" for a system region. Unique within one file's text.</summary>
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

        /// <summary>Whether the element was added by inference (marker key "inf").</summary>
        public bool Inferred { get; set; }

        /// <summary>Marker key "src": the first 16 hex chars of the source-HTML element fingerprint.</summary>
        public string SourceFingerprint { get; set; } = "";

        /// <summary>
        /// Generator string (marker key "gen", sanitized to a marker-safe subset per plan §D1).
        /// The full string lives in the snapshot; the marker copy only needs to be parseable and stable.
        /// </summary>
        public string Generator { get; set; } = "";

        /// <summary>
        /// Deterministic cross-run identity (plan §D2): the sha1 hex fingerprint. Stable across
        /// re-import generations even as marker ids and element order change.
        /// </summary>
        public string Fingerprint { get; set; } = "";

        /// <summary>The chunk's Xenon code — the text between the start/end markers, excluding the markers themselves.</summary>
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

        /// <summary>1-based line of the chunk's start marker in the text it was parsed from. A convenience hint for UI jump-to-position.</summary>
        public int LineStart { get; set; }

        /// <summary>1-based line of the chunk's end marker (or the last line of an unmarked region) in the text it was parsed from.</summary>
        public int LineEnd { get; set; }

        /// <summary>True when the chunk is wrapped in <c>/// @lsb-import v1</c> markers; false for user-owned (unmarked) regions (plan §7 R2).</summary>
        public bool Marked { get; set; }

        /// <summary>
        /// True when the chunk's markers are incomplete or non-normative (missing end marker,
        /// end-marker id mismatch, id outside the ABNF <c>id-value</c> shape, unparseable attribute
        /// value). Flagged chunks are surfaced in the report and never auto-merged (plan §6.1:
        /// "flagged <c>malformed</c> … never auto-merged"; §7 R2).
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
