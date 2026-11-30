using System;
using System.Collections.Generic;
using System.Text.Json.Serialization;

namespace LutheRun.ReImport
{
    /// <summary>
    /// The import snapshot: the BASE-side index of a previous LSB import, stored inside the project
    /// as the reserved in-zip entries <see cref="ExtraMetadataKeyJson"/> and
    /// <see cref="ExtraMetadataKeyBase"/> (plan §D3, mechanism A; decided plan §10.7).
    ///
    /// This is the JSON side (schema v1, plan §D3). The BASE text itself lives in the companion
    /// <c>xtra/lsbimport-base.xenon</c> entry — the exact text of the target file as generated,
    /// stored verbatim (plan §D3). The reader (W2.3) pairs the two and populates
    /// <see cref="BaseText"/>.
    ///
    /// The snapshot is overwritten on each merge — v1 has no multi-generation history (plan §10.1).
    /// </summary>
    public class ImportSnapshot
    {
        /// <summary>Reserved <c>Project.ExtraMetadata</c> / zip key for the JSON index.</summary>
        public const string ExtraMetadataKeyJson = "xtra/lsbimport.json";

        /// <summary>Reserved <c>Project.ExtraMetadata</c> / zip key for the BASE text (exact generated text, verbatim).</summary>
        public const string ExtraMetadataKeyBase = "xtra/lsbimport-base.xenon";

        /// <summary>
        /// Reserved <c>Project.ExtraMetadata</c> / zip key PREFIX for aux-file BASE texts
        /// (reimport-multifile.plan.md D4): one companion entry per aux file,
        /// <c>xtra/lsbimport-aux/&lt;name&gt;</c>, the exact generated text of that file stored
        /// verbatim — the same mechanism as <see cref="ExtraMetadataKeyBase"/> for the main target.
        /// </summary>
        public const string ExtraMetadataKeyAuxPrefix = "xtra/lsbimport-aux/";

        /// <summary>Current snapshot schema version.</summary>
        public const int CurrentFormatVersion = 1;

        /// <summary>JSON "$schema" value.</summary>
        public const string SchemaId = "lsbimport/1";

        /// <summary>
        /// JSON "$schema". Informational — the <see cref="FormatVersion"/> check is the real gate
        /// (plan §6.2).
        /// </summary>
        [JsonPropertyName("$schema")]
        public string Schema { get; set; } = SchemaId;

        /// <summary>JSON "formatVersion". Readers must reject versions they don't understand — the safe degradation is re-import-blocked (plan §10.5).</summary>
        public int FormatVersion { get; set; } = CurrentFormatVersion;

        /// <summary>When the import was made.</summary>
        public DateTimeOffset ImportedAtUtc { get; set; }

        /// <summary>App version that produced the import.</summary>
        public string AppVersion { get; set; } = "";

        /// <summary>The source HTML the import was generated from.</summary>
        public SnapshotSourceHtml SourceHtml { get; set; } = new SnapshotSourceHtml();

        /// <summary>The options used for the import (hash + per-setting values).</summary>
        public SnapshotOptions Options { get; set; } = new SnapshotOptions();

        /// <summary>The target Xenon file this snapshot applies to (e.g. "LSBImport.xenon", or the main file name).</summary>
        public string TargetFile { get; set; } = "";

        /// <summary>One entry per marked element chunk, in document order.</summary>
        public List<SnapshotElement> Elements { get; set; } = new List<SnapshotElement>();

        /// <summary>Non-element system regions (header, seasonal, pilot, boilerplate), in document order.</summary>
        public List<SnapshotRegion> Regions { get; set; } = new List<SnapshotRegion>();

        /// <summary>
        /// One entry per aux file — an <c>ExtraSourceFiles</c> entry the import generated (today:
        /// panel definitions, e.g. <c>LSBImport-Panels.xenon</c>; reimport-multifile.plan.md D4).
        /// Additive schema v2 field: old snapshots decode to an empty list and readers degrade per
        /// D3 (no recorded BASE → USER_EDITED keep-default + note), so no version bump.
        /// </summary>
        public List<SnapshotAuxFile> AuxFiles { get; set; } = new List<SnapshotAuxFile>();

        /// <summary>
        /// The BASE-side text of the main target (contents of <see cref="ExtraMetadataKeyBase"/>).
        /// Not part of the JSON schema — set by the reader when it pairs the two zip entries.
        /// </summary>
        [JsonIgnore]
        public string BaseText { get; set; } = "";

        /// <summary>
        /// The BASE-side texts of the aux files (contents of the
        /// <see cref="ExtraMetadataKeyAuxPrefix"/>&lt;name&gt; companion entries), keyed by file name.
        /// Not part of the JSON schema — populated by the reader when it pairs the companion
        /// entries, mirroring <see cref="BaseText"/>. Empty for old snapshots (pre-aux-files) and
        /// for files whose entry is missing or unreadable — the differ degrades per D3 in that case
        /// (no recorded BASE → USER_EDITED keep-default + note). Never null.
        /// </summary>
        [JsonIgnore]
        public Dictionary<string, string> AuxFileContents { get; set; } = new Dictionary<string, string>(StringComparer.Ordinal);
    }

    /// <summary>JSON "sourceHtml" object.</summary>
    public class SnapshotSourceHtml
    {
        public string FileName { get; set; } = "";
        public string Sha256 { get; set; } = "";
        public long SizeBytes { get; set; }
    }

    /// <summary>JSON "options" object (plan §D3 options hash rules).</summary>
    public class SnapshotOptions
    {
        /// <summary>SHA-256 over the canonical options form.</summary>
        public string Sha256 { get; set; } = "";

        /// <summary>Per-setting values, keyed by property name (all <c>[BoolSetting]</c> bools — plan §D3 JSON shape).</summary>
        public Dictionary<string, bool> Settings { get; set; } = new Dictionary<string, bool>();
    }

    /// <summary>JSON "elements[]" entry — the BASE-side index for one element chunk.</summary>
    public class SnapshotElement
    {
        public string Id { get; set; } = "";

        /// <summary>The deterministic cross-run identity (plan §D2).</summary>
        public string Fingerprint { get; set; } = "";

        public string Type { get; set; } = "";
        public string BlockType { get; set; } = "";
        public int ElementOrder { get; set; }
        public bool AddedByInference { get; set; }
        public bool FilteredFromOutput { get; set; }
        public string Generator { get; set; } = "";

        public SnapshotElementSourceHtml SourceHtml { get; set; } = new SnapshotElementSourceHtml();

        /// <summary>Content identity of the BASE-side chunk text (for the diff, and for detecting user edits by hash).</summary>
        public SnapshotElementBaseChunk BaseChunk { get; set; } = new SnapshotElementBaseChunk();

        /// <summary>Asset names the chunk references.</summary>
        public List<string> Assets { get; set; } = new List<string>();
    }

    /// <summary>JSON "elements[].sourceHtml" object.</summary>
    public class SnapshotElementSourceHtml
    {
        public string Sha256 { get; set; } = "";

        /// <summary>
        /// The 4 KB-truncated display preview (plan §6.2: "truncated to 4 KB") — kept for backward
        /// compatibility and as a fallback when <see cref="FullHtml"/> is absent (old snapshots).
        /// </summary>
        public string PreviewHtml { get; set; } = "";

        /// <summary>
        /// The element's FULL source outer HTML (untruncated) — the diff window's BASE-side rendered
        /// preview for elements whose source markup exceeds the 4 KB preview bound (hymns with
        /// images, long readings). Old snapshots (pre-this-field) decode to an empty string; the
        /// reader/UI falls back to <see cref="PreviewHtml"/> in that case. POCO round-trips with no
        /// schema/version change (plan §6.2 backward-compat: readers accept a missing field as empty).
        /// </summary>
        public string FullHtml { get; set; } = "";
    }

    /// <summary>JSON "elements[].baseChunk" object.</summary>
    public class SnapshotElementBaseChunk
    {
        public int LineCount { get; set; }
        public string Sha256 { get; set; } = "";
    }

    /// <summary>JSON "regions[]" entry — a non-element system region of the generated text.</summary>
    public class SnapshotRegion
    {
        public string Id { get; set; } = "";
        public int StartLine { get; set; }
        public int EndLine { get; set; }
        public string Sha256 { get; set; } = "";
    }

    /// <summary>
    /// JSON "auxFiles[]" entry — the BASE-side index for one aux file (reimport-multifile.plan.md D4),
    /// mirroring <see cref="SnapshotElementBaseChunk"/>: content identity of the whole-file BASE text.
    /// The text itself lives in the companion <c>xtra/lsbimport-aux/&lt;name&gt;</c> entry, verbatim.
    /// </summary>
    public class SnapshotAuxFile
    {
        /// <summary>The aux file name (an <c>ExtraSourceFiles</c> key, e.g. "LSBImport-Panels.xenon").</summary>
        public string Name { get; set; } = "";

        /// <summary>Content identity of the BASE-side whole-file text (plan §6.2 hash rule).</summary>
        public string Sha256 { get; set; } = "";

        /// <summary>The line count of the BASE-side whole-file text.</summary>
        public int LineCount { get; set; }
    }
}
