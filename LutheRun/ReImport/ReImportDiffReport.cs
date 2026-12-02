using System.Collections.Generic;

namespace LutheRun.ReImport
{
    /// <summary>
    /// The assembled three-way diff for one re-import (plan §D5) — the DTO the diff UI binds to
    /// (plan §5.2). Skeleton (W0.2): shape only — assembled by W3.5.
    /// </summary>
    public class ReImportDiffReport
    {
        // --- Summary bar (plan §5.2: "N elements: x unchanged · y updated · z conflicts · a added · r removed") ---

        public int UnchangedCount { get; set; }
        public int GeneratedUpdatedCount { get; set; }
        public int UserEditedCount { get; set; }
        public int ConflictCount { get; set; }
        public int AddedCount { get; set; }
        public int RemovedCount { get; set; }
        public int UserOwnedCount { get; set; }

        /// <summary>Number of changed settings (plan §5.2: "options: k changed").</summary>
        public int OptionsChangedCount { get; set; }

        /// <summary>The changed settings, for the review panel (plan §10.3 pre-warn uses <see cref="OptionChange.AffectsElementCount"/>).</summary>
        public List<OptionChange> OptionChanges { get; set; } = new List<OptionChange>();

        /// <summary>Whether the source HTML changed between the snapshot and the new run (plan §5.2: "source HTML: changed|identical").</summary>
        public bool SourceHtmlChanged { get; set; }

        /// <summary>Source-HTML sha256 from the snapshot.</summary>
        public string SnapshotSourceHtmlSha256 { get; set; } = "";

        /// <summary>Source-HTML sha256 of the new run.</summary>
        public string NewSourceHtmlSha256 { get; set; } = "";

        // --- Detail ---

        /// <summary>One entry per aligned element (or region), in new (THEIRS) document order (plan §5.2 element list).</summary>
        public List<ElementDiff> Elements { get; set; } = new List<ElementDiff>();

        /// <summary>The asset delta for the final text (plan §D6.2).</summary>
        public AssetDelta Assets { get; set; } = new AssetDelta();

        /// <summary>The underlying pipeline result the diff was computed from (kept for the Apply step, plan §D6).</summary>
        public ReImportResult Result { get; set; }

        /// <summary>
        /// The re-anchor output this diff was computed from (element-tracking-v2.plan.md §D4) — one
        /// resolution per tracked unit plus the main file's user-owned runs. Always set by
        /// <see cref="ThreeWayChunkDiffer"/> (possibly empty). Phase C's merge reads the keep-current
        /// bodies and user-owned slots from here — no text parsing (v2).
        /// </summary>
        public ReanchorResult Reanchor { get; set; }
    }

    /// <summary>The diff state and user decisions for one aligned element (or region) — or, from the
    /// aux-file file pass on (reimport-multifile.plan.md D2/D3), one whole aux file.</summary>
    public class ElementDiff
    {
        /// <summary>The aligned chunk (identity, provenance).</summary>
        public ImportChunk Chunk { get; set; }

        /// <summary>
        /// The file this entry belongs to — the snapshot's target-file name for main-file entries and
        /// the aux file name for whole-file aux entries (reimport-multifile.plan.md D5). Empty when
        /// unknown (no snapshot, or an empty <c>TargetFile</c>). The UI groups entries by this value
        /// into section headers (Phase D); the engine stays project-blind — the main-file name travels
        /// via the snapshot's <see cref="ImportSnapshot.TargetFile"/>, never a project read.
        /// </summary>
        public string FileName { get; set; } = "";

        /// <summary>The classification outcome (plan §D5).</summary>
        public ChunkClassification Classification { get; set; }

        /// <summary>True when identity was resolved by the fallback alignment (plan §D2 step 2) — shown as an "identity guess" badge.</summary>
        public bool IdentityGuess { get; set; }

        /// <summary>BASE-side text of this chunk.</summary>
        public string BaseText { get; set; } = "";

        /// <summary>OURS-side text of this chunk.</summary>
        public string CurrentText { get; set; } = "";

        /// <summary>THEIRS-side text of this chunk.</summary>
        public string NewText { get; set; } = "";

        // --- Per-side line ranges (element-tracking-v2.plan.md §D4, additive) -------------------
        // 1-based inclusive in each side's own file; 0/0 when that side is absent. BASE from the
        // snapshot index / base-chunk geometry, CURRENT from the re-anchor region, NEW from the
        // chunk-list geometry (§D2). The UI reads spans from these ranges directly — no text search (§D7).

        /// <summary>BASE-side start line in the BASE file; 0 when absent.</summary>
        public int BaseStartLine { get; set; }

        /// <summary>BASE-side end line in the BASE file; 0 when absent.</summary>
        public int BaseEndLine { get; set; }

        /// <summary>CURRENT-side start line in the current main file (or aux file); 0 when absent.</summary>
        public int CurrentStartLine { get; set; }

        /// <summary>CURRENT-side end line in the current main file (or aux file); 0 when absent.</summary>
        public int CurrentEndLine { get; set; }

        /// <summary>NEW-side start line in the new text (or aux file); 0 when absent.</summary>
        public int NewStartLine { get; set; }

        /// <summary>NEW-side end line in the new text (or aux file); 0 when absent.</summary>
        public int NewEndLine { get; set; }

        // --- Re-anchor status flags (element-tracking-v2.plan.md §D4/§D7, additive) ---------

        /// <summary>
        /// True when this entry's OURS-side resolution was Relocated (§D3 step 3) — the element was
        /// moved in the user's project. The UI shows a "moved" badge (plan §D4); per §D8 it is never
        /// auto-adopted or auto-deleted on the relocation guess alone. False for ADDED / USER_OWNED
        /// entries and aux-file entries (no alignment).
        /// </summary>
        public bool Relocated { get; set; }

        /// <summary>
        /// True when this unit's BASE↔CURRENT mapping ran in degraded positional-alignment mode
        /// (§D8 — the line-LCS cap was exceeded): keep-current is forced as the default and the UI
        /// shows a badge plus a report banner. False for ADDED / USER_OWNED entries and aux-file
        /// entries (no alignment).
        /// </summary>
        public bool TrackingDegraded { get; set; }

        /// <summary>
        /// The BASE-side element's FULL source markup — the snapshot's
        /// <see cref="SnapshotElementSourceHtml.FullHtml"/> (the 4 KB <c>PreviewHtml</c> as
        /// fallback for snapshots written before that field existed), resolved by
        /// <see cref="ThreeWayChunkDiffer"/> against the BASE chunk's snapshot element.
        /// <para>
        /// Authoritative for the diff window's BASE preview: the lookup is keyed by the BASE
        /// chunk, so it also resolves on elements whose fingerprint changed between runs (a
        /// hymn number change, an edited reading) — the cases where the entry's own chunk
        /// (its THEIRS copy) no longer matches any snapshot element. Empty when the element
        /// has no BASE counterpart (ADDED) or the snapshot predates the full-markup field.
        /// </para>
        /// </summary>
        public string BaseSourceHtml { get; set; } = "";

        /// <summary>
        /// Line-level hunks within the chunk (plan §D5) — for display and for hunk-level adopt/keep
        /// decisions on CONFLICT / GENERATED_UPDATED (advanced "Decide per hunk" mode).
        /// </summary>
        public List<Hunk> Hunks { get; set; } = new List<Hunk>();

        /// <summary>
        /// The three-way (BASE / CURRENT / NEW) line-aligned rows for this element
        /// (reimport-diff-engine-spec §3.5) — the row model the kdiff3-style three-pane viewer
        /// renders (W5.3). Filled for EVERY entry by <see cref="ThreeWayChunkDiffer"/> (empty list
        /// when a side has no text), so the display can render USER_EDITED / REMOVED / USER_OWNED
        /// rows too.
        /// <para>
        /// Additive — the 2-way <see cref="Hunks"/> contract (hand-merge prefill via
        /// <c>ComposeHandMerged</c> and the splice) stays byte-exact and load-bearing; this
        /// property is the display/decision layer on top of it.
        /// </para>
        /// </summary>
        public List<ThreeWayLineRow> ThreeWayLines { get; set; } = new List<ThreeWayLineRow>();

        /// <summary>
        /// The default change hunks over <see cref="ThreeWayLines"/> (spec §3.3, default context
        /// ±3) — the display's starting hunk list before any user-driven splits (spec §3.4).
        /// </summary>
        public List<ThreeWayHunk> ThreeWayHunks { get; set; } = new List<ThreeWayHunk>();

        /// <summary>
        /// Why the chunk changed (plan §D5, G4) — e.g. "stanza text changed in source" vs.
        /// "no source change — generator/options change".
        /// </summary>
        public string ChangeReason { get; set; } = "";

        /// <summary>The user's decision for this element (plan §5.2 detail pane).</summary>
        public ChunkDecision Decision { get; set; } = ChunkDecision.Default;

        /// <summary>When <see cref="Decision"/> is <see cref="ChunkDecision.HandMerged"/>, the user's merged text.</summary>
        public string HandMergedText { get; set; } = "";
    }

    /// <summary>The user's per-element choice (defaults per plan §D5).</summary>
    public enum ChunkDecision
    {
        /// <summary>Apply the classification's default action.</summary>
        Default,

        /// <summary>Adopt the new (THEIRS) text.</summary>
        AdoptNew,

        /// <summary>Keep the current (OURS) text.</summary>
        KeepCurrent,

        /// <summary>Use the user's <see cref="ElementDiff.HandMergedText"/>.</summary>
        HandMerged,

        /// <summary>Remove the element from the project (for REMOVED classifications).</summary>
        Delete,
    }

    /// <summary>A line-level diff hunk within an aligned chunk (plan §D5; produced by the Myers-style utility in W3.2).</summary>
    public class Hunk
    {
        /// <summary>True when this hunk is a change (add/remove/modify); false for context lines.</summary>
        public bool IsChange { get; set; }

        /// <summary>
        /// 1-based line number (in the OURS text) of the hunk's first line, when that line exists
        /// on the OURS side (an equal line or a deletion); 0 when the hunk begins with a THEIRS
        /// insertion (its first line exists only on the THEIRS side).
        /// </summary>
        public int CurrentStartLine { get; set; }

        /// <summary>Number of lines on the OURS side.</summary>
        public int CurrentLineCount { get; set; }

        /// <summary>
        /// 1-based line number (in the THEIRS text) of the hunk's first line, when that line
        /// exists on the THEIRS side (an equal line or an insertion); 0 when the hunk begins with
        /// an OURS deletion (its first line exists only on the OURS side).
        /// </summary>
        public int NewStartLine { get; set; }

        /// <summary>Number of lines on the THEIRS side.</summary>
        public int NewLineCount { get; set; }

        public string CurrentText { get; set; } = "";
        public string NewText { get; set; } = "";
    }

    /// <summary>The asset delta for the final (post-decisions) text (plan §D6.2).</summary>
    public class AssetDelta
    {
        /// <summary>Referenced by the final text but not in the project → create from staged bitmaps.</summary>
        public List<string> Added { get; set; } = new List<string>();

        /// <summary>Referenced and present, but the content hash differs → replace the bitmap, keep Name/Id (plan §10.4: backup-only for v1).</summary>
        public List<AssetReplace> Replaced { get; set; } = new List<AssetReplace>();

        /// <summary>Current group-LSB assets no longer referenced → report only; optional explicit delete (NG4).</summary>
        public List<string> Orphans { get; set; } = new List<string>();
    }

    /// <summary>A single asset replacement (plan §D6.2).</summary>
    public class AssetReplace
    {
        public string Name { get; set; } = "";
        public string CurrentSha256 { get; set; } = "";
        public string NewSha256 { get; set; } = "";
    }
}
