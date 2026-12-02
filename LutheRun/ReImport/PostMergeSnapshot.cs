using System;
using System.Collections.Generic;
using System.Linq;

using Xenon.SlideAssembly;

namespace LutheRun.ReImport
{
    /// <summary>
    /// The outcome of one <see cref="PostMergeSnapshot.Write"/> (plan §D6.5 step 5, work item
    /// row :476). This class is never the source of an exception: every failure mode is a
    /// populated <see cref="Errors"/> list with <see cref="Succeeded"/> = false — the apply flow
    /// (W5.5) reads <c>Succeeded</c> and the lists, not exceptions (house style — cf.
    /// <see cref="AssetApplyResult"/> and <see cref="ProjectWriteResult"/>).
    /// </summary>
    public class PostMergeSnapshotResult
    {
        /// <summary>True when the snapshot was written to the project (<see cref="Errors"/> is empty).</summary>
        public bool Succeeded { get; set; }

        /// <summary>Failures (surface, never throw).</summary>
        public List<string> Errors { get; set; } = new List<string>();

        /// <summary>Non-fatal notes the UI may surface (e.g. the degraded header when the run is absent).</summary>
        public List<string> Warnings { get; set; } = new List<string>();
    }

    /// <summary>
    /// The post-merge snapshot rewrite (feature-implementation-plan.md §D6.5 step 5, work item
    /// row :476) — the UI-free function that, after a merge has been applied, overwrites the
    /// project's <see cref="ImportSnapshot"/> so the NEXT re-import diffs against THIS merge:
    /// <c>BASE = last merge</c> (plan §10 decision 1 — the snapshot is overwritten each merge,
    /// no multi-generation history, NG1).
    /// <para>
    /// The merge's construction record (<see cref="MergeResult.Units"/>) is the source of truth for
    /// the new index (element-tracking-v2.plan.md §D5/§D6): one v2 element/region unit per recorded
    /// main-text unit, in document order — the unit's identity fields plus its exact body line range
    /// and sha256 as the merge built them. The writer never re-parses the merged text: the record
    /// already carries the geometry, and the element-only data it cannot carry (stored source
    /// markup) is resolved by <see cref="ResolveStoredMarkup"/> from the prior snapshot or this run's
    /// NEW-side chunks — R6. What each entry carries:
    /// <list type="bullet">
    /// <item><b>Fingerprint</b> — the unit's 16-hex <c>src</c> identity stored verbatim (the merge
    /// record's value). The post-merge text is a MIXED-id composition (adopted chunks keep their
    /// fresh THEIRS ids, kept chunks keep their BASE ids), and the engine has no
    /// <c>ParsedLSBElement</c> list to re-fingerprint — W4.6 must not re-run the pipeline or
    /// fingerprint service elements. The 16-hex value is exactly the key the next run's consumers
    /// look up on: <see cref="ThreeWayChunkDiffer"/> indexes the snapshot's element units by their
    /// first-16-chars fingerprint (<c>OrdinalIgnoreCase</c>) against the chunk's src, and the aligner
    /// matches chunks on <c>SourceFingerprint</c> (16 hex) — so the stored value resolves on both
    /// paths.</item>
    /// <item><b>SourceHtml previews</b> — carried forward by R6 where resolvable (kept elements →
    /// the prior snapshot's stored markup; adopted elements → this run's NEW-side bridged markup),
    /// empty otherwise. Accepted degradation (G4): the next run's
    /// <see cref="ThreeWayChunkDiffer"/> compares base vs. new previews only when BOTH sides carry
    /// one, otherwise it falls back to the options heuristic.</item>
    /// <item><b>Assets</b> — the corresponding chunk's <see cref="ImportChunk.AssetNames"/> from the
    /// run's <c>NewElements</c>/<c>BaseElements</c> when that unit is resolvable by id (then by 16-hex
    /// <c>src</c>), else empty. Informational for the UI: neither the aligner nor the differ reads
    /// element-unit assets.</item>
    /// <item><b>Aux files</b> — whole-file units of kind <see cref="TrackedUnit.KindAuxFile"/>:
    /// carried forward from the prior snapshot's auxfile units for every file this merge neither
    /// applied nor deleted (D3 degradation self-heals), overlaid with one fresh unit per non-main
    /// <see cref="MergeResult.MergedFiles"/> entry (the applied text IS the file's new BASE), minus
    /// the ones in <see cref="MergeResult.DeletedFiles"/>. The companion texts follow the same
    /// carry-forward/overlay/delete over <c>xtra/lsbimport-aux/&lt;name&gt;</c> entries.</item>
    /// <item><b>Header</b> — the run's <see cref="ReImportResult.SourceHtmlFileName"/>/
    /// <see cref="ReImportResult.SourceHtmlSha256"/>/<see cref="ReImportResult.SourceHtmlSizeBytes"/>
    /// and <see cref="OptionsSnapshot"/> (sha + settings) when the run is available; empty
    /// <c>sourceHtml</c>/<c>options</c> plus a <see cref="PostMergeSnapshotResult.Warnings"/> entry
    /// when it is not (the snapshot is still written — a degraded header degrades the next run's
    /// summary lines, not the merge).</item>
    /// </list>
    /// </para>
    /// <para>
    /// Pure apart from the one write it exists to make: <see cref="ImportSnapshotCodec.WriteToProject"/>
    /// (mechanism A, plan §D3 / §10 decision 7) into the reserved
    /// <see cref="Project.ExtraMetadata"/> entries — <c>xtra/lsbimport.json</c> (the index),
    /// <c>xtra/lsbimport-base.xenon</c> (the merged text, verbatim), and the post-merge aux-file
    /// companion entries <c>xtra/lsbimport-aux/&lt;name&gt;</c>. No I/O beyond that, no UI.
    /// </para>
    /// <para>
    /// Never throws: every failure mode (null project, a null or failed
    /// <see cref="MergeResult"/>, an empty merged text, a write failure) degrades to a populated
    /// <see cref="Errors"/> entry and <see cref="PostMergeSnapshotResult.Succeeded"/> = false, and the
    /// project is left untouched — the apply flow (W5.5) surfaces the error and its backup (W4.3)
    /// remains the recovery path.
    /// </para>
    /// </summary>
    public static class PostMergeSnapshot
    {
        /// <summary>
        /// Builds the post-merge snapshot from <paramref name="mergeResult"/> (W4.1 output, including
        /// its <see cref="MergeResult.Units"/> construction record) and writes it into
        /// <paramref name="project"/> via <see cref="ImportSnapshotCodec.WriteToProject"/>. Never
        /// throws — see <see cref="PostMergeSnapshotResult"/>.
        /// </summary>
        /// <param name="project">The live project to store the snapshot in. Must not be null.</param>
        /// <param name="mergeResult">The W4.1 merge output — its <see cref="MergeResult.MergedText"/>
        /// becomes the new BASE text and its <see cref="MergeResult.Units"/> record the new index.
        /// Must be non-null and succeeded.</param>
        /// <param name="run">The run's <see cref="ReImportResult"/> (header source: source-HTML
        /// identity + options snapshot, and the asset-name source for element-unit assets). May be
        /// null — the snapshot is still written with an empty header (warning).</param>
        /// <param name="targetFile">The target Xenon file this snapshot applies to
        /// (e.g. "LSBImport.xenon" or "main.xenon").</param>
        /// <param name="appVersion">The app version that produced the merge
        /// (e.g. <c>Xenon.Versioning.Versioning.Version.ToString()</c>).</param>
        /// <param name="importedAtUtc">The merge timestamp (defaults to <c>DateTimeOffset.UtcNow</c>).</param>
        public static PostMergeSnapshotResult Write(
            Project project,
            MergeResult mergeResult,
            ReImportResult run,
            string targetFile,
            string appVersion,
            DateTimeOffset? importedAtUtc = null)
        {
            var result = new PostMergeSnapshotResult();

            // --- Input guards (never throw — the apply flow reads Succeeded, not exceptions). ---
            if (project == null)
            {
                result.Errors.Add(
                    "no project to write the post-merge snapshot to — the live project is missing (plan §D6.5 step 5); nothing was written");
                return result;
            }

            if (mergeResult == null)
            {
                result.Errors.Add(
                    "no merge result to snapshot — the merge was not run (plan §D6.5 step 5); nothing was written");
                return result;
            }

            if (!mergeResult.Succeeded)
            {
                result.Errors.Add(
                    "the merge did not succeed — the snapshot must not be rewritten against a failed merge " +
                    "(the previous snapshot stays the BASE; plan §D6.5 step 5); nothing was written");
                foreach (string mergeError in mergeResult.Errors ?? new List<string>())
                {
                    result.Errors.Add("merge error: " + mergeError);
                }
                return result;
            }

            if (string.IsNullOrEmpty(mergeResult.MergedText))
            {
                result.Errors.Add(
                    "the merge succeeded but produced no text — there is no new BASE to snapshot (plan §D6.5 step 5); nothing was written");
                return result;
            }

            if (run == null)
            {
                result.Warnings.Add(
                    "no run result was supplied — the snapshot header (sourceHtml, options) is written empty; " +
                    "the next run's diff will fall back to its defaults (plan §D6.5 step 5)");
            }

            // --- Carry-forward (R6): the project's PRIOR snapshot, still intact — the write below
            //     overwrites it, and the post-merge snapshot IS the BASE the NEXT re-import diffs
            //     against. Its element units' stored markup (FULL base HTML + 4 KB preview) is
            //     carried into the new entries where it still describes them — otherwise the next
            //     diff's BASE preview would be empty for every element (the merged text carries no
            //     element-only data). Absent on a project that has never imported (or lost the
            //     snapshot): a silent no-op (the entries simply fall back to the run's NEW-side
            //     markup or empty).
            ImportSnapshot prior = null;
            ImportSnapshotCodec.TryReadFromProject(project, out prior, out string priorError);

            // --- Build the snapshot from the merge's construction record (no parsing — §D5/§D6). ---
            ImportSnapshot snapshot = BuildSnapshot(mergeResult.Units, run, targetFile, appVersion, importedAtUtc, prior, result);

            // --- Aux files (reimport-multifile.plan.md D4/D6): the post-merge aux BASE texts. ---
            // Three sources, ascending priority:
            //   1. carry-forward — the prior snapshot's recorded auxfile units, still valid for every
            //      aux file this merge neither applied nor deleted (D3 degradation self-heals: the
            //      post-merge project keeps its aux BASEs);
            //   2. applied — this merge's non-main MergedFiles entries (D6.1): the applied text IS the
            //      file's new BASE, so it replaces any carried-forward unit (index + companion text);
            //   3. deleted — the merge's DeletedFiles are removed from both the index and the
            //      companion texts (the apply flow removes them from ExtraSourceFiles, D6).
            Dictionary<string, string> auxContents = null;
            if (prior != null)
            {
                foreach (TrackedUnit aux in prior.TrackedUnits ?? new List<TrackedUnit>())
                {
                    if (aux != null && aux.Kind == TrackedUnit.KindAuxFile)
                    {
                        snapshot.TrackedUnits.Add(aux);
                    }
                }

                if (prior.AuxFileContents != null && prior.AuxFileContents.Count > 0)
                {
                    auxContents = new Dictionary<string, string>(prior.AuxFileContents, StringComparer.Ordinal);
                }
            }

            if (mergeResult.MergedFiles != null)
            {
                foreach (string name in mergeResult.MergedFiles.Keys.Where(k => !ReImportTargets.IsMain(k)).OrderBy(n => n, StringComparer.Ordinal))
                {
                    string text;
                    if (!mergeResult.MergedFiles.TryGetValue(name, out text))
                    {
                        continue; // defensive — a key that vanished mid-iteration is skipped, not thrown on
                    }

                    text = text ?? "";
                    int lineCount = LineGeometry.CountLines(text);
                    snapshot.TrackedUnits.RemoveAll(u => u != null && u.Kind == TrackedUnit.KindAuxFile
                        && string.Equals(u.File, name, StringComparison.Ordinal));
                    snapshot.TrackedUnits.Add(new TrackedUnit
                    {
                        Id = "aux:" + name,
                        Kind = TrackedUnit.KindAuxFile,
                        File = name,
                        StartLine = 1,
                        EndLine = lineCount, // empty file → inverted range (EndLine < StartLine), LineCount 0
                        LineCount = lineCount,
                        Sha256 = OptionsHasher.Sha256Hex(text),
                    });

                    if (auxContents == null)
                    {
                        auxContents = new Dictionary<string, string>(StringComparer.Ordinal);
                    }

                    auxContents[name] = text;
                }
            }

            if (mergeResult.DeletedFiles != null)
            {
                foreach (string name in mergeResult.DeletedFiles)
                {
                    snapshot.TrackedUnits.RemoveAll(u => u != null && u.Kind == TrackedUnit.KindAuxFile
                        && string.Equals(u.File, name, StringComparison.Ordinal));

                    if (auxContents != null)
                    {
                        auxContents.Remove(name);
                    }
                }
            }

            // Deterministic index order: main-target units in document order first, then the auxfile
            // units name-sorted (the ImportSnapshotBuilder convention). A no-op for single-file
            // projects (zero or one carried-forward entry), so the single-file apply stays stable.
            var mainUnits = new List<TrackedUnit>();
            var auxUnits = new List<TrackedUnit>();
            foreach (TrackedUnit unit in snapshot.TrackedUnits)
            {
                if (unit == null)
                {
                    continue;
                }

                if (unit.Kind == TrackedUnit.KindAuxFile)
                {
                    auxUnits.Add(unit);
                }
                else
                {
                    mainUnits.Add(unit);
                }
            }

            snapshot.TrackedUnits = mainUnits.Concat(auxUnits.OrderBy(a => a.File, StringComparer.Ordinal)).ToList();

            // --- Write it (mechanism A: the reserved xtra/* entries — index + BASE text + the
            //     post-merge aux companion entries, plan §D3 / §10.7). ---
            try
            {
                ImportSnapshotCodec.WriteToProject(project, snapshot, mergeResult.MergedText, auxContents);
            }
            catch (Exception ex)
            {
                result.Errors.Add(
                    "the snapshot could not be written to the project — " +
                    ex.GetType().Name + ": " + ex.Message + "; nothing was written");
                return result;
            }

            result.Succeeded = result.Errors.Count == 0;
            return result;
        }

        /// <summary>
        /// Assembles the <see cref="ImportSnapshot"/> from the merge's construction record (index)
        /// plus the run's header fields (source-HTML identity, options) — the post-merge twin of
        /// <see cref="ImportSnapshotBuilder.Build"/>. The <c>BaseText</c> itself is NOT set here:
        /// <see cref="ImportSnapshotCodec.WriteToProject"/> takes it as its own parameter and the
        /// reader repopulates it when it pairs the two zip entries (plan §D3). Each element unit's
        /// stored source markup (the next diff's BASE side) is carried forward by
        /// <see cref="ResolveStoredMarkup"/> from the prior snapshot (kept elements) or this run's
        /// NEW-side chunks (adopted ones) — R6.
        /// </summary>
        static ImportSnapshot BuildSnapshot(
            List<MergedUnitRecord> units,
            ReImportResult run,
            string targetFile,
            string appVersion,
            DateTimeOffset? importedAtUtc,
            ImportSnapshot prior,
            PostMergeSnapshotResult result)
        {
            var snapshot = new ImportSnapshot
            {
                Schema = ImportSnapshot.SchemaId,
                FormatVersion = ImportSnapshot.CurrentFormatVersion,
                ImportedAtUtc = importedAtUtc ?? DateTimeOffset.UtcNow,
                AppVersion = appVersion ?? "",
                TargetFile = targetFile ?? "",
                SourceHtml = new SnapshotSourceHtml
                {
                    FileName = run?.SourceHtmlFileName ?? "",
                    Sha256 = run?.SourceHtmlSha256 ?? "",
                    SizeBytes = run?.SourceHtmlSizeBytes ?? 0,
                },
                Options = new SnapshotOptions
                {
                    Sha256 = run?.OptionsSnapshot?.Sha256 ?? "",
                    Settings = run?.OptionsSnapshot?.Settings != null
                        ? new Dictionary<string, bool>(run.OptionsSnapshot.Settings)
                        : new Dictionary<string, bool>(),
                },
            };

            Dictionary<string, List<string>> assetNamesByKey = AssetNamesById(run);

            foreach (MergedUnitRecord rec in units ?? new List<MergedUnitRecord>())
            {
                if (rec == null || string.IsNullOrEmpty(rec.Id))
                {
                    continue; // defensive — a record without an id cannot be indexed
                }

                var unit = new TrackedUnit
                {
                    Id = rec.Id,
                    Kind = rec.Kind ?? "",
                    File = !string.IsNullOrEmpty(rec.File) ? rec.File : targetFile ?? "",
                    StartLine = rec.StartLine,
                    EndLine = rec.EndLine,
                    LineCount = rec.LineCount,
                    Sha256 = rec.Sha256 ?? "",
                };

                if (unit.Kind == TrackedUnit.KindElement)
                {
                    // The record's 16-hex src verbatim: the exact key the next run's ThreeWayChunkDiffer
                    // (first 16 chars of the stored fingerprint, OrdinalIgnoreCase) and the ChunkAligner
                    // (chunk SourceFingerprint) look up.
                    unit.Fingerprint = rec.Fingerprint ?? "";
                    unit.Type = rec.Type ?? "";
                    unit.BlockType = rec.BlockType ?? "";
                    unit.ElementOrder = rec.ElementOrder;
                    unit.AddedByInference = rec.AddedByInference;
                    unit.Generator = rec.Generator ?? "";

                    // R6: the element's stored source markup (full + preview + sha) carried forward by
                    // ResolveStoredMarkup — the prior snapshot's for kept elements, this run's NEW-side
                    // for adopted ones, empty when nothing is resolvable (the next run's differ then
                    // falls back to its options heuristic).
                    unit.SourceHtml = ResolveStoredMarkup(unit.Id, unit.Fingerprint, prior, run);

                    // Informational assets[] (UI only — the aligner and the differ never read it): the
                    // run's chunk asset names when the unit resolves there by id, then by its 16-hex src
                    // (stable across runs — the alignment key), else empty.
                    List<string> names = null;
                    bool hit = assetNamesByKey != null && assetNamesByKey.TryGetValue(unit.Id, out names);
                    if (!hit && !string.IsNullOrEmpty(unit.Fingerprint))
                    {
                        hit = assetNamesByKey.TryGetValue(SrcPrefix(unit.Fingerprint), out names);
                    }

                    if (hit && names != null && names.Count > 0)
                    {
                        unit.Assets = new List<string>(names);
                    }

                    if (string.IsNullOrEmpty(unit.Fingerprint))
                    {
                        // The unit lost its src (hand-built or corrupted record) — the entry is still
                        // valid (the id key resolves), but the fingerprint key cannot. Note it so the UI
                        // can show why the element's identity is id-only for the next run.
                        result.Warnings.Add(
                            unit.Id + ": the unit carries no src — the snapshot entry is keyed by id only " +
                            "(its fingerprint key is empty; the next run's fingerprint lookup falls back to the id)");
                    }
                }

                snapshot.TrackedUnits.Add(unit);
            }

            return snapshot;
        }

        /// <summary>
        /// R6: the element's stored source markup (full + preview + sha) for the NEXT diff's BASE
        /// side, resolved by the unit's identity key (<c>src</c> — 16 hex vs. the first 16 chars of
        /// the stored fingerprint, OrdinalIgnoreCase, the same key the differ and the aligner use —
        /// then id, Ordinal) against, in order:
        /// <list type="number">
        /// <item>the project's PRIOR snapshot (the one the write overwrites) — a KEPT element keeps
        /// its BASE id/src, which is the key the prior snapshot was written under, so this finds the
        /// element's original markup; an adopted element's fresh THEIRS id/src is NOT in the prior
        /// snapshot (that is the point of the fingerprint), so step 1 misses it;</item>
        /// <item>this run's <see cref="ReImportResult.NewElements"/> — an adopted element's fresh
        /// id/src IS this run's, and the pipeline bridged its full source markup
        /// (<see cref="ImportChunk.SourceHtml"/>) from the live DOM onto it;</item>
        /// <item>nothing — an empty <see cref="SnapshotElementSourceHtml"/> (the next run's differ
        /// falls back to its options heuristic for the element).</item>
        /// </list>
        /// Order matters: the prior snapshot first — the majority of a merged service is kept
        /// elements, and their old key is the one the prior snapshot carries. (An adopted element
        /// that happens to keep its fingerprint — same caption, different body — still resolves here
        /// to the prior markup; a defensible degradation, since the next diff pairs the two by exact
        /// fingerprint either way.)
        /// </summary>
        static SnapshotElementSourceHtml ResolveStoredMarkup(string id, string src, ImportSnapshot prior, ReImportResult run)
        {
            // 1. The prior snapshot's element unit, by the identity key.
            TrackedUnit priorUnit = LookupPriorElement(prior?.TrackedUnits, id, src);
            if (priorUnit != null && priorUnit.SourceHtml != null &&
                (!string.IsNullOrEmpty(priorUnit.SourceHtml.FullHtml) ||
                 !string.IsNullOrEmpty(priorUnit.SourceHtml.PreviewHtml)))
            {
                return new SnapshotElementSourceHtml
                {
                    Sha256 = priorUnit.SourceHtml.Sha256 ?? "",
                    PreviewHtml = priorUnit.SourceHtml.PreviewHtml ?? "",
                    FullHtml = priorUnit.SourceHtml.FullHtml ?? "",
                };
            }

            // 2. This run's NEW-side chunk (adopted elements), same key.
            ImportChunk newChunk = LookupNewChunk(run?.NewElements, id, src);
            if (newChunk != null && !string.IsNullOrEmpty(newChunk.SourceHtml))
            {
                string full = newChunk.SourceHtml;
                string preview = !string.IsNullOrEmpty(newChunk.SourceHtmlPreview)
                    ? newChunk.SourceHtmlPreview
                    : (full.Length <= ImportSnapshotBuilder.PreviewHtmlMaxChars
                        ? full
                        : full.Substring(0, ImportSnapshotBuilder.PreviewHtmlMaxChars));
                return new SnapshotElementSourceHtml
                {
                    Sha256 = OptionsHasher.Sha256Hex(full),
                    PreviewHtml = preview,
                    FullHtml = full,
                };
            }

            // 3. Nothing resolvable — the entry keeps the empty shape (the next run's differ falls back to its options heuristic).
            return new SnapshotElementSourceHtml();
        }

        /// <summary>
        /// The prior snapshot's element unit with this unit's identity key (<c>src</c> — 16 hex vs.
        /// the first 16 chars of the stored fingerprint, OrdinalIgnoreCase, the differ's
        /// <c>snapshotElBySrc</c> comparison — then id, Ordinal). Null when the snapshot is absent or
        /// carries no match.
        /// </summary>
        static TrackedUnit LookupPriorElement(List<TrackedUnit> units, string id, string src)
        {
            if (units == null || (string.IsNullOrEmpty(src) && string.IsNullOrEmpty(id)))
            {
                return null;
            }

            if (!string.IsNullOrEmpty(src))
            {
                foreach (TrackedUnit u in units)
                {
                    if (u != null && u.Kind == TrackedUnit.KindElement &&
                        string.Equals(SrcPrefix(u.Fingerprint), src, StringComparison.OrdinalIgnoreCase))
                    {
                        return u;
                    }
                }
            }

            if (!string.IsNullOrEmpty(id))
            {
                foreach (TrackedUnit u in units)
                {
                    if (u != null && u.Kind == TrackedUnit.KindElement && string.Equals(u.Id, id, StringComparison.Ordinal))
                    {
                        return u;
                    }
                }
            }

            return null;
        }

        /// <summary>
        /// This run's NEW-side chunk with this unit's identity key (the same keying as
        /// <see cref="LookupPriorElement"/>). Null when the run is absent or carries no match.
        /// </summary>
        static ImportChunk LookupNewChunk(List<ImportChunk> newElements, string id, string src)
        {
            if (newElements == null || (string.IsNullOrEmpty(src) && string.IsNullOrEmpty(id)))
            {
                return null;
            }

            if (!string.IsNullOrEmpty(src))
            {
                foreach (ImportChunk nc in newElements)
                {
                    if (nc != null && string.Equals(nc.SourceFingerprint, src, StringComparison.OrdinalIgnoreCase))
                    {
                        return nc;
                    }
                }
            }

            if (!string.IsNullOrEmpty(id))
            {
                foreach (ImportChunk nc in newElements)
                {
                    if (nc != null && string.Equals(nc.Id, id, StringComparison.Ordinal))
                    {
                        return nc;
                    }
                }
            }

            return null;
        }

        /// <summary>
        /// The run's chunk asset names, indexed for lookup by the merge record's units. Keyed by the
        /// unit id (the merged text's ids are the BASE ids for kept chunks and the THEIRS ids for
        /// adopted ones — the run's chunk lists carry both) and, for units whose id differs, by their
        /// 16-hex <c>src</c> (stable across runs — the alignment key).
        /// </summary>
        static Dictionary<string, List<string>> AssetNamesById(ReImportResult run)
        {
            var byKey = new Dictionary<string, List<string>>(StringComparer.Ordinal);
            if (run == null)
            {
                return byKey;
            }

            foreach (List<ImportChunk> list in new[] { run.NewElements, run.BaseElements })
            {
                foreach (ImportChunk chunk in list ?? new List<ImportChunk>())
                {
                    if (chunk == null || chunk.AssetNames == null || chunk.AssetNames.Count == 0)
                    {
                        continue;
                    }

                    string id = chunk.Id ?? "";
                    if (id.Length > 0 && !byKey.ContainsKey(id))
                    {
                        byKey.Add(id, chunk.AssetNames);
                    }

                    string src = chunk.SourceFingerprint ?? "";
                    if (src.Length > 0 && !byKey.ContainsKey(src))
                    {
                        byKey.Add(src, chunk.AssetNames);
                    }
                }
            }

            return byKey;
        }

        /// <summary>The first 16 hex of a fingerprint (the unit's <c>src</c> identity — "" when absent/short).</summary>
        static string SrcPrefix(string fingerprint)
        {
            if (string.IsNullOrEmpty(fingerprint))
            {
                return "";
            }

            return fingerprint.Substring(0, Math.Min(16, fingerprint.Length));
        }
    }
}
