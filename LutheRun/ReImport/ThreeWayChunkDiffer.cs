using System;
using System.Collections.Generic;

namespace LutheRun.ReImport
{
    /// <summary>
    /// The three-way differ (plan §D5; work item W3.2) — the engine half of the re-import diff.
    /// Given a completed pipeline result (<see cref="ReImportResult"/>) and the stored import
    /// snapshot (<see cref="ImportSnapshot"/>), it classifies every aligned chunk over its
    /// (BASE, OURS, THEIRS) texts into the seven <see cref="ChunkClassification"/> values,
    /// computes the line-level hunks (<see cref="LineDiff"/>) for CONFLICT / GENERATED_UPDATED,
    /// derives the options delta against the persisted snapshot, and fills the
    /// <see cref="ReImportDiffReport"/> the diff UI binds to (plan §5.2).
    /// <para>
    /// The plan §D5 table, plus the two cases it leaves implicit, resolved here:
    /// O == T != B (the user already edited to exactly the new output) classifies as
    /// GENERATED_UPDATED — adopt-new and keep-user are byte-identical, so nothing is forced on
    /// the user. A chunk the user deleted from the project (no OURS copy) classifies as
    /// USER_EDITED when T == B (keep the deletion) and CONFLICT when T != B (generator update
    /// vs. user deletion; keep the user's state by default and surface it).
    /// </para>
    /// <para>
    /// Malformed chunks are never auto-merged (plan §6.1 / §7 R2): when either side of a pair,
    /// or an added chunk, is <see cref="ImportChunk.Malformed"/>, the default decision is forced
    /// to <see cref="ChunkDecision.KeepCurrent"/> even when the classification would adopt new.
    /// </para>
    /// <para>
    /// G4 "why did this change?" (plan §D5): for aligned elements, the snapshot's
    /// <c>sourceHtml.fullHtml</c> (the 4 KB <c>previewHtml</c> for pre-full-field snapshots) is
    /// compared with the new run's untruncated <see cref="ImportChunk.SourceHtml"/> — different →
    /// <see cref="ReasonSourceChanged"/>, equal → <see cref="ReasonNoSourceChange"/>. (Comparing
    /// the two 4 KB previews instead misreads long elements whose first 4 KB match.) For
    /// ADDED / REMOVED entries one side has no element at all, so the options delta decides:
    /// options changed → <see cref="ReasonNoSourceChange"/> (e.g. a filter toggle), otherwise
    /// <see cref="ReasonSourceChanged"/>. System regions are generator-driven and always get
    /// <see cref="ReasonNoSourceChange"/>.
    /// </para>
    /// <para>
    /// Report entry order: THEIRS document order for the marked entries (paired + ADDED
    /// interleaved, then REMOVED in BASE order), then USER_OWNED entries in OURS document order.
    /// The merge runner (W4.1) re-derives user-owned placement from the parser spans (plan
    /// §D6.1); the report order is display order.
    /// </para>
    /// <para>
    /// Aux-file file pass (reimport-multifile.plan.md D2/D3): after the element pass, one synthetic
    /// whole-file entry per aux-file name in the union of BASE (<see cref="ImportSnapshot.AuxFileContents"/>),
    /// CURRENT (<see cref="ReImportResult.CurrentAuxFiles"/>) and NEW (<see cref="ReImportResult.NewAuxFiles"/>) —
    /// <c>Id = "aux:&lt;name&gt;"</c>, type "auxfile", whole-file texts, name-sorted. Classification mirrors the
    /// element rules over the D3 matrix: a file with no recorded BASE degrades to USER_EDITED keep-default +
    /// note (Q2 — safe and self-healing via the post-merge snapshot), and REMOVED defaults to delete except
    /// when the run carries the online-fetch-failed warning (Q7: keep-by-default). Main-file entries carry
    /// <see cref="ElementDiff.FileName"/> = the snapshot's target-file name; aux entries carry their own name,
    /// so the UI can group. When no aux files exist anywhere the pass adds nothing and the report is
    /// byte-identical to the single-file shape (regression gate).
    /// </para>
    /// Pure: no I/O, no UI. Null/empty inputs degrade to an empty report.
    /// </summary>
    public static class ThreeWayChunkDiffer
    {
        /// <summary>G4 reason: the element's source HTML differs between the base snapshot and the new run.</summary>
        public const string ReasonSourceChanged = "Source HTML changed";

        /// <summary>G4 reason: the element's source HTML is unchanged — the change is generator/options-driven.</summary>
        public const string ReasonNoSourceChange = "No source change — generator/options change";

        /// <summary>
        /// Name of the options-delta sentinel row — one row reported when the options hash
        /// changed but no stored per-setting value changed (covers theme libs / macros / planned
        /// cameras / <c>Filter.*</c>, which the persisted snapshot does not store individually).
        /// </summary>
        public const string OptionsHashChangeName = "OptionsHash";

        // --- aux-file ChangeReason strings (reimport-multifile.plan.md D3) ---

        /// <summary>Aux-file reason: the generated panel definitions differ between the base run and this run.</summary>
        public const string ReasonPanelDefinitionsChanged = "panel definitions changed between runs";

        /// <summary>Aux-file reason: the user edited the file in the project; generation is unchanged (or the user deleted it).</summary>
        public const string ReasonUserEditedPanelFile = "user edited panel file";

        /// <summary>Aux-file reason: this run generates a file the import never generated before.</summary>
        public const string ReasonNewPanelFile = "new panel file in this run";

        /// <summary>Aux-file reason: this run no longer generates the file (Q6: delete by default).</summary>
        public const string ReasonNoLongerGenerated = "no longer generated by this run";

        /// <summary>Aux-file reason (Q7): the absence is caused by an online fetch failure — kept by default.</summary>
        public const string ReasonFetchFailedKeptByDefault = "online panel fetch failed — kept by default; delete if intentional";

        /// <summary>Aux-file reason (Q2 degradation): no recorded BASE for this file — new vs. current only, keep-default.</summary>
        public const string ReasonNoBaseRecorded = "no base recorded for this file — showing new vs current only";

        /// <summary>
        /// Runs the three-way diff over <paramref name="result"/> against
        /// <paramref name="snapshot"/> and returns the assembled report (plan §D5). Both
        /// parameters may be null — the result degrades to an empty report (no exceptions).
        /// </summary>
        public static ReImportDiffReport Diff(ReImportResult result, ImportSnapshot snapshot)
        {
            ReImportResult r = result ?? new ReImportResult();

            var report = new ReImportDiffReport { Result = r };

            // --- summary: source HTML identity (plan §5.2 "source HTML: changed|identical (sha)") ---
            string snapshotSha = snapshot?.SourceHtml?.Sha256 ?? "";
            string newSha = r.SourceHtmlSha256 ?? "";
            report.SnapshotSourceHtmlSha256 = snapshotSha;
            report.NewSourceHtmlSha256 = newSha;
            report.SourceHtmlChanged = snapshotSha.Length > 0 && newSha.Length > 0
                && !string.Equals(snapshotSha, newSha, StringComparison.OrdinalIgnoreCase);

            // --- summary: options delta vs. the persisted snapshot (plan §D4.2, §10.3) ---
            OptionsDelta optionsDelta = ComputeOptionsDelta(snapshot?.Options, r.OptionsSnapshot);
            report.OptionChanges = optionsDelta.Changes;
            report.OptionsChangedCount = optionsDelta.ChangedCount;
            bool optionsChanged = optionsDelta.HasChanges;

            // --- OURS side: current project text, parsed for marked chunks + user-owned spans ---
            XenonMarkerParseResult ours = XenonMarkerParser.Parse(r.CurrentText ?? "");
            var oursById = new Dictionary<string, ImportChunk>(StringComparer.Ordinal);
            foreach (ImportChunk chunk in ours.Chunks)
            {
                if (chunk != null && !string.IsNullOrEmpty(chunk.Id) && !oursById.ContainsKey(chunk.Id))
                {
                    oursById[chunk.Id] = chunk;
                }
            }

            // --- BASE x THEIRS alignment (W3.1) ---
            AlignmentResult alignment = ChunkAligner.Align(r.BaseElements, r.NewElements);
            var pairByTheirs = new Dictionary<ImportChunk, AlignedChunkPair>();
            foreach (AlignedChunkPair pair in alignment.Pairs)
            {
                if (pair != null && pair.Theirs != null)
                {
                    pairByTheirs[pair.Theirs] = pair;
                }
            }

            // --- snapshot element index (G4 preview lookup, by id and by fingerprint src) ---
            var snapshotElById = new Dictionary<string, SnapshotElement>(StringComparer.Ordinal);
            var snapshotElBySrc = new Dictionary<string, SnapshotElement>(StringComparer.OrdinalIgnoreCase);
            if (snapshot != null)
            {
                foreach (SnapshotElement se in snapshot.Elements)
                {
                    if (se == null)
                    {
                        continue;
                    }

                    if (!string.IsNullOrEmpty(se.Id) && !snapshotElById.ContainsKey(se.Id))
                    {
                        snapshotElById[se.Id] = se;
                    }

                    string src = SrcPrefix(se.Fingerprint);
                    if (src.Length > 0 && !snapshotElBySrc.ContainsKey(src))
                    {
                        snapshotElBySrc[src] = se;
                    }
                }
            }

            // --- element entries, THEIRS document order (pairs + ADDED interleaved), then REMOVED ---
            var entries = new List<ElementDiff>();
            List<ImportChunk> theirs = r.NewElements ?? new List<ImportChunk>();
            foreach (ImportChunk t in theirs)
            {
                if (t == null)
                {
                    continue;
                }

                if (pairByTheirs.TryGetValue(t, out AlignedChunkPair pair))
                {
                    entries.Add(MakePairEntry(pair, oursById, snapshotElById, snapshotElBySrc, optionsChanged));
                }
                else
                {
                    entries.Add(MakeAddedEntry(t, optionsChanged));
                }
            }

            foreach (ImportChunk b in alignment.Removed)
            {
                if (b == null)
                {
                    continue;
                }

                entries.Add(MakeRemovedEntry(b, oursById, snapshotElById, snapshotElBySrc, optionsChanged));
            }

            // --- USER_OWNED entries (unmarked OURS spans, OURS document order) ---
            foreach (ParsedSpan span in ours.Spans)
            {
                if (span == null || span.Marked)
                {
                    continue;
                }

                ImportChunk owned = new ImportChunk
                {
                    Marked = false,
                    Classification = ChunkClassification.USER_OWNED,
                    XenonCode = span.Text ?? "",
                    LineStart = span.StartLine,
                    LineEnd = span.EndLine,
                };

                // Spec §3.5: USER_OWNED → Diff("", oo, "") → every row AddedCurrent.
                List<ThreeWayLineRow> ownedLines = ThreeWayLineDiff.Diff("", span.Text ?? "", "");

                entries.Add(new ElementDiff
                {
                    Chunk = owned,
                    Classification = ChunkClassification.USER_OWNED,
                    BaseText = "",
                    CurrentText = span.Text ?? "",
                    NewText = "",
                    ThreeWayLines = ownedLines,
                    ThreeWayHunks = ThreeWayLineDiff.GroupHunks(ownedLines),
                    Decision = ChunkDecision.Default,
                });
            }

            // --- aux-file file pass (reimport-multifile.plan.md D2/D3): whole-file pseudo-element entries,
            //     name-sorted after the element + USER_OWNED entries. Main-file entries carry the target
            //     file name so the UI can group; aux entries carry their own names (D5). When no aux files
            //     exist anywhere this adds nothing — the single-file report shape is unchanged. ---
            string mainFile = snapshot?.TargetFile ?? "";
            foreach (ElementDiff e in entries)
            {
                e.FileName = mainFile;
            }

            AddAuxFileEntries(r, snapshot, entries, optionsChanged);

            // --- summary counts (plan §5.2 summary bar) ---
            foreach (ElementDiff e in entries)
            {
                switch (e.Classification)
                {
                    case ChunkClassification.UNCHANGED: report.UnchangedCount++; break;
                    case ChunkClassification.GENERATED_UPDATED: report.GeneratedUpdatedCount++; break;
                    case ChunkClassification.USER_EDITED: report.UserEditedCount++; break;
                    case ChunkClassification.CONFLICT: report.ConflictCount++; break;
                    case ChunkClassification.ADDED: report.AddedCount++; break;
                    case ChunkClassification.REMOVED: report.RemovedCount++; break;
                    case ChunkClassification.USER_OWNED: report.UserOwnedCount++; break;
                }
            }

            report.Elements = entries;
            return report;
        }

        /// <summary>
        /// The options delta between the persisted snapshot's options and this run's capture
        /// (plan §D4.2). The snapshot stores only the top-level <c>[BoolSetting]</c> values
        /// (<see cref="SnapshotOptions.Settings"/>) plus the canonical
        /// <see cref="SnapshotOptions.Sha256"/>, so the delta is: one row per <c>Settings</c>
        /// key whose value changed (or that appeared / disappeared), plus exactly one sentinel
        /// row (<see cref="OptionsHashChangeName"/>) when the <c>Sha256</c> differs but no
        /// stored setting changed — that covers the options the snapshot does not store
        /// individually (theme libs, macros, planned cameras, <c>Filter.*</c>). The sentinel is
        /// suppressed when setting rows are present (they already explain the hash change).
        /// Rows carry <c>AffectsElementCount = false</c>: the v1 rule is that only
        /// <c>Filter.*</c> changes are known to add/remove elements (plan §10.3 pre-warn uses
        /// the in-memory <see cref="OptionsHasher.Diff"/> shape, which the UI can compute with
        /// full option data before the run). Nulls are treated as empty.
        /// </summary>
        public static OptionsDelta ComputeOptionsDelta(SnapshotOptions baseOptions, OptionsSnapshot newOptions)
        {
            var delta = new OptionsDelta();
            SnapshotOptions b = baseOptions ?? new SnapshotOptions();
            OptionsSnapshot c = newOptions ?? new OptionsSnapshot();

            Dictionary<string, bool> bSettings = b.Settings ?? new Dictionary<string, bool>();
            Dictionary<string, bool> cSettings = c.Settings ?? new Dictionary<string, bool>();

            var keys = new SortedSet<string>(StringComparer.Ordinal);
            foreach (string key in bSettings.Keys)
            {
                keys.Add(key);
            }

            foreach (string key in cSettings.Keys)
            {
                keys.Add(key);
            }

            bool anySettingChange = false;
            foreach (string key in keys)
            {
                bool bHas = bSettings.TryGetValue(key, out bool bValue);
                bool cHas = cSettings.TryGetValue(key, out bool cValue);
                if (bHas && cHas && bValue == cValue)
                {
                    continue;
                }

                anySettingChange = true;
                delta.Changes.Add(new OptionChange
                {
                    Name = key,
                    Previous = bHas ? (object)bValue : null,
                    Current = cHas ? (object)cValue : null,
                    AffectsElementCount = false,
                });
            }

            string bHash = (b.Sha256 ?? "").Trim();
            string cHash = (c.Sha256 ?? "").Trim();
            bool hashDiffers = bHash.Length > 0 && cHash.Length > 0
                && !string.Equals(bHash, cHash, StringComparison.OrdinalIgnoreCase);

            if (hashDiffers && !anySettingChange)
            {
                delta.Changes.Add(new OptionChange
                {
                    Name = OptionsHashChangeName,
                    Previous = bHash,
                    Current = cHash,
                    AffectsElementCount = false,
                });
            }

            return delta;
        }

        static ElementDiff MakePairEntry(
            AlignedChunkPair pair,
            Dictionary<string, ImportChunk> oursById,
            Dictionary<string, SnapshotElement> snapshotElById,
            Dictionary<string, SnapshotElement> snapshotElBySrc,
            bool optionsChanged)
        {
            ImportChunk b = pair.Base;
            ImportChunk t = pair.Theirs;
            string bo = b?.XenonCode ?? "";
            string to = t?.XenonCode ?? "";

            bool hasOurs = TryGetOurs(oursById, b?.Id, t?.Id, out ImportChunk o);
            string oo = hasOurs ? o.XenonCode ?? "" : null;

            // The element's snapshot entry, resolved against the BASE chunk — this is what finds
            // it on a fingerprint change (a hymn number change): the BASE chunk still carries
            // the fingerprint the snapshot was written under, while the entry's own chunk (the
            // THEIRS copy) does not.
            SnapshotElement baseSe = LookupSnapshotElement(b, snapshotElById, snapshotElBySrc);

            // Plan §D5 over (B, O, T); O absent = the user deleted the chunk (class doc).
            ChunkClassification cls;
            if (hasOurs)
            {
                if (bo == oo)
                {
                    cls = bo == to ? ChunkClassification.UNCHANGED : ChunkClassification.GENERATED_UPDATED;
                }
                else if (to == bo)
                {
                    cls = ChunkClassification.USER_EDITED;
                }
                else
                {
                    cls = oo == to ? ChunkClassification.GENERATED_UPDATED : ChunkClassification.CONFLICT;
                }
            }
            else
            {
                cls = to == bo ? ChunkClassification.USER_EDITED : ChunkClassification.CONFLICT;
            }

            ChunkDecision decision = DefaultDecision(cls);
            if ((b?.Malformed == true || t?.Malformed == true) && decision == ChunkDecision.AdoptNew)
            {
                decision = ChunkDecision.KeepCurrent; // never auto-merge malformed (plan §6.1 / §7 R2)
            }

            b.Classification = cls;
            t.Classification = cls;
            if (hasOurs)
            {
                o.Classification = cls;
            }

            // Spec §3.5: the three-way rows are filled for EVERY pair entry (not just
            // CONFLICT/GENERATED_UPDATED) — the display needs USER_EDITED / REMOVED-style rows too.
            List<ThreeWayLineRow> threeWayLines = ThreeWayLineDiff.Diff(bo, hasOurs ? oo : "", to);

            return new ElementDiff
            {
                Chunk = t,
                Classification = cls,
                IdentityGuess = !pair.ExactMatch,
                BaseText = bo,
                CurrentText = hasOurs ? oo : "",
                NewText = to,
                BaseSourceHtml = StoredBaseHtml(baseSe),
                Hunks = (cls == ChunkClassification.CONFLICT || cls == ChunkClassification.GENERATED_UPDATED)
                    ? LineDiff.Diff(hasOurs ? oo : "", to)
                    : new List<Hunk>(),
                ThreeWayLines = threeWayLines,
                ThreeWayHunks = ThreeWayLineDiff.GroupHunks(threeWayLines),
                ChangeReason = ComputeReason(cls, b, t, baseSe, optionsChanged),
                Decision = decision,
            };
        }

        static ElementDiff MakeAddedEntry(
            ImportChunk t,
            bool optionsChanged)
        {
            ChunkDecision decision = ChunkDecision.AdoptNew;
            if (t.Malformed)
            {
                decision = ChunkDecision.KeepCurrent; // never auto-merge malformed (plan §6.1 / §7 R2)
            }

            t.Classification = ChunkClassification.ADDED;

            // Spec §3.5: ADDED → Diff("", "", to) → every row AddedNew.
            List<ThreeWayLineRow> threeWayLines = ThreeWayLineDiff.Diff("", "", t.XenonCode ?? "");

            return new ElementDiff
            {
                Chunk = t,
                Classification = ChunkClassification.ADDED,
                BaseText = "",
                CurrentText = "",
                NewText = t.XenonCode ?? "",
                ThreeWayLines = threeWayLines,
                ThreeWayHunks = ThreeWayLineDiff.GroupHunks(threeWayLines),
                // No BASE counterpart — no stored base markup (BaseSourceHtml stays empty).
                ChangeReason = ComputeReason(ChunkClassification.ADDED, null, t, null, optionsChanged),
                Decision = decision,
            };
        }

        static ElementDiff MakeRemovedEntry(
            ImportChunk b,
            Dictionary<string, ImportChunk> oursById,
            Dictionary<string, SnapshotElement> snapshotElById,
            Dictionary<string, SnapshotElement> snapshotElBySrc,
            bool optionsChanged)
        {
            bool hasOurs = TryGetOurs(oursById, b.Id, null, out ImportChunk o);
            // R2-6: a removed element the user had edited (their copy differs from the base)
            // is a CONFLICT — the user decides keep/remove. A removed element the user did not
            // edit (original generated/source content, or already absent from the project)
            // defaults to REMOVE (Delete).
            bool userEdited = hasOurs && (o.XenonCode ?? "") != (b.XenonCode ?? "");
            ChunkClassification cls = userEdited
                ? ChunkClassification.CONFLICT
                : ChunkClassification.REMOVED;
            b.Classification = cls;
            if (hasOurs)
            {
                o.Classification = cls;
            }

            // The entry's chunk IS the BASE chunk — its fingerprint is the one the snapshot was
            // written under, so the stored base markup resolves here (the UI's BASE preview for
            // a removed element is this element's own full markup).
            SnapshotElement baseSe = LookupSnapshotElement(b, snapshotElById, snapshotElBySrc);

            // Spec §3.5: REMOVED → Diff(bo, oo ?? "", "") → unedited rows RemovedNew,
            // user-edited rows Conflict (the R2-6 classification above).
            List<ThreeWayLineRow> threeWayLines = ThreeWayLineDiff.Diff(
                b.XenonCode ?? "", hasOurs ? o.XenonCode ?? "" : "", "");

            return new ElementDiff
            {
                Chunk = b,
                Classification = cls,
                BaseText = b.XenonCode ?? "",
                CurrentText = hasOurs ? o.XenonCode ?? "" : "",
                NewText = "",
                ThreeWayLines = threeWayLines,
                ThreeWayHunks = ThreeWayLineDiff.GroupHunks(threeWayLines),
                BaseSourceHtml = StoredBaseHtml(baseSe),
                ChangeReason = ComputeReason(cls, b, null, baseSe, optionsChanged),
                Decision = DefaultDecision(cls),
            };
        }

        // --- aux-file file pass (reimport-multifile.plan.md D2/D3) -------------------------

        /// <summary>
        /// The aux-file file pass: over the union of BASE, CURRENT and NEW aux-file names, one synthetic
        /// whole-file entry per name — appended after the element + USER_OWNED entries, name-sorted for a
        /// stable report order (D2). The three sides:
        /// <list type="bullet">
        /// <item>BASE = <see cref="ImportSnapshot.AuxFileContents"/> — the recorded generated texts; empty for old
        /// snapshots and for files whose companion entry is missing or unreadable (Phase A skips corrupt aux
        /// entries rather than refusing), so those names degrade per D3/Q2,</item>
        /// <item>CURRENT = <see cref="ReImportResult.CurrentAuxFiles"/> — caller-supplied project texts,</item>
        /// <item>NEW = <see cref="ReImportResult.NewAuxFiles"/> — this run's generated texts.</item>
        /// </list>
        /// A name that appears only in the snapshot's JSON index but has no usable BASE text is treated as having
        /// no BASE. When all three sides are empty nothing is added — the single-file report shape is unchanged.
        /// </summary>
        static void AddAuxFileEntries(ReImportResult r, ImportSnapshot snapshot, List<ElementDiff> entries, bool optionsChanged)
        {
            Dictionary<string, string> baseFiles = snapshot?.AuxFileContents ?? new Dictionary<string, string>(StringComparer.Ordinal);
            Dictionary<string, string> currentFiles = r.CurrentAuxFiles ?? new Dictionary<string, string>(StringComparer.Ordinal);
            Dictionary<string, string> newFiles = r.NewAuxFiles ?? new Dictionary<string, string>(StringComparer.Ordinal);

            // Union of the three name sets — sorted for a stable report order (D2: one entry per aux file).
            var names = new SortedSet<string>(StringComparer.Ordinal);
            foreach (string n in baseFiles.Keys)
            {
                if (!string.IsNullOrEmpty(n))
                {
                    names.Add(n);
                }
            }

            foreach (string n in currentFiles.Keys)
            {
                if (!string.IsNullOrEmpty(n))
                {
                    names.Add(n);
                }
            }

            foreach (string n in newFiles.Keys)
            {
                if (!string.IsNullOrEmpty(n))
                {
                    names.Add(n);
                }
            }

            // Q7: a run whose online panel fetch failed keeps REMOVED files by default.
            bool fetchFailed = HasOnlineFetchFailureWarning(r.Warnings);

            foreach (string name in names)
            {
                entries.Add(MakeAuxFileEntry(
                    name,
                    Lookup(baseFiles, name),
                    Lookup(currentFiles, name),
                    Lookup(newFiles, name),
                    fetchFailed,
                    optionsChanged));
            }
        }

        /// <summary>The side's text for one aux-file name — null when the side has no entry (absent), "" when present but empty.</summary>
        static string Lookup(Dictionary<string, string> files, string name)
        {
            return files.TryGetValue(name, out string v) ? v ?? "" : null;
        }

        /// <summary>
        /// One synthetic whole-file aux entry (reimport-multifile.plan.md D2/D3). The sides are the whole-file
        /// texts; a null side is absent for this file, "" is present but empty. Classification mirrors the element
        /// rules over the D3 matrix: O == T != B is GENERATED_UPDATED (adopt-new and keep-current are byte-identical);
        /// a user-deleted file (no CURRENT) with an unchanged generation keeps the deletion (USER_EDITED keep-default,
        /// like the element rule for deleted chunks); a no-BASE file in CURRENT+NEW degrades to USER_EDITED keep-default
        /// + note (Q2 — never adopts NEW over user text without a decision; self-healing via the post-merge snapshot).
        /// REMOVED defaults to delete (Q6) except when the run carries the online-fetch-failed warning (Q7: keep-by-default).
        /// CONFLICT entries carry the G4 heuristic reason — aux files have no per-file source markup, so exactly what
        /// <see cref="ComputeReason"/> falls back to for a chunk without source HTML on either side.
        /// </summary>
        static ElementDiff MakeAuxFileEntry(string name, string b, string o, string t, bool fetchFailed, bool optionsChanged)
        {
            ChunkClassification cls;
            string reason;

            if (o != null && t != null)
            {
                if (b == null)
                {
                    // Q2 degradation: no recorded BASE → keep-current + note.
                    cls = ChunkClassification.USER_EDITED;
                    reason = ReasonNoBaseRecorded;
                }
                else if (o == b)
                {
                    cls = t == b ? ChunkClassification.UNCHANGED : ChunkClassification.GENERATED_UPDATED;
                    reason = cls == ChunkClassification.UNCHANGED ? "" : ReasonPanelDefinitionsChanged;
                }
                else if (t == b)
                {
                    // The reported case — the user edited the file, generation is unchanged.
                    cls = ChunkClassification.USER_EDITED;
                    reason = ReasonUserEditedPanelFile;
                }
                else if (o == t)
                {
                    // The user already edited to exactly the new output — nothing forced on them.
                    cls = ChunkClassification.GENERATED_UPDATED;
                    reason = ReasonPanelDefinitionsChanged;
                }
                else
                {
                    // Both sides differ from BASE and each other — 3-way resolve over whole-file hunks (round-5 UI).
                    cls = ChunkClassification.CONFLICT;
                    reason = optionsChanged ? ReasonNoSourceChange : ReasonSourceChanged;
                }
            }
            else if (t != null)
            {
                if (b == null)
                {
                    // Q4: a new panel file is adopted by default, like element ADDED.
                    cls = ChunkClassification.ADDED;
                    reason = ReasonNewPanelFile;
                }
                else if (t == b)
                {
                    // The user deleted a generated file and the generation is unchanged — keep the deletion.
                    cls = ChunkClassification.USER_EDITED;
                    reason = ReasonUserEditedPanelFile;
                }
                else
                {
                    // Generator update vs. user deletion — surface it, keep the user's state by default.
                    cls = ChunkClassification.CONFLICT;
                    reason = optionsChanged ? ReasonNoSourceChange : ReasonSourceChanged;
                }
            }
            else if (b == null)
            {
                // CURRENT only: a hand-added aux file the import never generated — never touched.
                cls = ChunkClassification.USER_OWNED;
                reason = "";
            }
            else
            {
                // BASE present, no NEW side: no longer generated by this run (Q6: delete by default).
                cls = ChunkClassification.REMOVED;
                reason = fetchFailed ? ReasonFetchFailedKeptByDefault : ReasonNoLongerGenerated;
            }

            ChunkDecision decision = DefaultDecision(cls);
            if (cls == ChunkClassification.REMOVED && fetchFailed)
            {
                // Q7: a network blip must not delete user-edited panels — keep by default, delete if intentional.
                decision = ChunkDecision.KeepCurrent;
            }

            // D2 synthetic chunk: Id "aux:<name>", type "auxfile", whole-file text. The primary side for
            // Chunk.XenonCode mirrors the element entries — THEIRS when present, else BASE (REMOVED), else CURRENT.
            string primary = t ?? b ?? o;
            ImportChunk chunk = new ImportChunk
            {
                Id = "aux:" + name,
                Type = "auxfile",
                Marked = false, // not a marker-delimited region of any file — the whole file is the unit (Q1)
                XenonCode = primary ?? "",
                LineStart = 1,
                LineEnd = CountLines(primary ?? ""),
                Classification = cls,
            };

            // Spec §3.5 convention: an absent side is "" — ADDED → Diff("", "", t), REMOVED → Diff(b, o ?? "", "").
            List<ThreeWayLineRow> threeWayLines = ThreeWayLineDiff.Diff(b ?? "", o ?? "", t ?? "");

            return new ElementDiff
            {
                Chunk = chunk,
                Classification = cls,
                FileName = name,
                BaseText = b ?? "",
                CurrentText = o ?? "",
                NewText = t ?? "",
                Hunks = (cls == ChunkClassification.CONFLICT || cls == ChunkClassification.GENERATED_UPDATED)
                    ? LineDiff.Diff(o ?? "", t ?? "")
                    : new List<Hunk>(),
                ThreeWayLines = threeWayLines,
                ThreeWayHunks = ThreeWayLineDiff.GroupHunks(threeWayLines),
                ChangeReason = reason,
                Decision = decision,
            };
        }

        /// <summary>
        /// Q7 (reimport-multifile.plan.md): does the run carry the online-fetch-failed warning — REMOVED aux files
        /// then keep by default instead of delete-by-default. Matches on the
        /// <see cref="PipelineRunner.WarningOnlinePanelFetchFailed"/> prefix, not the full sentence.
        /// </summary>
        static bool HasOnlineFetchFailureWarning(List<string> warnings)
        {
            if (warnings == null)
            {
                return false;
            }

            foreach (string w in warnings)
            {
                if (w != null && w.StartsWith(PipelineRunner.WarningOnlinePanelFetchFailed, StringComparison.Ordinal))
                {
                    return true;
                }
            }

            return false;
        }

        /// <summary>The line count of a whole-file text (a trailing newline does not add an extra line) — the snapshot builder's convention.</summary>
        static int CountLines(string text)
        {
            if (string.IsNullOrEmpty(text))
            {
                return 0;
            }

            int count = 1;
            foreach (char c in text)
            {
                if (c == '\n')
                {
                    count++;
                }
            }

            return count;
        }

        /// <summary>
        /// The plan §D5 default action per classification (plan §5.2: the decision controls are
        /// pre-set per the default action). UNCHANGED and USER_OWNED keep
        /// <see cref="ChunkDecision.Default"/> — they are no-ops in the merge.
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

                default:
                    return ChunkDecision.Default;
            }
        }

        /// <summary>
        /// Why the chunk changed (G4, plan §D5): compare the element's FULL source markup on
        /// both sides — the snapshot's <see cref="SnapshotElementSourceHtml.FullHtml"/> (the
        /// 4 KB <c>PreviewHtml</c> only as a fallback for snapshots written before that field
        /// existed) against the new run's untruncated <see cref="ImportChunk.SourceHtml"/>
        /// (its <c>SourceHtmlPreview</c> as fallback). Different → <see cref="ReasonSourceChanged"/>;
        /// equal → <see cref="ReasonNoSourceChange"/>. Comparing the two 4 KB previews instead
        /// misreads long elements (hymns with images, long readings) whose first 4 KB happened
        /// to be identical as "no source change". For ADDED / REMOVED entries one side has no
        /// element at all, so the options delta decides: options changed →
        /// <see cref="ReasonNoSourceChange"/> (e.g. a filter toggle), otherwise
        /// <see cref="ReasonSourceChanged"/>. System regions are generator-driven and always get
        /// <see cref="ReasonNoSourceChange"/>.
        /// </summary>
        static string ComputeReason(
            ChunkClassification cls,
            ImportChunk baseChunk,
            ImportChunk theirsChunk,
            SnapshotElement baseSe,
            bool optionsChanged)
        {
            if (cls == ChunkClassification.UNCHANGED)
            {
                return "";
            }

            // System regions are generator/options-driven boilerplate, not source-driven content.
            if (IsRegion(baseChunk))
            {
                return ReasonNoSourceChange;
            }

            string baseHtml = baseSe != null
                ? (string.IsNullOrEmpty(baseSe.SourceHtml?.FullHtml)
                    ? baseSe.SourceHtml?.PreviewHtml ?? ""
                    : baseSe.SourceHtml.FullHtml)
                : baseChunk?.SourceHtmlPreview ?? "";
            string newHtml = theirsChunk?.SourceHtml ?? "";
            if (newHtml.Length == 0)
            {
                newHtml = theirsChunk?.SourceHtmlPreview ?? "";
            }

            // Compare only when both sides actually carry markup; otherwise fall back to the
            // options heuristic (a missing new-side preview must not read as "source changed").
            if (baseHtml.Length > 0 && newHtml.Length > 0)
            {
                // A pre-full-field snapshot stores only the 4 KB preview: compare like-for-like
                // (the leading portion of the new markup of that length) to keep the old
                // preview-vs-preview verdicts.
                string newSide = newHtml;
                if (baseSe == null || string.IsNullOrEmpty(baseSe.SourceHtml?.FullHtml))
                {
                    if (newSide.Length > baseHtml.Length)
                    {
                        newSide = newSide.Substring(0, baseHtml.Length);
                    }
                }

                return string.Equals(baseHtml, newSide, StringComparison.Ordinal)
                    ? ReasonNoSourceChange
                    : ReasonSourceChanged;
            }

            return optionsChanged ? ReasonNoSourceChange : ReasonSourceChanged;
        }

        /// <summary>
        /// The element's stored FULL source markup — <see cref="SnapshotElementSourceHtml.FullHtml"/>
        /// with the 4 KB <c>PreviewHtml</c> as fallback (snapshots written before the full-markup
        /// field decode to an empty <c>FullHtml</c>). Empty string when the element is absent or
        /// carries no stored markup.
        /// </summary>
        static string StoredBaseHtml(SnapshotElement se)
        {
            if (se?.SourceHtml == null)
            {
                return "";
            }

            if (!string.IsNullOrEmpty(se.SourceHtml.FullHtml))
            {
                return se.SourceHtml.FullHtml;
            }

            return se.SourceHtml.PreviewHtml ?? "";
        }

        static bool IsRegion(ImportChunk chunk)
        {
            return chunk != null && (chunk.Id ?? "").StartsWith("sys:", StringComparison.Ordinal);
        }

        /// <summary>
        /// Locates the OURS-side copy of a chunk. Tries the BASE id first — the markers in the
        /// current project text were written by the last applied import, so they carry the BASE
        /// text's ids — then the THEIRS id (identical when the fingerprint did not change).
        /// </summary>
        static bool TryGetOurs(Dictionary<string, ImportChunk> oursById, string baseId, string theirsId, out ImportChunk chunk)
        {
            chunk = null;
            if (baseId != null && oursById.TryGetValue(baseId, out chunk))
            {
                return true;
            }

            if (theirsId != null && theirsId != baseId && oursById.TryGetValue(theirsId, out chunk))
            {
                return true;
            }

            chunk = null;
            return false;
        }

        static SnapshotElement LookupSnapshotElement(
            ImportChunk chunk,
            Dictionary<string, SnapshotElement> byId,
            Dictionary<string, SnapshotElement> bySrc)
        {
            if (chunk == null)
            {
                return null;
            }

            if (!string.IsNullOrEmpty(chunk.Id) && byId.TryGetValue(chunk.Id, out SnapshotElement byIdHit))
            {
                return byIdHit;
            }

            string src = SrcPrefix(chunk.Fingerprint);
            if (src.Length == 0)
            {
                src = SrcPrefix(chunk.SourceFingerprint);
            }

            if (src.Length > 0 && bySrc.TryGetValue(src, out SnapshotElement bySrcHit))
            {
                return bySrcHit;
            }

            return null;
        }

        /// <summary>The marker <c>src</c> attribute — first 16 chars of the fingerprint ("" when absent/short).</summary>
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
