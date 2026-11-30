using System;
using System.Collections.Generic;
using System.Text;

namespace LutheRun.ReImport
{
    /// <summary>
    /// The result of one merge (plan §D6.1) — the final Xenon text plus the merge's own
    /// diagnostics. The merge never throws: a report with nothing to merge is a failure
    /// (<see cref="Errors"/>, <see cref="Succeeded"/> = false); degraded-but-usable outcomes
    /// (a hand-merged text that fell back to the kept body, a body re-wrapped because no source
    /// text carried it, a user-owned block that could not be placed) succeed with
    /// <see cref="Warnings"/>.
    /// </summary>
    public class MergeResult
    {
        /// <summary>The merged Xenon text — the full project text, provenance markers included.</summary>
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
    }

    /// <summary>
    /// The merge runner (feature-implementation-plan.md §D6.1; work item W4.1) — a pure, UI-free
    /// function of the <see cref="ReImportDiffReport"/> (which carries the per-element
    /// <see cref="ChunkDecision"/>s the user made in the diff window) that rebuilds the final
    /// Xenon text. The project's current text arrives inside the report:
    /// <see cref="ReImportResult.CurrentText"/> (OURS) plus the BASE/THEIRS texts and chunk
    /// lists the differ consumed.
    /// <para>
    /// Contract (plan §D6.1 + settled W4.1 design):
    /// <list type="bullet">
    /// <item><b>Order</b> — the final marked sequence is the report's element order: THEIRS
    /// document order (pairs + ADDED interleaved), then REMOVED in BASE order. The USER_OWNED
    /// entries are display-only (their bodies live in the unmarked OURS spans and are re-inserted
    /// at their OURS neighborhood — see below). <see cref="ChunkDecision.Delete"/> entries are
    /// omitted from the output entirely (plan §5.2 "Remove from project").</item>
    /// <item><b>Bodies</b> — <c>AdoptNew</c> → the chunk's span from the new (THEIRS) text;
    /// <c>KeepCurrent</c> → the chunk's span from the current (OURS) text, falling back to the
    /// BASE span when the user has no copy; <c>HandMerged</c> → the user's
    /// <see cref="ElementDiff.HandMergedText"/> re-wrapped in the chunk's markers (falling back
    /// to the keep body + warning when empty); <c>Default</c> resolves to the classification's
    /// default action (the mirror of the differ's <c>DefaultDecision</c>:
    /// GENERATED_UPDATED/ADDED → adopt, USER_EDITED/CONFLICT → keep, REMOVED → delete
    /// (R2-6), UNCHANGED → keep verbatim).</item>
    /// <item><b>Byte-exactness</b> — a kept body that a source text carries is emitted as the
    /// <i>verbatim</i> span of that text (the exact slice from start marker to end marker,
    /// including the marker lines — guaranteed byte-identical, so an all-default merge of an
    /// unchanged project is the identity). An adopted body is the verbatim span of the new text —
    /// the "fresh markers (new ids, same fingerprint)" of plan §D6.1, exactly as this run's
    /// generator emitted them. Only hand-merged content is re-wrapped via
    /// <see cref="XenonMarkerWriter.WrapChunk"/>; system regions (<c>sys:*</c>) are always
    /// re-wrapped id-only — the generator emits them id-only, and re-wrapping them from an
    /// <see cref="ImportChunk"/> (whose <c>ElementOrder</c>/<c>Inferred</c> are non-nullable)
    /// would add <c>order="0" inf="false"</c> and break byte-exactness.</item>
    /// <item><b>User-owned text</b> — the unmarked OURS spans (parser
    /// <see cref="ParsedSpan.Text"/>, verbatim) are re-inserted at their OURS neighborhood: after
    /// the nearest preceding marked chunk that survives the merge, else before the nearest
    /// following one, else appended (with a warning). Multiple spans keep their relative order
    /// (plan §7 R2: "merge keeps unmarked text verbatim").</item>
    /// <item><b>Safety</b> — a chunk flagged <see cref="ImportChunk.Malformed"/> is never
    /// auto-adopted: an effective <c>AdoptNew</c> on a malformed entry is forced to
    /// <c>KeepCurrent</c> with a warning (plan §6.1 / §7 R2). The differ already applies this to
    /// its defaults — the merge re-guards when the user leaves the decision at
    /// <see cref="ChunkDecision.Default"/> or explicitly overrides to <c>AdoptNew</c>.</item>
    /// <item><b>Aux files</b> — whole-file aux entries from the differ's file pass
    /// (reimport-multifile.plan.md D2/D3/D6; <see cref="ImportChunk.Type"/> = <c>"auxfile"</c>)
    /// are diverted out of the marked sequence before emission: they are not spans of the main
    /// text, so the user-owned re-insertion and anchor lookups never see them. Their resolved
    /// decision materializes as the whole file text in <see cref="MergeResult.MergedFiles"/>
    /// (adopt → NEW text, keep → CURRENT text falling back to BASE, hand-merged → the user's
    /// text) or a name in <see cref="MergeResult.DeletedFiles"/> (delete). No marker re-wrapping —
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
            List<ImportChunk> baseChunks = run.BaseElements ?? new List<ImportChunk>();
            string currentText = run.CurrentText ?? "";
            string newText = run.NewText ?? "";
            string baseText = run.BaseText ?? "";

            // --- Lookups for verbatim spans, keyed by marker id (the parser's invariant: each
            //     marked span's Text is the exact input slice, start marker through end marker).
            XenonMarkerParseResult ours = XenonMarkerParser.Parse(currentText);
            var oursSpans = MarkedSpansBy(ours);
            var newSpans = MarkedSpansBy(XenonMarkerParser.Parse(newText));
            var baseSpans = MarkedSpansBy(XenonMarkerParser.Parse(baseText));

            // --- BASE id of each THEIRS chunk, by fingerprint (the aligner's exact-identity
            //     rule, without re-running the alignment — Align records IdentityGuess on the
            //     chunks, which would mutate the report's own objects). The markers in the
            //     current text were written with the BASE ids, so this is the id to look up. ---
            var baseIdBySrc = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (ImportChunk b in baseChunks)
            {
                if (b == null)
                {
                    continue;
                }

                string src = Src16(b);
                if (src.Length > 0 && !string.IsNullOrEmpty(b.Id) && !baseIdBySrc.ContainsKey(src))
                {
                    baseIdBySrc[src] = b.Id;
                }
            }

            // --- 1) the final marked sequence: report order, USER_OWNED display-only, Delete omitted. ---
            //     Aux-file entries (reimport-multifile.plan.md D6) are diverted out of the loop
            //     before emission — they are whole files, not spans of the main text, so they must
            //     not enter the marked sequence (the user-owned re-insertion and anchor lookups
            //     below operate on main-text items); their text lands in MergedFiles / DeletedFiles.
            var items = new List<string>();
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

                items.Add(Emit(d, effective, oursSpans, newSpans, baseSpans, baseIdBySrc, result.Warnings));
            }

            // --- 2) user-owned (unmarked) OURS spans, re-inserted at their OURS neighborhood. ---
            //     Spans are assigned to a slot (k = "between item k−1 and item k"), then spliced
            //     into the items list in slot order with the OURS relative order kept within a slot
            //     (plan §7 R2: "merge keeps unmarked text verbatim").
            var slots = new Dictionary<int, List<string>>();
            foreach (ParsedSpan span in ours.Spans)
            {
                if (span == null || span.Marked)
                {
                    continue;
                }

                int slot = SlotOfNearestAnchor(items, ours, span);
                if (slot < 0)
                {
                    // Truly unanchored (no surviving chunk before or after): append at the end.
                    result.Warnings.Add(
                        "user-owned text (lines " + span.StartLine + "–" + span.EndLine +
                        ") could not be placed next to a surviving chunk — appended at the end (plan §7 R2)");
                    slot = items.Count;
                }

                List<string> bucket;
                if (!slots.TryGetValue(slot, out bucket))
                {
                    bucket = new List<string>();
                    slots[slot] = bucket;
                }

                bucket.Add(span.Text ?? "");
            }

            var final = new List<string>(items.Count + slots.Count);
            for (int k = 0; k <= items.Count; k++)
            {
                List<string> bucket;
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

            // --- 3) assemble. ---
            var sb = new StringBuilder();
            foreach (string item in items)
            {
                sb.Append(item);
            }

            result.MergedText = sb.ToString();
            result.MergedFiles[mainFileKey ?? ReImportTargets.MainFile] = result.MergedText;
            result.Succeeded = true;
            return result;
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
        /// byte-verbatim from the side the decision chose, no marker re-wrapping (aux entries carry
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
        // emission
        // ------------------------------------------------------------------

        /// <summary>
        /// Emits one entry as final text.
        /// <list type="bullet">
        /// <item><c>AdoptNew</c> — the verbatim span of the new (THEIRS) text (its markers are
        /// this run's fresh markers, plan §D6.1); re-wrap the body when the new text lacks the
        /// span (hand-built reports).</item>
        /// <item><c>KeepCurrent</c> / <c>Default</c> — the verbatim span of the current (OURS)
        /// text (byte-exact by construction — the idempotent merge is the identity); falling back
        /// to the verbatim BASE span when the user has no copy; re-wrap as the last resort.</item>
        /// <item><c>HandMerged</c> — the user's merged text re-wrapped in the chunk's markers
        /// (empty text falls back to the keep body with a warning — the merge must not emit an
        /// empty chunk).</item>
        /// </list>
        /// </summary>
        static string Emit(
            ElementDiff d,
            ChunkDecision effective,
            Dictionary<string, ParsedSpan> oursSpans,
            Dictionary<string, ParsedSpan> newSpans,
            Dictionary<string, ParsedSpan> baseSpans,
            Dictionary<string, string> baseIdBySrc,
            List<string> warnings)
        {
            ImportChunk c = d.Chunk;
            string id = c != null ? c.Id ?? "" : "";
            string label = id.Length > 0 ? id : "?";

            if (effective == ChunkDecision.AdoptNew)
            {
                ParsedSpan span = newSpans != null && newSpans.TryGetValue(id, out ParsedSpan s) ? s : null;
                if (span != null)
                {
                    return span.Text ?? "";
                }

                warnings.Add(label + ": adopted body re-wrapped — the new text does not carry the span");
                return ReWrap(d, c, d.NewText ?? "", label, warnings);
            }

            if (effective == ChunkDecision.HandMerged)
            {
                string body = d.HandMergedText ?? "";
                if (body.Length == 0)
                {
                    warnings.Add(label + ": hand-merged text is empty — used the kept body instead (plan §D6.1)");
                    body = KeepBody(d);
                }

                return ReWrap(d, c, body, label, warnings);
            }

            // KeepCurrent (and Default — UNCHANGED): keep the current text, else the BASE text.
            if (!string.IsNullOrEmpty(d.CurrentText))
            {
                ParsedSpan span = SpanById(d, oursSpans, baseIdBySrc);
                if (span != null)
                {
                    return span.Text ?? "";
                }

                // The differ found the OURS copy by id (its TryGetOurs), so a miss here means the
                // report was hand-built without the matching span — re-wrap the OURS body.
                warnings.Add(label + ": kept body re-wrapped — the current text does not carry the span");
                return ReWrap(d, c, d.CurrentText, label, warnings);
            }

            // No OURS copy (the user removed it but kept it here, or ADDED-style entries with
            // empty CurrentText): keep the BASE body — verbatim from the BASE text when present.
            string baseBody = d.BaseText ?? "";
            ParsedSpan baseSpan = SpanById(d, baseSpans, baseIdBySrc);
            if (baseSpan != null)
            {
                return baseSpan.Text ?? "";
            }

            if (baseBody.Length > 0)
            {
                warnings.Add(label + ": kept body re-wrapped — the BASE text does not carry the span");
                return ReWrap(d, c, baseBody, label, warnings);
            }

            warnings.Add(label + ": keep body is empty on every side — emitted the (empty) adopted body");
            return ReWrap(d, c, d.NewText ?? "", label, warnings);
        }

        /// <summary>
        /// Re-wraps a body in a chunk's markers (the last-resort path, and the HandMerged path).
        /// <c>sys:*</c> regions are id-only — the generator emits them id-only (all other attrs
        /// null), and an <see cref="ImportChunk"/>/s non-nullable <c>ElementOrder</c>/<c>Inferred</c>
        /// would add <c>order="0" inf="false"</c> and break byte-exactness. Element chunks carry
        /// the full attribute set the parser read (type, block, order, inf, src, gen).
        /// </summary>
        static string ReWrap(ElementDiff d, ImportChunk c, string body, string label, List<string> warnings)
        {
            string id = c != null ? c.Id ?? "" : "";
            if (id.Length == 0)
            {
                warnings.Add(label + ": no marker id — body emitted without markers");
                return body;
            }

            // sys:* regions are id-only — the generator emits them id-only, and an
            // ImportChunk's non-nullable ElementOrder/Inferred would add order="0" inf="false".
            if (c == null || id.StartsWith("sys:", StringComparison.Ordinal))
            {
                return XenonMarkerWriter.WrapChunk(id, body);
            }

            return XenonMarkerWriter.WrapChunk(
                id,
                body,
                c.Type ?? null,
                c.BlockType ?? null,
                c.ElementOrder,
                c.Inferred,
                c.SourceFingerprint ?? null,
                c.Generator ?? null);
        }

        /// <summary>The keep body: the OURS text, or the BASE text when the user has no copy.</summary>
        static string KeepBody(ElementDiff d)
        {
            string current = d.CurrentText ?? "";
            return current.Length > 0 ? current : d.BaseText ?? "";
        }

        // ------------------------------------------------------------------
        // span lookups
        // ------------------------------------------------------------------

        /// <summary>Marked spans of a parsed text, keyed by marker id (first occurrence wins).</summary>
        static Dictionary<string, ParsedSpan> MarkedSpansBy(XenonMarkerParseResult parsed)
        {
            var byId = new Dictionary<string, ParsedSpan>(StringComparer.Ordinal);
            if (parsed == null)
            {
                return byId;
            }

            foreach (ParsedSpan span in parsed.Spans)
            {
                if (span != null && span.Marked && span.Chunk != null && !string.IsNullOrEmpty(span.Chunk.Id)
                    && !byId.ContainsKey(span.Chunk.Id))
                {
                    byId[span.Chunk.Id] = span;
                }
            }

            return byId;
        }

        /// <summary>
        /// The span of <paramref name="spans"/> for an entry, in the differ's <c>TryGetOurs</c>
        /// order: by the BASE id the text was written with (resolved from the entry's fingerprint
        /// — pair entries carry the THEIRS chunk, whose id only matches when the fingerprint did
        /// not change), then by the entry's own id (REMOVED entries carry the BASE chunk, so this
        /// is the id itself).
        /// </summary>
        static ParsedSpan SpanById(
            ElementDiff d,
            Dictionary<string, ParsedSpan> spans,
            Dictionary<string, string> baseIdBySrc)
        {
            ImportChunk c = d != null ? d.Chunk : null;
            if (c == null || spans == null)
            {
                return null;
            }

            string src = Src16(c);
            if (src.Length > 0 && baseIdBySrc.TryGetValue(src, out string baseId) && !string.IsNullOrEmpty(baseId))
            {
                ParsedSpan byBase;
                if (spans.TryGetValue(baseId, out byBase))
                {
                    return byBase;
                }
            }

            if (!string.IsNullOrEmpty(c.Id))
            {
                ParsedSpan byOwn;
                if (spans.TryGetValue(c.Id, out byOwn))
                {
                    return byOwn;
                }
            }

            return null;
        }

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

        // ------------------------------------------------------------------
        // user-owned placement
        // ------------------------------------------------------------------

        /// <summary>
        /// The slot a user-owned span goes in — the slot k is "immediately before item k" (slot
        /// 0 = start of the output, slot items.Count = end). The nearest preceding marked chunk
        /// that survived the merge anchors the span after it (slot pos+1), else the nearest
        /// following one anchors it before (slot pos). Returns −1 when the span is unanchored
        /// (no surviving chunk before or after it — the caller appends it with a warning).
        /// </summary>
        static int SlotOfNearestAnchor(List<string> items, XenonMarkerParseResult ours, ParsedSpan span)
        {
            List<ParsedSpan> spans = ours.Spans;
            int index = spans.IndexOf(span);
            if (index < 0)
            {
                return -1;
            }

            // Nearest marked span before.
            for (int i = index - 1; i >= 0; i--)
            {
                string id = MarkedId(spans[i]);
                if (id == null)
                {
                    continue;
                }

                int pos = IndexOfMarker(items, id);
                if (pos >= 0)
                {
                    return pos + 1;
                }
            }

            // Nearest marked span after (the span goes before it).
            for (int i = index + 1; i < spans.Count; i++)
            {
                string id = MarkedId(spans[i]);
                if (id == null)
                {
                    continue;
                }

                int pos = IndexOfMarker(items, id);
                if (pos >= 0)
                {
                    return pos;
                }
            }

            return -1; // unanchored — no surviving chunk on either side
        }

        /// <summary>The marker id of a span (null when unmarked or id-less).</summary>
        static string MarkedId(ParsedSpan span)
        {
            if (span != null && span.Marked && span.Chunk != null && !string.IsNullOrEmpty(span.Chunk.Id))
            {
                return span.Chunk.Id;
            }

            return null;
        }

        /// <summary>The index of the item whose start marker matches <paramref name="id"/> (−1 when none survived).</summary>
        static int IndexOfMarker(List<string> items, string id)
        {
            string prefix = XenonMarkerWriter.MarkerPrefix + " " + XenonMarkerWriter.StartToken + " id=\"" + id + "\"";
            for (int i = 0; i < items.Count; i++)
            {
                if (items[i] != null && items[i].StartsWith(prefix, StringComparison.Ordinal))
                {
                    return i;
                }
            }

            return -1;
        }
    }
}
