namespace LutheRun.ReImport
{
    /// <summary>
    /// Three-way diff classification for a single aligned chunk (an element or a system region).
    /// Plan §D5. BASE = the text as generated (from the snapshot), OURS = the current project
    /// text, THEIRS = the text produced by the new pipeline run.
    /// </summary>
    public enum ChunkClassification
    {
        /// <summary>B == O == T — nothing to do.</summary>
        UNCHANGED,

        /// <summary>O == B, T != B — adopt the new text by default.</summary>
        GENERATED_UPDATED,

        /// <summary>O != B, T == B — keep the user's text by default.</summary>
        USER_EDITED,

        /// <summary>O != B, T != B, O != T — keep the user's text by default, present a 3-pane/hunk diff.</summary>
        CONFLICT,

        /// <summary>Present only in T (no base match) — adopt by default, insert at the new position.</summary>
        ADDED,

        /// <summary>Present only in B (not in T) — keep in the project by default, flag so the user may delete.</summary>
        REMOVED,

        /// <summary>Chunk has no provenance marker (user-added text) — never touched.</summary>
        USER_OWNED,
    }
}
