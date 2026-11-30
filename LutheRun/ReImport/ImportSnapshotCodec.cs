using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

using Xenon.SlideAssembly;

namespace LutheRun.ReImport
{
    /// <summary>
    /// Thrown when an <c>xtra/lsbimport</c> snapshot cannot be read: malformed JSON or base64,
    /// missing reserved entries, or a <c>formatVersion</c> this build does not implement (plan §6.2:
    /// "readers must refuse (with a clear message) versions they don't implement"). The safe
    /// degradation is re-import-blocked (plan §10.5) — the message is user-facing.
    /// </summary>
    public class ImportSnapshotFormatException : Exception
    {
        public ImportSnapshotFormatException(string message) : base(message)
        {
        }

        public ImportSnapshotFormatException(string message, Exception inner) : base(message, inner)
        {
        }
    }

    /// <summary>
    /// Writer/reader for the import snapshot's reserved <c>xtra/*</c> entries (feature-implementation-plan
    /// §D3, §6.2; W2.3). The snapshot rides inside the <c>.trusty.zip</c> via
    /// <see cref="Project.ExtraMetadata"/> (mechanism A), which <c>TrustySave</c> round-trips explicitly:
    /// <see cref="ImportSnapshot.ExtraMetadataKeyJson"/> (the JSON index, schema v1) and
    /// <see cref="ImportSnapshot.ExtraMetadataKeyBase"/> (the BASE-side text, verbatim).
    /// <para>
    /// Multi-file projects add one companion entry per aux file under
    /// <see cref="ImportSnapshot.ExtraMetadataKeyAuxPrefix"/>&lt;name&gt; — the exact generated text of each
    /// aux file, stored verbatim (reimport-multifile.plan.md D4). The entries are additive: old snapshots
    /// carry none and decode to an empty aux set without error, so no version bump.
    /// </para>
    /// <para>
    /// Values in <see cref="Project.ExtraMetadata"/> are base64-encoded byte strings (plan §D3); this codec
    /// is the only place the base64 and UTF-8 encodings are applied — <c>TrustySave</c> treats the values
    /// as opaque text.
    /// </para>
    /// <para>
    /// The codec is pure (no file I/O, no WPF): it maps a <see cref="ImportSnapshot"/> to and from the
    /// keyed strings, and adapts to/from <see cref="Project.ExtraMetadata"/>. The TrustySave round-trip
    /// itself is covered by the test suite (W2.3 exit gate: import → save → load → snapshot intact).
    /// </para>
    /// </summary>
    public static class ImportSnapshotCodec
    {
        /// <summary>
        /// JSON name of the version gate property. Checked explicitly (not just via the POCO default) so
        /// a truncated/corrupted snapshot that deserializes to partial defaults can never masquerade as
        /// an empty v1 base — a missing or non-numeric <c>formatVersion</c> is refused (plan §6.2).
        /// </summary>
        const string FormatVersionJsonName = "formatVersion";

        /// <summary>
        /// Shared serializer settings: camelCase (matching the plan §D3 JSON shape), nulls omitted on
        /// write (a valid snapshot never contains nulls), indented for inspection inside the zip.
        /// Unknown JSON properties are ignored on read (forward compatibility with future v1.x fields).
        /// </summary>
        static readonly JsonSerializerOptions JsonOptions = new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
            WriteIndented = true,
        };

        #region JSON

        /// <summary>Serializes <paramref name="snapshot"/> to the v1 JSON index (the <c>xtra/lsbimport.json</c> content, pre-base64).</summary>
        public static string Serialize(ImportSnapshot snapshot)
        {
            if (snapshot == null) throw new ArgumentNullException(nameof(snapshot));
            return JsonSerializer.Serialize(snapshot, JsonOptions);
        }

        /// <summary>
        /// Deserializes a v1 JSON index and gates on <c>formatVersion</c> (plan §6.2). Refuses — with a
        /// clear, user-facing message — malformed JSON, a missing/non-numeric version, and any version
        /// other than <see cref="ImportSnapshot.CurrentFormatVersion"/>.
        /// </summary>
        public static ImportSnapshot Deserialize(string json)
        {
            if (json == null) throw new ArgumentNullException(nameof(json));

            JsonDocument doc;
            try
            {
                doc = JsonDocument.Parse(json);
            }
            catch (JsonException ex)
            {
                throw new ImportSnapshotFormatException("Import snapshot (xtra/lsbimport.json) is not valid JSON: " + ex.Message, ex);
            }

            using (doc)
            {
                if (doc.RootElement.ValueKind != JsonValueKind.Object)
                {
                    throw new ImportSnapshotFormatException("Import snapshot (xtra/lsbimport.json) is not a JSON object.");
                }

                if (!doc.RootElement.TryGetProperty(FormatVersionJsonName, out JsonElement versionElement) ||
                    versionElement.ValueKind != JsonValueKind.Number)
                {
                    throw new ImportSnapshotFormatException(
                        "Import snapshot (xtra/lsbimport.json) is missing a numeric 'formatVersion' — refusing to read an unversioned snapshot (plan §6.2).");
                }

                int version;
                try
                {
                    version = versionElement.GetInt32();
                }
                catch (Exception ex) when (ex is FormatException or OverflowException)
                {
                    throw new ImportSnapshotFormatException("Import snapshot (xtra/lsbimport.json) 'formatVersion' is not an integer.", ex);
                }

                if (version != ImportSnapshot.CurrentFormatVersion)
                {
                    throw new ImportSnapshotFormatException(
                        $"Unsupported import snapshot formatVersion {version}; this build implements {ImportSnapshot.CurrentFormatVersion}. " +
                        "Re-import is unavailable for this project (plan §6.2: readers must refuse versions they don't implement).");
                }

                try
                {
                    ImportSnapshot snapshot = JsonSerializer.Deserialize<ImportSnapshot>(doc.RootElement, JsonOptions);
                    if (snapshot == null)
                    {
                        throw new ImportSnapshotFormatException("Import snapshot (xtra/lsbimport.json) deserialized to null.");
                    }
                    return snapshot;
                }
                catch (JsonException ex)
                {
                    throw new ImportSnapshotFormatException("Import snapshot (xtra/lsbimport.json) does not map to the v1 schema: " + ex.Message, ex);
                }
            }
        }

        #endregion

        #region encode / decode (base64 + pairing)

        /// <summary>
        /// Encodes <paramref name="snapshot"/> and <paramref name="baseText"/> into the two reserved
        /// <see cref="Project.ExtraMetadata"/> entries (values base64-encoded, plan §D3) — no aux-file
        /// companion entries.
        /// </summary>
        public static Dictionary<string, string> Encode(ImportSnapshot snapshot, string baseText)
        {
            return Encode(snapshot, baseText, null);
        }

        /// <summary>
        /// Encodes the full snapshot entry set (reimport-multifile.plan.md D4): the two reserved entries
        /// plus one companion entry per aux file — <see cref="ImportSnapshot.ExtraMetadataKeyAuxPrefix"/>
        /// &lt;name&gt;, each aux file's BASE text verbatim, base64-encoded like everything else.
        /// <para>
        /// <paramref name="auxFileContents"/> is the authoritative set: entries are written for exactly
        /// those keys (sorted by name for deterministic output), so a caller that passes an empty or null
        /// set writes no aux entries — stale companion keys from a prior import are removed by
        /// <see cref="WriteToProject"/>, not left behind. Null values are encoded as the empty string.
        /// </para>
        /// </summary>
        public static Dictionary<string, string> Encode(ImportSnapshot snapshot, string baseText, IReadOnlyDictionary<string, string> auxFileContents)
        {
            if (snapshot == null) throw new ArgumentNullException(nameof(snapshot));
            if (baseText == null) throw new ArgumentNullException(nameof(baseText));

            var entries = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                [ImportSnapshot.ExtraMetadataKeyJson] = Convert.ToBase64String(ToUtf8(Serialize(snapshot))),
                [ImportSnapshot.ExtraMetadataKeyBase] = Convert.ToBase64String(ToUtf8(baseText)),
            };

            if (auxFileContents != null)
            {
                foreach (string name in auxFileContents.Keys.OrderBy(n => n, StringComparer.Ordinal))
                {
                    string text;
                    if (!auxFileContents.TryGetValue(name, out text))
                    {
                        continue; // defensive — a key that vanished mid-iteration is skipped, not thrown on
                    }

                    entries[ImportSnapshot.ExtraMetadataKeyAuxPrefix + name] = Convert.ToBase64String(ToUtf8(text ?? ""));
                }
            }

            return entries;
        }

        /// <summary>
        /// Decodes the reserved entries back into a <see cref="ImportSnapshot"/> with
        /// <see cref="ImportSnapshot.BaseText"/> populated from the BASE entry (plan §D3 pairing) and
        /// <see cref="ImportSnapshot.AuxFileContents"/> populated from every
        /// <see cref="ImportSnapshot.ExtraMetadataKeyAuxPrefix"/>&lt;name&gt; companion entry
        /// (reimport-multifile.plan.md D4). Refuses with a clear message when either reserved entry is
        /// missing, its base64 is corrupt, the JSON is malformed, or the <c>formatVersion</c> is not
        /// implemented (see <see cref="Deserialize"/>).
        /// <para>
        /// The aux companion entries are additive and degrade rather than refuse: old snapshots carry
        /// none and decode to an empty set without error, and a corrupt or missing companion entry for
        /// one aux file is skipped — the differ degrades that file per D3 (no recorded BASE →
        /// USER_EDITED keep-current + note) instead of blocking re-import of the whole project
        /// (Q2's "safe degradation" philosophy).
        /// </para>
        /// </summary>
        public static ImportSnapshot Decode(Dictionary<string, string> extraMetadata)
        {
            if (extraMetadata == null) throw new ArgumentNullException(nameof(extraMetadata));

            if (!extraMetadata.TryGetValue(ImportSnapshot.ExtraMetadataKeyJson, out string jsonBase64))
            {
                throw new ImportSnapshotFormatException(
                    "Project is missing the xtra/lsbimport.json snapshot entry — no previous LSB import is recorded, so re-import is unavailable (plan §10.5).");
            }
            if (!extraMetadata.TryGetValue(ImportSnapshot.ExtraMetadataKeyBase, out string baseBase64))
            {
                throw new ImportSnapshotFormatException(
                    "Project is missing the xtra/lsbimport-base.xenon entry — the snapshot is incomplete and cannot be used for a 3-way merge (plan §D3).");
            }

            ImportSnapshot snapshot = Deserialize(FromBase64(jsonBase64, ImportSnapshot.ExtraMetadataKeyJson));
            snapshot.BaseText = FromBase64(baseBase64, ImportSnapshot.ExtraMetadataKeyBase);

            // Aux-file companion entries (reimport-multifile.plan.md D4): additive — old snapshots carry
            // none and decode to an empty set. A corrupt entry is skipped, not refused: the differ
            // degrades that file per D3 instead of blocking re-import for the whole project.
            foreach (var kv in extraMetadata)
            {
                if (!kv.Key.StartsWith(ImportSnapshot.ExtraMetadataKeyAuxPrefix, StringComparison.Ordinal))
                {
                    continue;
                }
                string name = kv.Key.Substring(ImportSnapshot.ExtraMetadataKeyAuxPrefix.Length);
                if (name.Length == 0)
                {
                    continue; // the bare prefix itself is not a file entry
                }
                try
                {
                    snapshot.AuxFileContents[name] = FromBase64(kv.Value, kv.Key);
                }
                catch (ImportSnapshotFormatException)
                {
                    // skip this entry — degrade per D3 (no recorded BASE for this file)
                }
            }

            return snapshot;
        }

        /// <summary>
        /// Guard form of <see cref="Decode"/> for the re-import entry (plan §D4.1: "If none → re-import
        /// is unavailable"): returns false with a clear message instead of throwing.
        /// </summary>
        public static bool TryDecode(Dictionary<string, string> extraMetadata, out ImportSnapshot snapshot, out string error)
        {
            snapshot = null;
            if (extraMetadata == null || extraMetadata.Count == 0)
            {
                error = "No LSB import snapshot found in the project — re-import is unavailable until the service is imported again with a snapshot-capable build (plan §10.5).";
                return false;
            }
            try
            {
                snapshot = Decode(extraMetadata);
                error = null;
                return true;
            }
            catch (ImportSnapshotFormatException ex)
            {
                error = ex.Message;
                return false;
            }
        }

        #endregion

        #region Project adapters (mechanism A)

        /// <summary>
        /// Writes the snapshot into <see cref="Project.ExtraMetadata"/> for the next
        /// <c>TrustySave</c>. Replaces only SlideCreater's reserved keys (the JSON index, the BASE
        /// text, and any stale <see cref="ImportSnapshot.ExtraMetadataKeyAuxPrefix"/>&lt;name&gt;
        /// companion entries) — other namespaced <c>xtra/*</c> keys owned by other consumers (plan §D3)
        /// are left untouched. The project is marked dirty by the caller (W4.2 glue); this method
        /// mutates state only. No aux-file companion entries are written.
        /// </summary>
        public static void WriteToProject(Project proj, ImportSnapshot snapshot, string baseText)
        {
            WriteToProject(proj, snapshot, baseText, null);
        }

        /// <summary>
        /// Writes the full snapshot entry set (reimport-multifile.plan.md D4): the two reserved keys
        /// plus one companion entry per aux file in <paramref name="auxFileContents"/>. Stale
        /// <see cref="ImportSnapshot.ExtraMetadataKeyAuxPrefix"/>&lt;name&gt; entries from a prior
        /// import are removed first — the caller's dictionary is authoritative for what this snapshot
        /// records, so an aux file that was generated by an earlier import but not this one does not
        /// leave a stale BASE entry behind. A null <paramref name="auxFileContents"/> writes no aux
        /// entries (and removes any stale ones). Other namespaced <c>xtra/*</c> keys are left
        /// untouched; the project is marked dirty by the caller.
        /// </summary>
        public static void WriteToProject(Project proj, ImportSnapshot snapshot, string baseText, IReadOnlyDictionary<string, string> auxFileContents)
        {
            if (proj == null) throw new ArgumentNullException(nameof(proj));
            Dictionary<string, string> entries = Encode(snapshot, baseText, auxFileContents);

            if (proj.ExtraMetadata == null)
            {
                proj.ExtraMetadata = new Dictionary<string, string>(StringComparer.Ordinal);
            }
            List<string> staleAuxKeys = null;
            foreach (string key in proj.ExtraMetadata.Keys)
            {
                if (key.StartsWith(ImportSnapshot.ExtraMetadataKeyAuxPrefix, StringComparison.Ordinal))
                {
                    if (staleAuxKeys == null)
                    {
                        staleAuxKeys = new List<string>();
                    }
                    staleAuxKeys.Add(key);
                }
            }
            if (staleAuxKeys != null)
            {
                foreach (string key in staleAuxKeys)
                {
                    proj.ExtraMetadata.Remove(key);
                }
            }
            foreach (var entry in entries)
            {
                proj.ExtraMetadata[entry.Key] = entry.Value;
            }
        }

        /// <summary>Reads and decodes the snapshot from <see cref="Project.ExtraMetadata"/> (throws; see <see cref="TryReadFromProject"/>).</summary>
        public static ImportSnapshot ReadFromProject(Project proj)
        {
            if (proj == null) throw new ArgumentNullException(nameof(proj));
            return Decode(proj.ExtraMetadata);
        }

        /// <summary>Guard form of <see cref="ReadFromProject"/>: false + clear message when the project has no usable snapshot.</summary>
        public static bool TryReadFromProject(Project proj, out ImportSnapshot snapshot, out string error)
        {
            if (proj == null) throw new ArgumentNullException(nameof(proj));
            return TryDecode(proj.ExtraMetadata, out snapshot, out error);
        }

        #endregion

        #region encoding helpers

        /// <summary>UTF-8 bytes without BOM (the plan §6.2 hash/encoding rule: UTF-8).</summary>
        static byte[] ToUtf8(string text) => Encoding.UTF8.GetBytes(text);

        /// <summary>UTF-8 string from bytes (tolerates a leading BOM if one is ever present).</summary>
        static string FromUtf8(byte[] bytes) => Encoding.UTF8.GetString(bytes);

        static string FromBase64(string base64, string key)
        {
            byte[] bytes;
            try
            {
                bytes = Convert.FromBase64String(base64);
            }
            catch (FormatException ex)
            {
                throw new ImportSnapshotFormatException($"Project metadata entry {key} is not valid base64 — the snapshot is corrupt.", ex);
            }
            return FromUtf8(bytes);
        }

        #endregion
    }
}
