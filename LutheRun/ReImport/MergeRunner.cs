using System;
using System.Collections.Generic;
using System.Text;

namespace LutheRun.ReImport
{
    /// <summary>
    /// The result of one merge (plan §D6.1) — the final Xenon text plus the merge's own
    /// diagnostics. The merge never throws: a report with nothing to merge is a failure
    /// (<see cref="Errors"/>, <see cref="Succeeded"/> = false); degraded-but-usable outcomes
    /// (a hand-merged text that fell back to the kept body, a body emitted from stored text because
    /// no side carried geometry, a user-owned block that could not be placed) succeed with
    /// <see cref="Warnings"/>.
    /// </summary>
    public class MergeResult
    {
        /// <summary>The merged Xenon text — the full project text (clean in v2: no provenance markers, element-tracking-v2.plan.md §D5).</summary>
        public string MergedText { get; set; } = "";

        /// <summary>True when <see cref="MergedText"/> was produced and is the text to apply.</summary>
        public bool Succeeded { get; set; }

        /// <summary>
        /// The merged text of every file the merge touched (reimport-multifile.plan.md D6) — the
        /// main file under its file name (the first non-aux entry's <see cref="ElementDiff.FileName"/>,
        /// else <see cref="ReImportTargets.MainFile"/>), each aux file under its own name. The main
        /// entry is exactly <see cref="MergedText"/>; the apply flow treats its own target-file
        /// parameter as the authoritative main write key and maps the main entry onto it. Insertion
        /// order follows the report's element order (consumers that need a deterministic order sort
        /// the keys Ordinal).
        /// </summary>
        public Dictionary<string, string> MergedFiles { get; set; } = new Dictionary<string, string>(StringComparer.Ordinal);

        /// <summary>
        /// Aux file names the merge removed — the entry's effective decision was
        /// <see cref="ChunkDecision.Delete"/> (the user's explicit choice or the REMOVED
        /// classification's default) — for the apply flow to remove from
        /// <c>Project.ExtraSourceFiles</c> (reimport-multifile.plan.md D6).
        /// </summary>
        public List<string> DeletedFiles { get; set; } = new List<string>();

        /// <summary>Errors that prevented a merge (plan §D4.5 style: surface, never throw).</summary>
        public List<string> Errors { get; set; } = new List<string>();

        /// <summary>Non-fatal degradations (fallbacks, re-derivations, re-placements) the UI should surface.</summary>
        public List<string> Warnings { get; set; } = new List<string>();

        /// <summary>
        /// The per-unit construction geometry of <see cref="MergedText"/> (element-tracking-v2.plan.md
        /// §D5/§D6): one record per tracked unit in document order — the main-text element and region
        /// units only. Each record carries the unit's exact BODY line range within
        /// <see cref="MergedText"/> (1-based inclusive, terminator-including slice convention) and the
        /// sha256 of that slice, so the post-merge snapshot's trackedUnits index is built from this
        /// record without re-parsing the merged text. Aux files are whole-file entries derived by the
        /// post-merge writer from <see cref="MergedFiles"/> / <see cref="DeletedFiles"/> (kind=auxfile
        /// units), not per-line ranges of the main text. Empty until a merge succeeds.
        /// </summary>
        public List<MergedUnitRecord> Units { get; set; } = new List<MergedUnitRecord>();
    }

    /// <summary>
    /// One tracked unit's construction geometry as recorded by <see cref="MergeRunner.Merge"/> on
    /// <see cref="MergeResult.Units"/> (element-tracking-v2.plan.md §D5/§D6). The post-merge snapshot
    /// writer maps these records onto the v2 index's element/region units — adding the element-only
    /// data it resolves itself (stored source markup, assets) — so this record carries only what the
    /// merge uniquely knows: the unit identity and its exact body position in the merged text.
    /// </summary>
    public class MergedUnitRecord
    {
        /// <summary>The unit id — <c>el-XXXX</c> for elements, <c>sys:&lt;name&gt;</c> for regions.</summary>
        public string Id { get; set; } = "";

        /// <summary><see cref="TrackedUnit.KindElement"/> or <see cref="TrackedUnit.KindRegion"/>.</summary>
        public string Kind { get; set; } = "";

        /// <summary>The main target file name the body range is in.</summary>
        public string File { get; set; } = "";

        /// <summary>1-based inclusive start line of the unit's body in the merged text (empty body: see <see cref="EndLine"/>).</summary>
        public int StartLine { get; set; }

        /// <summary>1-based inclusive end line of the unit's body in the merged text. Empty body → inverted range (<c>endLine &lt; startLine</c>) with <see cref="LineCount"/> 0.</summary>
        public int EndLine { get; set; }

        /// <summary>The unit's body line count (0 for an empty body).</summary>
        public int LineCount { get; set; }

        /// <summary>SHA-256 hex (lowercase) of the exact body slice in the merged text ("" hash for an empty body).</summary>
        public string Sha256 { get; set; } = "";

        // --- element-only fields (null for region units) ------------------------------------

        /// <summary>The 16-hex <c>src</c> identity of the element (the fingerprint prefix). Null for regions.</summary>
        public string Fingerprint { get; set; }

        /// <summary>Element type name. Null for regions.</summary>
        public string Type { get; set; }

        /// <summary>LSB block type. Null for regions.</summary>
        public string BlockType { get; set; }

        /// <summary>Element order in the source service. Null for regions.</summary>
        public int? ElementOrder { get; set; }

        /// <summary>Whether the element was added by inference. Null for regions.</summary>
        public bool? AddedByInference { get; set; }

        /// <summary>The generator string that produced the element. Null for regions.</summary>
        public string Generator { get; set; }
    }

    /// <summary>
    /// The merge runner (feature-implementation-plan.md §D6.1; work item W4.1) — a pure, UI-free
    /// function of the <see cref="ReImportDiffReport"/> (which carries the per-element
    /// <see cref="ChunkDecision"/>s the user made in the diff window) that rebuilds the final
    /// Xenon text. The project's current text arrives inside the report:
    /// <see cref="ReImportResult.CurrentText"/> (OURS) plus the BASE/THEIRS texts and chunk
    /// lists the differ consumed, and the re-anchor output (<see cref="ReImportDiffReport.Reanchor"/>)
    /// that resolved every tracked unit against CURRENT.
    /// <para>
    /// Contract (plan §D6.1 + element-tracking-v2.plan.md §D5 — no markers in or out):
    /// <list type="bullet">
    /// <item><b>Order</b> — the final sequence is the report's element order: THEIRS document order
    /// (pairs + ADDED interleaved), then REMOVED in BASE order. A user's element MOVE is normalized to
    /// the new service order on apply (v1 semantic, preserved); edits inside moved elements survive
    /// via keep-current. The USER_OWNED entries are display-only — their bodies come from the
    /// re-anchor's <see cref="ReanchorResult.UserOwnedRuns"/> and are spliced at their CURRENT
    /// neighborhood (below). <see cref="ChunkDecision.Delete"/> entries are omitted from the output
    /// entirely (plan §5.2 "Remove from project").</item>
    /// <item><b>Bodies</b> — <c>AdoptNew</c> → the NEW body verbatim, sliced from the new text at the
    /// entry's NEW-side line range (taken directly from the chunk-list geometry — no span lookup);
    /// <c>KeepCurrent</c>/<c>Default</c> → the CURRENT-region slice verbatim from the current text at
    /// the entry's CURRENT-side range (byte-exact by construction — the alignment mapping points at
    /// exact character offsets), falling back to the BASE-region slice when the user has no copy;
    /// <c>HandMerged</c> → the user's <see cref="ElementDiff.HandMergedText"/> verbatim (falling back
    /// to the keep body + warning when empty); <c>Delete</c> → omitted. <b>Nothing is ever re-wrapped
    /// in v2</b> — the old marker <c>ReWrap</c> path is gone; a body with no geometry on its side is
    /// emitted from the entry's stored (normalized) text with a warning, never reconstructed.</item>
    /// <item><b>Byte-exactness / idempotence (G6)</b> — for an unchanged project every unit resolves
    /// <c>exact</c>, there are no user-owned runs, and NEW document order == BASE order: the merge
    /// emits each CURRENT-region slice verbatim in file order, so the output is byte-identical to
    /// CURRENT. An adopted body is the verbatim slice of the new text — exactly what this run's
    /// generator emitted.</item>
    /// <item><b>User-owned text</b> — the re-anchor's user-owned runs (baseline + new, in CURRENT
    /// document order) are spliced at their CURRENT neighborhood: after the nearest preceding
    /// surviving unit whose region ends before the run, else before the nearest following one, else
    /// appended (with a warning). Multiple runs keep their relative order (plan §7 R2: "merge keeps
    /// unmarked text verbatim"). Anchor positions come from the re-anchor resolutions (the entries'
    /// CURRENT-side ranges), not parser spans.</item>
    /// <item><b>Safety</b> — a chunk flagged <see cref="ImportChunk.Malformed"/> is never
    /// auto-adopted: an effective <c>AdoptNew</c> on a malformed entry is forced to
    /// <c>KeepCurrent</c> with a warning (plan §6.1 / §7 R2). The differ already applies this to
    /// its defaults — the merge re-guards when the user leaves the decision at
    /// <see cref="ChunkDecision.Default"/> or explicitly overrides to <c>AdoptNew</c>.</item>
    /// <item><b>Aux files</b> — whole-file aux entries from the differ's file pass
    /// (reimport-multifile.plan.md D2/D3/D6; <see cref="ImportChunk.Type"/> = <c>"auxfile"</c>)
    /// are diverted out of the main sequence before emission: they are not spans of the main
    /// text, so the user-owned splicing and anchor lookups never see them. Their resolved
    /// decision materializes as the whole file text in <see cref="MergeResult.MergedFiles"/>
    /// (adopt → NEW text, keep → CURRENT text falling back to BASE, hand-merged → the user's
    /// text) or a name in <see cref="MergeResult.DeletedFiles"/> (delete). No re-wrapping —
    /// the file text is the content, byte-verbatim from the side the decision chose.</item>
    /// </list>
    /// </para>
    /// <para>
    /// Pure: no I/O, no DOM, no UI (plan §3). Null inputs degrade to an empty or failed
    /// <see cref="MergeResult"/> — this class never throws.
    /// </para>
    /// </summary>
    public static class MergeRunner
    {
        /// <summary>
        /// Merges <paramref name="report"/> (with the user's per-element
        /// <see cref="ElementDiff.Decision"/>s) and returns the final Xenon text.
        /// Never throws — see <see cref="MergeResult"/>.
        /// </summary>
        public static MergeResult Merge(ReImportDiffReport report)
        {
            var result = new MergeResult();

            if (report == null)
            {
                result.Errors.Add("no diff report — nothing to merge (plan §D6.1)");
                return result;
            }

            ReImportResult run = report.Result ?? new ReImportResult();
            List<ElementDiff> elements = report.Elements ?? new List<ElementDiff>();
            string currentText = run.CurrentText ?? "";
            string newText = run.NewText ?? "";
            string baseText = run.BaseText ?? "";
            List<UserOwnedRun> userRuns = report.Reanchor?.UserOwnedRuns ?? new List<UserOwnedRun>();

            // --- 1) the final sequence: report order, USER_OWNED display-only, Delete omitted. ---
            //     Aux-file entries (reimport-multifile.plan.md D6) are diverted out of the loop
            //     before emission — they are whole files, not spans of the main text, so they must
            //     not enter the sequence (the user-owned splicing and anchor lookups below operate
            //     on main-text items); their text lands in MergedFiles / DeletedFiles.
            var items = new List<MergedItem>();
            string mainFileKey = null;
            foreach (ElementDiff d in elements)
            {
                if (d == null || d.Classification == ChunkClassification.USER_OWNED)
                {
                    continue;
                }

                ChunkDecision effective = ResolveDecision(d, result.Warnings);

                if (IsAuxEntry(d))
                {
                    MaterializeAux(d, effective, result);
                    continue;
                }

                if (mainFileKey == null && !string.IsNullOrEmpty(d.FileName))
                {
                    mainFileKey = d.FileName;
                }

                if (effective == ChunkDecision.Delete)
                {
                    continue; // the user removed this element (plan §5.2)
                }

                items.Add(new MergedItem
                {
                    Text = Emit(d, effective, currentText, newText, baseText, result.Warnings),
                    Diff = d,
                });
            }

            // --- 2) user-owned runs (re-anchor output), spliced at their CURRENT neighborhood. ---
            //     Runs are assigned to a slot (k = "between item k−1 and item k"), then spliced
            //     into the items list in slot order with the CURRENT relative order kept within a
            //     slot (plan §7 R2: "merge keeps unmarked text verbatim"). User-owned items carry no
            //     ElementDiff — they are not tracked units and get no construction record.
            var slots = new Dictionary<int, List<MergedItem>>();
            foreach (UserOwnedRun userRun in userRuns)
            {
                if (userRun == null)
                {
                    continue;
                }

                int slot = SlotOfNearestAnchor(items, userRun);
                if (slot < 0)
                {
                    // Truly unanchored (no surviving unit before or after): append at the end.
                    result.Warnings.Add(
                        "user-owned text (lines " + userRun.StartLine + "–" + userRun.EndLine +
                        ") could not be placed next to a surviving unit — appended at the end (plan §7 R2)");
                    slot = items.Count;
                }

                List<MergedItem> bucket;
                if (!slots.TryGetValue(slot, out bucket))
                {
                    bucket = new List<MergedItem>();
                    slots[slot] = bucket;
                }

                bucket.Add(new MergedItem { Text = userRun.Text ?? "", Diff = null });
            }

            var final = new List<MergedItem>(items.Count + slots.Count);
            for (int k = 0; k <= items.Count; k++)
            {
                List<MergedItem> bucket;
                if (slots.TryGetValue(k, out bucket))
                {
                    final.AddRange(bucket);
                }

                if (k < items.Count)
                {
                    final.Add(items[k]);
                }
            }
            items = final;

            // --- 3) assemble + record the per-unit construction geometry. ---
            var sb = new StringBuilder();
            foreach (MergedItem item in items)
            {
                sb.Append(item.Text ?? "");
            }

            string mergedText = sb.ToString();
            result.MergedText = mergedText;
            result.MergedFiles[mainFileKey ?? ReImportTargets.MainFile] = mergedText;

            // The post-merge snapshot's trackedUnits index is built from this record (element-tracking-v2.plan.md
            // §D5/§D6) — the merge never re-parses its own output.
            RecordUnitGeometry(items, mainFileKey ?? ReImportTargets.MainFile, mergedText, result);

            result.Succeeded = true;
            return result;
        }

        /// <summary>
        /// One item of the merge's final sequence — its emitted text plus, for tracked units only,
        /// the <see cref="ElementDiff"/> it was built from (null for user-owned runs spliced in
        /// between). Internal to the runner; consumers read <see cref="MergeResult.Units"/>.
        /// </summary>
        private class MergedItem
        {
            public string Text;
            public ElementDiff Diff;
        }

        // ------------------------------------------------------------------
        // construction geometry (element-tracking-v2.plan.md §D5/§D6)
        // ------------------------------------------------------------------

        /// <summary>
        /// Records each tracked unit's construction geometry on <see cref="MergeResult.Units"/>:
        /// the unit id/kind plus its exact body line range in the merged text and the sha256 of that
        /// slice. In v2 an item's emitted text IS the unit's body (nothing is ever wrapped — §D5),
        /// so the recorded range is the item's own span; user-owned items (<c>Diff == null</c>) are
        /// not tracked units and get no record. Never throws.
        /// </summary>
        static void RecordUnitGeometry(List<MergedItem> items, string mainFile, string mergedText, MergeResult result)
        {
            List<LineSpan> mergedLines = LineGeometry.SplitLines(mergedText);

            int cursor = 0;
            foreach (MergedItem item in items ?? new List<MergedItem>())
            {
                // Every item occupies file space — user-owned runs included — so the cursor
                // advances over all of them; only tracked units get a record.
                string text = item?.Text ?? "";
                int itemStart = cursor;
                cursor += text.Length;

                if (item == null || item.Diff == null)
                {
                    continue; // user-owned text — not a tracked unit
                }

                ImportChunk c = item.Diff.Chunk;
                string id = c != null ? c.Id ?? "" : "";
                bool isElement = id.StartsWith("el-", StringComparison.Ordinal);

                var record = new MergedUnitRecord
                {
                    Id = id,
                    Kind = isElement ? TrackedUnit.KindElement : TrackedUnit.KindRegion,
                    File = mainFile ?? ReImportTargets.MainFile,
                    Fingerprint = isElement ? Src16(c) : null,
                    Type = isElement && c != null ? c.Type ?? "" : null,
                    BlockType = isElement && c != null ? c.BlockType ?? "" : null,
                    ElementOrder = isElement && c != null ? (int?)c.ElementOrder : null,
                    AddedByInference = isElement && c != null ? (bool?)c.Inferred : null,
                    Generator = isElement && c != null ? c.Generator ?? "" : null,
                };

                if (text.Length == 0)
                {
                    // Empty body — the v2 index's inverted-range convention (LineCount 0).
                    record.StartLine = LineGeometry.LineOf(mergedLines, itemStart);
                    record.EndLine = record.StartLine - 1;
                    record.LineCount = 0;
                    record.Sha256 = OptionsHasher.Sha256Hex("");
                }
                else
                {
                    record.StartLine = LineGeometry.LineOf(mergedLines, itemStart);
                    record.EndLine = LineGeometry.LineOf(mergedLines, itemStart + text.Length - 1);
                    record.LineCount = record.EndLine - record.StartLine + 1;
                    record.Sha256 = OptionsHasher.Sha256Hex(text);
                }

                result.Units.Add(record);
            }
        }

        // ------------------------------------------------------------------
        // decision + body resolution
        // ------------------------------------------------------------------

        /// <summary>
        /// Resolves an entry's effective decision: <see cref="ChunkDecision.Default"/> maps to the
        /// classification's default action (the mirror of the differ's <c>DefaultDecision</c>),
        /// and the never-auto-merge-malformed guard (plan §6.1 / §7 R2) is re-applied on any
        /// effective <c>AdoptNew</c> (the differ guards its own defaults; the merge guards the
        /// user's).
        /// </summary>
        static ChunkDecision ResolveDecision(ElementDiff d, List<string> warnings)
        {
            ChunkDecision decision = d.Decision;
            if (decision == ChunkDecision.Default)
            {
                decision = DefaultDecision(d.Classification);
            }

            if (decision == ChunkDecision.AdoptNew && d.Chunk != null && d.Chunk.Malformed)
            {
                warnings.Add(
                    (d.Chunk.Id ?? "?") +
                    ": never auto-merge a malformed chunk (plan §6.1 / §7 R2) — kept the current text instead");
                return ChunkDecision.KeepCurrent;
            }

            return decision;
        }

        /// <summary>
        /// The plan §D5 default action per classification — the mirror of the differ's
        /// <c>DefaultDecision</c>. UNCHANGED (and USER_OWNED) stay at
        /// <see cref="ChunkDecision.Default"/>: in the merge they are keeps, handled by
        /// <see cref="Emit"/>.
        /// </summary>
        static ChunkDecision DefaultDecision(ChunkClassification cls)
        {
            switch (cls)
            {
                case ChunkClassification.GENERATED_UPDATED:
                case ChunkClassification.ADDED:
                    return ChunkDecision.AdoptNew;

                case ChunkClassification.USER_EDITED:
                case ChunkClassification.CONFLICT:
                    return ChunkDecision.KeepCurrent;

                case ChunkClassification.REMOVED:
                    return ChunkDecision.Delete; // R2-6: unedited removed elements default to REMOVE

                default: // UNCHANGED, USER_OWNED
                    return ChunkDecision.Default;
            }
        }

        // ------------------------------------------------------------------
        // aux-file entries (reimport-multifile.plan.md D6)
        // ------------------------------------------------------------------

        /// <summary>
        /// True when the entry is a whole aux-file entry from the differ's file pass
        /// (reimport-multifile.plan.md D2/D3) — its <see cref="ImportChunk.Type"/> is
        /// <c>"auxfile"</c> (the differ's <c>MakeAuxFileEntry</c> is the sole producer). The
        /// main-text entries — which also carry a non-empty <see cref="ElementDiff.FileName"/> —
        /// never use that type, so the chunk type is the discriminator.
        /// </summary>
        static bool IsAuxEntry(ElementDiff d)
        {
            return d != null && d.Chunk != null && string.Equals(d.Chunk.Type, "auxfile", StringComparison.Ordinal);
        }

        /// <summary>
        /// The aux file name an entry materializes as: the entry's <see cref="ElementDiff.FileName"/>
        /// (the differ sets it to the file name), else the chunk id minus its <c>"aux:"</c> prefix.
        /// </summary>
        static string AuxName(ElementDiff d)
        {
            if (!string.IsNullOrEmpty(d.FileName))
            {
                return d.FileName;
            }

            string id = d.Chunk != null ? d.Chunk.Id ?? "" : "";
            return id.StartsWith("aux:", StringComparison.Ordinal) ? id.Substring(4) : id;
        }

        /// <summary>
        /// Materializes one aux-file entry (reimport-multifile.plan.md D6) — the whole file text,
        /// byte-verbatim from the side the decision chose, no re-wrapping (aux entries carry
        /// no markers — the file text is the content):
        /// <list type="bullet">
        /// <item><c>AdoptNew</c> — the new (THEIRS) file text (exactly as this run's generator
        /// emitted it);</item>
        /// <item><c>KeepCurrent</c> / <c>Default</c> (UNCHANGED) — the current (OURS) file text,
        /// falling back to the BASE text when the user has no copy;</item>
        /// <item><c>HandMerged</c> — the user's file text (empty falls back to the keep body +
        /// warning — the merge must not silently emit an empty file);</item>
        /// <item><c>Delete</c> — the file name goes to <see cref="MergeResult.DeletedFiles"/>
        /// (the apply flow removes it from <c>Project.ExtraSourceFiles</c>).</item>
        /// </list>
        /// </summary>
        static void MaterializeAux(ElementDiff d, ChunkDecision effective, MergeResult result)
        {
            string name = AuxName(d);

            if (effective == ChunkDecision.Delete)
            {
                result.DeletedFiles.Add(name);
                return;
            }

            string text;
            if (effective == ChunkDecision.AdoptNew)
            {
                text = d.NewText ?? "";
            }
            else if (effective == ChunkDecision.HandMerged)
            {
                text = d.HandMergedText ?? "";
                if (text.Length == 0)
                {
                    result.Warnings.Add(name + ": hand-merged text is empty — used the kept body instead (plan §D6.1)");
                    text = KeepAuxBody(d);
                }
            }
            else // KeepCurrent and Default (UNCHANGED): the current file text, else the BASE text.
            {
                text = KeepAuxBody(d);
            }

            if (text.Length == 0)
            {
                result.Warnings.Add(name + ": merged file text is empty on every side — wrote an empty file (plan §D6.1)");
            }

            result.MergedFiles[name] = text;
        }

        /// <summary>The aux keep body: the OURS file text, or the BASE text when the user has no copy.</summary>
        static string KeepAuxBody(ElementDiff d)
        {
            string current = d.CurrentText ?? "";
            return current.Length > 0 ? current : d.BaseText ?? "";
        }

        // ------------------------------------------------------------------
        // emission (element-tracking-v2.plan.md §D5 — verbatim slices, no re-wrapping)
        // ------------------------------------------------------------------

        /// <summary>
        /// Emits one entry as final text.
        /// <list type="bullet">
        /// <item><c>AdoptNew</c> — the NEW body verbatim, sliced from the new text at the entry's
        /// NEW-side line range (the chunk-list geometry — no span lookup); an intentionally empty
        /// new body (inverted range) emits "". A hand-built report without NEW-side geometry falls
        /// back to the entry's stored body with a warning.</item>
        /// <item><c>KeepCurrent</c> / <c>Default</c> — the CURRENT-region slice verbatim from the
        /// current text (byte-exact by construction — the idempotent merge is the identity); falling
        /// back to the BASE-region slice when the user has no copy, then the entry's stored bodies,
        /// and finally the NEW side. Nothing is ever re-wrapped.</item>
        /// <item><c>HandMerged</c> — the user's merged text verbatim (empty falls back to the keep
        /// body with a warning — the merge must not emit an empty chunk).</item>
        /// </list>
        /// </summary>
        static string Emit(
            ElementDiff d,
            ChunkDecision effective,
            string currentText,
            string newText,
            string baseText,
            List<string> warnings)
        {
            ImportChunk c = d.Chunk;
            string label = (c != null && !string.IsNullOrEmpty(c.Id)) ? c.Id : "?";

            if (effective == ChunkDecision.AdoptNew)
            {
                // The NEW body verbatim from the new text's chunk geometry (§D5: no span lookup).
                if (d.NewStartLine > 0 && d.NewEndLine >= d.NewStartLine)
                {
                    return LineGeometry.Slice(newText, d.NewStartLine, d.NewEndLine);
                }

                if (d.NewStartLine > 0 && d.NewEndLine < d.NewStartLine)
                {
                    return ""; // intentionally empty new body (zero-line chunk)
                }

                warnings.Add(label + ": adopted body has no NEW-side geometry — emitted the entry's stored body");
                return d.NewText ?? "";
            }

            if (effective == ChunkDecision.HandMerged)
            {
                string body = d.HandMergedText ?? "";
                if (body.Length > 0)
                {
                    return body; // the user's text verbatim — no re-wrapping in v2 (§D5)
                }

                warnings.Add(label + ": hand-merged text is empty — used the kept body instead (plan §D6.1)");
                return KeepBody(d, currentText, baseText, newText, label, warnings);
            }

            // KeepCurrent (and Default — UNCHANGED): keep the current region slice, else BASE, else NEW.
            return KeepBody(d, currentText, baseText, newText, label, warnings);
        }

        /// <summary>
        /// The kept-body chain (§D5), most authoritative first:
        /// <list type="number">
        /// <item>The CURRENT-region slice verbatim from the current text (byte-exact by construction —
        /// an in-range slice over a non-empty text is never empty; an intentionally inverted range is
        /// an empty body and emits "" without warning).</item>
        /// <item>No CURRENT copy: the BASE-region slice verbatim, under the same convention.</item>
        /// <item>The entry's stored (normalized) bodies — hand-built reports without geometry.</item>
        /// <item>Last resort: the NEW side (v1 parity — "emitted the adopted body"), with a warning.</item>
        /// </list>
        /// Nothing is ever re-wrapped in v2.
        /// </summary>
        static string KeepBody(
            ElementDiff d,
            string currentText,
            string baseText,
            string newText,
            string label,
            List<string> warnings)
        {
            // 1. The CURRENT-region slice verbatim (the idempotent merge is the identity).
            if (d.CurrentStartLine > 0 && d.CurrentEndLine >= d.CurrentStartLine)
            {
                string slice = LineGeometry.Slice(currentText, d.CurrentStartLine, d.CurrentEndLine);
                if (slice.Length > 0 || currentText.Length > 0)
                {
                    return slice;
                }

                // In-range geometry over an empty/stale text — fall through with a warning.
                warnings.Add(label + ": kept body has no CURRENT-side text at its recorded range — fell back to the BASE side");
            }

            if (d.CurrentStartLine > 0 && d.CurrentEndLine < d.CurrentStartLine)
            {
                return ""; // intentionally empty body (a zero-line unit)
            }

            // 2. No CURRENT copy: the BASE-region slice verbatim when present.
            if (d.BaseStartLine > 0 && d.BaseEndLine >= d.BaseStartLine)
            {
                string slice = LineGeometry.Slice(baseText, d.BaseStartLine, d.BaseEndLine);
                if (slice.Length > 0 || baseText.Length > 0)
                {
                    return slice;
                }

                warnings.Add(label + ": kept body has no BASE-side text at its recorded range — fell back to the stored bodies");
            }

            if (d.BaseStartLine > 0 && d.BaseEndLine < d.BaseStartLine)
            {
                return ""; // the BASE body was intentionally empty — nothing to keep
            }

            // 3. Stored bodies (hand-built reports without geometry). An inverted range on either
            //    side returned "" above, so reaching here with a current start line means step 1
            //    already warned about the stale/empty text — warn only when no side carried any
            //    geometry at all.
            if (d.CurrentStartLine <= 0 && d.BaseStartLine <= 0)
            {
                warnings.Add(label + ": kept body has no per-side geometry — emitted the entry's stored body");
            }

            if (!string.IsNullOrEmpty(d.CurrentText))
            {
                return d.CurrentText;
            }

            if (!string.IsNullOrEmpty(d.BaseText))
            {
                return d.BaseText;
            }

            // 4. Last resort: the NEW side (v1 parity — "emitted the adopted body").
            warnings.Add(label + ": keep body is empty on every side — emitted the NEW body");
            if (d.NewStartLine > 0 && d.NewEndLine >= d.NewStartLine)
            {
                return LineGeometry.Slice(newText, d.NewStartLine, d.NewEndLine);
            }

            return d.NewText ?? "";
        }

        // ------------------------------------------------------------------
        // user-owned placement (element-tracking-v2.plan.md §D5 — re-anchor positions)
        // ------------------------------------------------------------------

        /// <summary>
        /// The slot a user-owned run goes in — the slot k is "immediately before item k" (slot
        /// 0 = start of the output, slot items.Count = end). Anchored by CURRENT position (§D5: the
        /// re-anchor resolutions' ranges, not parser spans): after the nearest preceding surviving
        /// unit whose region ends before the run, else before the nearest following one. Returns −1
        /// when the run is unanchored (no surviving unit with a CURRENT position on either side —
        /// the caller appends it with a warning).
        /// </summary>
        static int SlotOfNearestAnchor(List<MergedItem> items, UserOwnedRun run)
        {
            // Nearest preceding surviving unit (largest effective end below the run's start line).
            int best = -1;
            int bestEnd = 0;
            for (int i = 0; i < items.Count; i++)
            {
                ElementDiff d = items[i] != null ? items[i].Diff : null;
                if (d == null)
                {
                    continue; // user-owned item — not an anchor
                }

                int end = EffectiveEnd(d);
                if (end > bestEnd && end < run.StartLine)
                {
                    bestEnd = end;
                    best = i;
                }
            }

            if (best >= 0)
            {
                return best + 1;
            }

            // Nearest following surviving unit (smallest region start above the run's end line).
            int best2 = -1;
            int bestStart = int.MaxValue;
            for (int i = 0; i < items.Count; i++)
            {
                ElementDiff d = items[i] != null ? items[i].Diff : null;
                if (d == null)
                {
                    continue; // user-owned item — not an anchor
                }

                int start = d.CurrentStartLine; // a zero-line unit's StartLine is its boundary position
                if (start > 0 && start > run.EndLine && start < bestStart)
                {
                    bestStart = start;
                    best2 = i;
                }
            }

            return best2; // −1 when unanchored — no surviving unit on either side
        }

        /// <summary>
        /// A unit's effective end line for anchoring: its region end, or StartLine−1 for a zero-line
        /// (inverted) unit — the boundary before its start line. 0 when the unit has no CURRENT
        /// position (absent units cannot anchor, exactly as kept-removed chunks could not in v1).
        /// </summary>
        static int EffectiveEnd(ElementDiff d)
        {
            if (d.CurrentStartLine <= 0)
            {
                return 0;
            }

            return d.CurrentEndLine >= d.CurrentStartLine ? d.CurrentEndLine : d.CurrentStartLine - 1;
        }

        // ------------------------------------------------------------------
        // identity helpers
        // ------------------------------------------------------------------

        /// <summary>
        /// The first 16 hex of a chunk's fingerprint (its <c>src</c> identity, the aligner's
        /// exact-match rule) — "" when absent.
        /// </summary>
        static string Src16(ImportChunk c)
        {
            if (c == null)
            {
                return "";
            }

            string f = c.Fingerprint ?? "";
            if (f.Length >= 16)
            {
                return f.Substring(0, 16);
            }

            string s = c.SourceFingerprint ?? "";
            return s.Length >= 16 ? s.Substring(0, 16) : "";
        }
    }
}
