using System;
using System.Collections.Generic;
using System.Text.Json.Serialization;

namespace LutheRun.ReImport
{
    /// <summary>
    /// The import snapshot: the BASE-side tracking index of a previous LSB import, stored inside
    /// the project as the reserved in-zip entries <see cref="ExtraMetadataKeyJson"/> and
    /// <see cref="ExtraMetadataKeyBase"/> (plan §D3, mechanism A; decided plan §10.7).
    ///
    /// This is the JSON side (schema v2, element-tracking-v2.plan.md §D1): one unified
    /// <see cref="TrackedUnits"/> array covering every generated unit — per-element units and
    /// system regions of the main target file (per-line ranges) plus whole-file units for each aux
    /// file. The BASE texts themselves live in the companion entries —
    /// <c>xtra/lsbimport-base.xenon</c> for the main target and one
    /// <c>xtra/lsbimport-aux/&lt;name&gt;</c> entry per aux file — stored verbatim (plan §D3). The
    /// reader pairs them into <see cref="BaseText"/> / <see cref="AuxFileContents"/>.
    ///
    /// Ranges are 1-based inclusive and describe the BASE files only, which are immutable once
    /// written — they can never rot. CURRENT-side geometry is always derived fresh by the re-anchor
    /// engine (element-tracking-v2.plan.md §D3). The snapshot is overwritten on each merge — there
    /// is no multi-generation history (plan §10 decision 1).
    /// </summary>
    public class ImportSnapshot
    {
        /// <summary>Reserved <c>Project.ExtraMetadata</c> / zip key for the JSON index.</summary>
        public const string ExtraMetadataKeyJson = "xtra/lsbimport.json";

        /// <summary>Reserved <c>Project.ExtraMetadata</c> / zip key for the BASE text (exact generated text, verbatim).</summary>
        public const string ExtraMetadataKeyBase = "xtra/lsbimport-base.xenon";

        /// <summary>
        /// Reserved <c>Project.ExtraMetadata</c> / zip key PREFIX for aux-file BASE texts: one
        /// companion entry per aux file, <c>xtra/lsbimport-aux/&lt;name&gt;</c>, the exact generated
        /// text of that file stored verbatim — the same mechanism as <see cref="ExtraMetadataKeyBase"/>
        /// for the main target.
        /// </summary>
        public const string ExtraMetadataKeyAuxPrefix = "xtra/lsbimport-aux/";

        /// <summary>Current snapshot schema version.</summary>
        public const int CurrentFormatVersion = 2;

        /// <summary>JSON "$schema" value.</summary>
        public const string SchemaId = "lsbimport/2";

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

        /// <summary>
        /// The unified tracking index (schema v2, element-tracking-v2.plan.md §D1): one entry per
        /// generated unit — <c>element</c> and <c>region</c> units of the main target file plus
        /// whole-file <c>auxfile</c> units. Ordered by file (target file first, then aux files
        /// name-sorted) and within a file by <see cref="TrackedUnit.StartLine"/>.
        /// </summary>
        public List<TrackedUnit> TrackedUnits { get; set; } = new List<TrackedUnit>();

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
        /// entries, mirroring <see cref="BaseText"/>. Never null.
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

    /// <summary>
    /// One entry of the unified tracking index (schema v2 "trackedUnits[]", element-tracking-v2.plan.md
    /// §D1). A unit is a contiguous generated region with an identity and exact BASE-file geometry:
    /// <see cref="KindElement"/> / <see cref="KindRegion"/> units are per-line ranges of the main
    /// target file; <see cref="KindAuxFile"/> units are whole aux files (always lines 1..lineCount).
    /// Element-only fields (<see cref="Fingerprint"/>, <see cref="Type"/>, …) are null for the other
    /// kinds and omitted from the JSON. Bodies are NOT stored per unit — the verbatim BASE files
    /// already contain every body; ranges + hashes suffice (plan §D1).
    /// </summary>
    public class TrackedUnit
    {
        /// <summary>Unit kind: a generated element of the main target file.</summary>
        public const string KindElement = "element";

        /// <summary>Unit kind: a non-element system region (header, seasonal, pilot, boilerplate) of the main target file.</summary>
        public const string KindRegion = "region";

        /// <summary>Unit kind: a whole aux file (the file itself is the tracked unit).</summary>
        public const string KindAuxFile = "auxfile";

        /// <summary>
        /// The unit id: <c>el-XXXX</c> for elements, <c>sys:&lt;name&gt;</c> for regions, and
        /// <c>aux:&lt;name&gt;</c> for whole-file units.
        /// Unique within one file's index.
        /// </summary>
        public string Id { get; set; } = "";

        /// <summary><see cref="KindElement"/> | <see cref="KindRegion"/> | <see cref="KindAuxFile"/>.</summary>
        public string Kind { get; set; } = "";

        /// <summary>Which file the range is in — the target file name for main units, the aux file's own name for auxfile units.</summary>
        public string File { get; set; } = "";

        /// <summary>1-based inclusive start line, in this file as it was at BASE time.</summary>
        public int StartLine { get; set; }

        /// <summary>1-based inclusive end line, in this file as it was at BASE time (auxfile: always the last line).</summary>
        public int EndLine { get; set; }

        /// <summary>The unit's line count (<c>endLine − startLine + 1</c>).</summary>
        public int LineCount { get; set; }

        /// <summary>
        /// SHA-256 hex (lowercase) of the unit's exact body slice in its BASE file: characters from
        /// the first char of <c>startLine</c> through the end of <c>endLine</c>, including that line's
        /// terminator when present (auxfile: the whole companion text). Same hash convention as plan §6.2.
        /// </summary>
        public string Sha256 { get; set; } = "";

        // --- element-only fields (null for region / auxfile units) -------------------------

        /// <summary>The deterministic cross-run identity — the full sha1 hex fingerprint (plan §D2). Null for non-element units.</summary>
        public string Fingerprint { get; set; }

        /// <summary>Element type name (e.g. "LSBElementHymn"). Null for non-element units.</summary>
        public string Type { get; set; }

        /// <summary>LSB block type (e.g. "HYMN"). Null for non-element units.</summary>
        public string BlockType { get; set; }

        /// <summary>Element order in the source service (per-run sequence number). Null for non-element units.</summary>
        public int? ElementOrder { get; set; }

        /// <summary>Whether the element was added by inference. Null for non-element units.</summary>
        public bool? AddedByInference { get; set; }

        /// <summary>The generator string that produced the element. Null for non-element units.</summary>
        public string Generator { get; set; }

        /// <summary>The element's source-HTML identity (sha256 + 4 KB preview + full markup). Null for non-element units.</summary>
        public SnapshotElementSourceHtml SourceHtml { get; set; }

        /// <summary>Asset names the unit references. Null for non-element units.</summary>
        public List<string> Assets { get; set; }
    }

    /// <summary>JSON "sourceHtml" object on an element unit (sha256 + 4 KB preview + full markup).</summary>
    public class SnapshotElementSourceHtml
    {
        public string Sha256 { get; set; } = "";

        /// <summary>The 4 KB-truncated display preview (plan §6.2: "truncated to 4 KB").</summary>
        public string PreviewHtml { get; set; } = "";

        /// <summary>
        /// The element's FULL source outer HTML (untruncated) — the diff window's BASE-side rendered
        /// preview for elements whose source markup exceeds the 4 KB preview bound.
        /// </summary>
        public string FullHtml { get; set; } = "";
    }
}
