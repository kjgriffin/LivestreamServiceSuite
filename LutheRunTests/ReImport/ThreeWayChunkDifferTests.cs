using System.Collections.Generic;
using System.Linq;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using LutheRun.ReImport;

namespace LutheRun.ReImport.Tests
{
    /// <summary>
    /// W3.2 — <see cref="ThreeWayChunkDiffer"/>: the seven-way (BASE, OURS, THEIRS) classification
    /// of plan §D5, the default decisions, the malformed-chunk KeepCurrent forcing (plan §6.1/§7 R2),
    /// the options-delta sentinel row, the G4 "why did this change?" reasons, the source-HTML
    /// identity summary, and the report entry order — plus the aux-file file pass
    /// (reimport-multifile.plan.md D2/D3): the full classification matrix over whole-file texts,
    /// the Q2 no-BASE degradation, the Q7 fetch-failure keep-by-default, and the single-file
    /// regression gate.
    /// </summary>
    [TestClass]
    public class ThreeWayChunkDifferTests
    {
        // --- helpers ---------------------------------------------------------------

        static ImportChunk El(string id, string src, string type, string body)
        {
            return new ImportChunk
            {
                Id = id,
                SourceFingerprint = src,
                Type = type,
                XenonCode = body,
                Marked = true,
            };
        }

        static ImportChunk Sys(string id, string body)
        {
            return new ImportChunk { Id = id, XenonCode = body, Marked = true };
        }

        /// <summary>
        /// A consistent v2 snapshot for the given BASE chunks (element-tracking-v2.plan.md §D4 test
        /// convention): BaseText is the unmarked concatenation of the chunk bodies — exactly what the
        /// v2 pipeline emits — and each chunk becomes an element unit with its exact line geometry and
        /// slice hash, so the re-anchor resolves every unit against a matching current text.
        /// </summary>
        static ImportSnapshot SnapshotOf(List<ImportChunk> baseChunks, string targetFile = "")
        {
            var snap = new ImportSnapshot { TargetFile = targetFile ?? "" };

            string text = "";
            List<string> bodies = new List<string>();
            foreach (ImportChunk c in baseChunks ?? new List<ImportChunk>())
            {
                bodies.Add(c?.XenonCode ?? "");
            }

            for (int i = 0; i < bodies.Count; i++)
            {
                if (i > 0)
                {
                    text += "\n";
                }

                text += bodies[i];
            }

            snap.BaseText = text;
            int cursor = 0;
            for (int i = 0; i < bodies.Count; i++)
            {
                string body = bodies[i];
                int lines = LineGeometry.CountLines(body);
                snap.TrackedUnits.Add(new TrackedUnit
                {
                    Kind = TrackedUnit.KindElement,
                    Id = baseChunks[i].Id ?? "",
                    File = snap.TargetFile ?? "",
                    StartLine = cursor + 1,
                    EndLine = cursor + lines,
                    LineCount = lines,
                    Sha256 = OptionsHasher.Sha256Hex(lines > 0 ? LineGeometry.Slice(text, cursor + 1, cursor + lines) : ""),
                });
                cursor += lines;
            }

            return snap;
        }

        static ReImportDiffReport Run(ReImportResult result, ImportSnapshot snapshot = null)
        {
            // No explicit snapshot → build the consistent v2 one from the BASE chunks (the differ's
            // re-anchor needs the index to resolve OURS bodies — element-tracking-v2.plan.md §D4).
            return ThreeWayChunkDiffer.Diff(result, snapshot ?? SnapshotOf(result.BaseElements));
        }

        static ReImportResult One(ImportChunk b, ImportChunk t, string currentText)
        {
            return new ReImportResult
            {
                BaseElements = new List<ImportChunk> { b },
                NewElements = new List<ImportChunk> { t },
                CurrentText = currentText,
            };
        }

        static ElementDiff Entry(ReImportDiffReport report)
        {
            Assert.HasCount(1, report.Elements);
            return report.Elements[0];
        }

        // 16-hex (64-bit) fingerprint prefixes — collision-safe distinct values.
        const string SrcA = "a1b2c3d4e5f60718";
        const string SrcB = "b2c3d4e5f6071829";
        const string SrcC = "c3d4e5f60718293a";
        const string SrcD = "d4e5f6a7b8c90123";
        const string SrcE = "e5f6a7b8c9d01234";
        const string SrcF = "f6a7b8c9d0123456";

        const string IdA = "el-a1b2";
        const string IdB = "el-b2c3";
        const string IdC = "el-c3d4";
        const string IdD = "el-d4e5";
        const string IdE = "el-e5f6";
        const string IdF = "el-f6a7";

        const string TypeHymn = "LSBElementHymn";

        // --- classification (plan §D5 table) ----------------------------------------

        [TestMethod]
        public void Unchanged_WhenBaseOursAndTheirsIdentical()
        {
            ReImportDiffReport report = Run(One(
                El(IdA, SrcA, TypeHymn, "body-base"),
                El(IdA, SrcA, TypeHymn, "body-base"),
                "body-base"));

            ElementDiff e = Entry(report);
            Assert.AreEqual(ChunkClassification.UNCHANGED, e.Classification);
            Assert.AreEqual(ChunkDecision.Default, e.Decision);
            Assert.IsFalse(e.IdentityGuess);
            Assert.AreEqual("body-base", e.BaseText);
            Assert.AreEqual("body-base", e.CurrentText);
            Assert.AreEqual("body-base", e.NewText);
            Assert.HasCount(0, e.Hunks);
            Assert.AreEqual("", e.ChangeReason, "UNCHANGED entries carry no reason");
            Assert.AreEqual(1, report.UnchangedCount);
            Assert.AreEqual(0, report.GeneratedUpdatedCount + report.UserEditedCount + report.ConflictCount
                + report.AddedCount + report.RemovedCount + report.UserOwnedCount);
        }

        [TestMethod]
        public void GeneratedUpdated_WhenOursUnchangedAndGeneratorChanged()
        {
            ReImportDiffReport report = Run(One(
                El(IdA, SrcA, TypeHymn, "line1\nline2"),
                El(IdA, SrcA, TypeHymn, "line1\nline2-changed"),
                "line1\nline2"));

            ElementDiff e = Entry(report);
            Assert.AreEqual(ChunkClassification.GENERATED_UPDATED, e.Classification);
            Assert.AreEqual(ChunkDecision.AdoptNew, e.Decision);
            Assert.HasCount(1, e.Hunks);
            Assert.IsTrue(e.Hunks[0].IsChange);
            Assert.AreEqual(1, report.GeneratedUpdatedCount);
        }

        [TestMethod]
        public void UserEdited_WhenOursChangedAndGeneratorUnchanged()
        {
            ReImportDiffReport report = Run(One(
                El(IdA, SrcA, TypeHymn, "line1\nline2"),
                El(IdA, SrcA, TypeHymn, "line1\nline2"),
                "line1\nline2 (user edit)"));

            ElementDiff e = Entry(report);
            Assert.AreEqual(ChunkClassification.USER_EDITED, e.Classification);
            Assert.AreEqual(ChunkDecision.KeepCurrent, e.Decision);
            Assert.HasCount(0, e.Hunks, "hunks are only computed for CONFLICT / GENERATED_UPDATED");
            Assert.AreEqual(1, report.UserEditedCount);
        }

        [TestMethod]
        public void Conflict_WhenOursAndTheirsBothChanged()
        {
            ReImportDiffReport report = Run(One(
                El(IdA, SrcA, TypeHymn, "line1\nline2"),
                El(IdA, SrcA, TypeHymn, "line1\nline2 (new)"),
                "line1\nline2 (user)"));

            ElementDiff e = Entry(report);
            Assert.AreEqual(ChunkClassification.CONFLICT, e.Classification);
            Assert.AreEqual(ChunkDecision.KeepCurrent, e.Decision);
            Assert.IsNotEmpty(e.Hunks, "a CONFLICT must carry line-level hunks for the per-hunk UI");
            Assert.AreEqual(1, report.ConflictCount);
        }

        [TestMethod]
        public void GeneratedUpdated_WhenUserAlreadyEditedToNewOutput()
        {
            // O == T != B: adopt-new and keep-user are byte-identical → nothing is forced on the user.
            ReImportDiffReport report = Run(One(
                El(IdA, SrcA, TypeHymn, "body-base"),
                El(IdA, SrcA, TypeHymn, "body-new"),
                "body-new"));

            ElementDiff e = Entry(report);
            Assert.AreEqual(ChunkClassification.GENERATED_UPDATED, e.Classification);
            Assert.AreEqual(ChunkDecision.AdoptNew, e.Decision);
        }

        [TestMethod]
        public void UserEdited_WhenUserDeletedChunkAndTheirsEqualsBase()
        {
            // O absent = the user deleted the chunk; keeping the user's state = dropping it.
            ReImportDiffReport report = Run(One(
                El(IdA, SrcA, TypeHymn, "body-base"),
                El(IdA, SrcA, TypeHymn, "body-base"),
                ""));

            ElementDiff e = Entry(report);
            Assert.AreEqual(ChunkClassification.USER_EDITED, e.Classification);
            Assert.AreEqual(ChunkDecision.KeepCurrent, e.Decision);
            Assert.AreEqual("", e.CurrentText);
            Assert.AreEqual(1, report.UserEditedCount);
        }

        [TestMethod]
        public void Conflict_WhenUserDeletedChunkAndTheirsDiffers()
        {
            ReImportDiffReport report = Run(One(
                El(IdA, SrcA, TypeHymn, "body-base"),
                El(IdA, SrcA, TypeHymn, "body-new"),
                ""));

            ElementDiff e = Entry(report);
            Assert.AreEqual(ChunkClassification.CONFLICT, e.Classification);
            Assert.AreEqual(ChunkDecision.KeepCurrent, e.Decision);
        }

        [TestMethod]
        public void Added_WhenChunkOnlyInTheirs()
        {
            ReImportResult result = new ReImportResult
            {
                BaseElements = new List<ImportChunk> { El(IdA, SrcA, TypeHymn, "body-base") },
                NewElements = new List<ImportChunk>
                {
                    El(IdA, SrcA, TypeHymn, "body-base"),
                    El(IdF, SrcF, TypeHymn, "body-new"),
                },
                CurrentText = "body-base",
            };

            ReImportDiffReport report = Run(result);
            Assert.HasCount(2, report.Elements);

            ElementDiff added = report.Elements[1];
            Assert.AreEqual(ChunkClassification.ADDED, added.Classification);
            Assert.AreEqual(ChunkDecision.AdoptNew, added.Decision);
            Assert.AreEqual("", added.BaseText);
            Assert.AreEqual("", added.CurrentText);
            Assert.AreEqual("body-new", added.NewText);
            Assert.AreEqual(1, report.AddedCount);
        }

        [TestMethod]
        public void Removed_WhenChunkOnlyInBase()
        {
            ReImportResult result = new ReImportResult
            {
                BaseElements = new List<ImportChunk>
                {
                    El(IdA, SrcA, TypeHymn, "body-a"),
                    El(IdE, SrcE, TypeHymn, "body-e"),
                },
                NewElements = new List<ImportChunk> { El(IdA, SrcA, TypeHymn, "body-a") },
                CurrentText = "body-a\nbody-e",
            };

            ReImportDiffReport report = Run(result);
            Assert.HasCount(2, report.Elements);

            ElementDiff removed = report.Elements[1];
            Assert.AreEqual(ChunkClassification.REMOVED, removed.Classification);
            Assert.AreEqual(ChunkDecision.Delete, removed.Decision, "R2-6: an unedited removed element defaults to REMOVE");
            Assert.AreEqual("body-e", removed.BaseText);
            Assert.AreEqual("body-e", removed.CurrentText, "the user's copy is surfaced for the report");
            Assert.AreEqual("", removed.NewText);
            Assert.AreEqual(1, report.RemovedCount);
        }

        [TestMethod]
        public void Removed_UserEdited_BecomesConflict()
        {
            // R2-6: a removed element the user had edited (their copy differs from the base) is a
            // CONFLICT — the user decides keep vs. remove — not a REMOVED.
            ReImportResult result = new ReImportResult
            {
                BaseElements = new List<ImportChunk>
                {
                    El(IdA, SrcA, TypeHymn, "body-a"),
                    El(IdE, SrcE, TypeHymn, "body-e"),
                },
                NewElements = new List<ImportChunk> { El(IdA, SrcA, TypeHymn, "body-a") },
                CurrentText = "body-a\nbody-e (user edit)",
            };

            ReImportDiffReport report = Run(result);
            Assert.HasCount(2, report.Elements);

            ElementDiff conflict = report.Elements[1];
            Assert.AreEqual(ChunkClassification.CONFLICT, conflict.Classification,
                "R2-6: a user-edited removed element is a CONFLICT, not a REMOVED");
            Assert.AreEqual(ChunkDecision.KeepCurrent, conflict.Decision,
                "a CONFLICT keeps its default (the user picks the strategy)");
            Assert.AreEqual("body-e", conflict.BaseText);
            Assert.AreEqual("body-e (user edit)", conflict.CurrentText);
            Assert.AreEqual("", conflict.NewText);
            Assert.AreEqual(1, report.ConflictCount);
            Assert.AreEqual(0, report.RemovedCount);
        }

        [TestMethod]
        public void UserOwned_UnmarkedOursSpan_BecomesEntryWithVerbatimText()
        {
            ReImportResult result = new ReImportResult
            {
                BaseElements = new List<ImportChunk> { El(IdA, SrcA, TypeHymn, "body-base") },
                NewElements = new List<ImportChunk> { El(IdA, SrcA, TypeHymn, "body-base") },
                CurrentText = "user line 1\nuser line 2\nbody-base",
            };

            ReImportDiffReport report = Run(result);
            Assert.HasCount(2, report.Elements);

            ElementDiff owned = report.Elements[1];
            Assert.AreEqual(ChunkClassification.USER_OWNED, owned.Classification);
            Assert.AreEqual(ChunkDecision.Default, owned.Decision);
            Assert.IsNotNull(owned.Chunk);
            Assert.IsFalse(owned.Chunk.Marked);
            Assert.AreEqual(ChunkClassification.USER_OWNED, owned.Chunk.Classification);
            Assert.AreEqual("user line 1\nuser line 2\n", owned.CurrentText);
            Assert.AreEqual("user line 1\nuser line 2\n", owned.Chunk.XenonCode);
            Assert.AreEqual(1, report.UserOwnedCount);
        }

        [TestMethod]
        public void MixedScenario_AllSevenClassificationsAndSummaryCounts()
        {
            ReImportResult result = new ReImportResult
            {
                BaseElements = new List<ImportChunk>
                {
                    El(IdA, SrcA, TypeHymn, "a-base"),
                    El(IdB, SrcB, TypeHymn, "b-base"),
                    El(IdC, SrcC, "LSBElementSermon", "c-base"),
                    El(IdD, SrcD, TypeHymn, "d-base"),
                    El(IdE, SrcE, TypeHymn, "e-base"),
                },
                NewElements = new List<ImportChunk>
                {
                    El(IdA, SrcA, TypeHymn, "a-base"),
                    El(IdB, SrcB, TypeHymn, "b-new"),
                    El(IdC, SrcC, "LSBElementSermon", "c-base"),
                    El(IdD, SrcD, TypeHymn, "d-new"),
                    El(IdF, SrcF, TypeHymn, "f-new"),
                },
                CurrentText = "user line\na-base\nb-base\nc-user\nd-user\ne-base",
            };

            ReImportDiffReport report = Run(result);
            Assert.HasCount(7, report.Elements);

            ChunkClassification[] expected =
            {
                ChunkClassification.UNCHANGED,          // a: B == O == T
                ChunkClassification.GENERATED_UPDATED,  // b: O == B, T differs
                ChunkClassification.USER_EDITED,        // c: O differs, T == B
                ChunkClassification.CONFLICT,           // d: all three differ
                ChunkClassification.ADDED,              // f: theirs only
                ChunkClassification.REMOVED,            // e: base only
                ChunkClassification.USER_OWNED,         // unmarked OURS span
            };

            for (int i = 0; i < expected.Length; i++)
            {
                Assert.AreEqual(expected[i], report.Elements[i].Classification, "entry " + i);
            }

            Assert.AreEqual(1, report.UnchangedCount);
            Assert.AreEqual(1, report.GeneratedUpdatedCount);
            Assert.AreEqual(1, report.UserEditedCount);
            Assert.AreEqual(1, report.ConflictCount);
            Assert.AreEqual(1, report.AddedCount);
            Assert.AreEqual(1, report.RemovedCount);
            Assert.AreEqual(1, report.UserOwnedCount);
        }

        // --- malformed chunks are never auto-merged (plan §6.1/§7 R2) -----------------

        [TestMethod]
        public void MalformedTheirs_AdoptNewClassification_ForcedKeepCurrent()
        {
            ImportChunk theirs = El(IdA, SrcA, TypeHymn, "body-new");
            theirs.Malformed = true;

            ReImportDiffReport report = Run(One(
                El(IdA, SrcA, TypeHymn, "body-base"),
                theirs,
                "body-base"));

            ElementDiff e = Entry(report);
            Assert.AreEqual(ChunkClassification.GENERATED_UPDATED, e.Classification,
                "the classification is still computed — only the default decision is forced");
            Assert.AreEqual(ChunkDecision.KeepCurrent, e.Decision,
                "a malformed theirs side is never auto-merged (plan §6.1/§7 R2)");
        }

        [TestMethod]
        public void MalformedBase_AdoptNewClassification_ForcedKeepCurrent()
        {
            ImportChunk b = El(IdA, SrcA, TypeHymn, "body-base");
            b.Malformed = true;

            ReImportDiffReport report = Run(One(
                b,
                El(IdA, SrcA, TypeHymn, "body-new"),
                "body-base"));

            ElementDiff e = Entry(report);
            Assert.AreEqual(ChunkClassification.GENERATED_UPDATED, e.Classification);
            Assert.AreEqual(ChunkDecision.KeepCurrent, e.Decision);
        }

        [TestMethod]
        public void MalformedAdded_ForcedKeepCurrent()
        {
            ImportChunk added = El(IdF, SrcF, TypeHymn, "body-new");
            added.Malformed = true;

            ReImportResult result = new ReImportResult
            {
                BaseElements = new List<ImportChunk> { El(IdA, SrcA, TypeHymn, "body-base") },
                NewElements = new List<ImportChunk>
                {
                    El(IdA, SrcA, TypeHymn, "body-base"),
                    added,
                },
                CurrentText = "body-base",
            };

            ReImportDiffReport report = Run(result);

            ElementDiff e = report.Elements[1];
            Assert.AreEqual(ChunkClassification.ADDED, e.Classification);
            Assert.AreEqual(ChunkDecision.KeepCurrent, e.Decision,
                "a malformed added chunk is never auto-merged (plan §6.1/§7 R2)");
        }

        // --- re-anchor status flags + §D8 safety rails (element-tracking-v2.plan.md §D4/§D7/§D8) ---

        /// <summary>One side's text as <paramref name="count"/> distinct lines ("prefix1"…"prefixN").</summary>
        static string DistinctLines(int count, string prefix)
        {
            var sb = new System.Text.StringBuilder();
            for (int i = 1; i <= count; i++)
            {
                if (i > 1)
                {
                    sb.Append('\n');
                }

                sb.Append(prefix).Append(i);
            }

            return sb.ToString();
        }

        [TestMethod]
        public void Relocated_PureMove_Unchanged_CarriesTheBadgeFlag()
        {
            // BASE: a, b, c (SnapshotOf joins the bodies with "\n" → "A1\nA2\nB1\nB2\nC1\nC2").
            // CURRENT: el-a cut and pasted after el-c — its lines map nowhere at their expected
            // positions (the LCS keeps B/C), so the relocation fallback finds it at the bottom
            // (§D3 step 3). D1 is a trailing user line so the moved block keeps its terminator in
            // both files (the relocation window must match the BASE body exactly). T == B for every
            // element → a pure move is UNCHANGED, flagged.
            var baseChunks = new List<ImportChunk>
            {
                El(IdA, SrcA, TypeHymn, "A1\nA2"),
                El(IdB, SrcB, TypeHymn, "B1\nB2"),
                El(IdC, SrcC, TypeHymn, "C1\nC2"),
            };

            ReImportResult result = new ReImportResult
            {
                BaseElements = baseChunks,
                NewElements = baseChunks, // no generator change — T == B for every element
                CurrentText = "B1\nB2\nC1\nC2\nA1\nA2\nD1",
            };

            ReImportDiffReport report = Run(result);

            ElementDiff a = report.Elements.Single(e => e.Chunk.Id == IdA);
            Assert.AreEqual(ChunkClassification.UNCHANGED, a.Classification, "a pure move with T == B is UNCHANGED (§D4)");
            Assert.IsTrue(a.Relocated, "the relocation fallback found the moved block — the badge flag must be set");
            Assert.IsFalse(a.TrackingDegraded);
            Assert.AreEqual(ChunkDecision.Default, a.Decision, "UNCHANGED keeps Default (a keep in the merge)");

            ElementDiff b = report.Elements.Single(e => e.Chunk.Id == IdB);
            Assert.IsFalse(b.Relocated, "the unmoved neighbors carry no badge");
        }

        [TestMethod]
        public void Relocated_RemovedUnit_DefaultDelete_ForcedKeepCurrent_ByRail()
        {
            // el-a is cut and pasted to the bottom of CURRENT (relocated) but dropped from the new
            // run: REMOVED by classification, Delete by default — §D8 never auto-deletes on a
            // relocation guess, so the rail forces KeepCurrent.
            var baseChunks = new List<ImportChunk>
            {
                El(IdA, SrcA, TypeHymn, "A1\nA2"),
                El(IdB, SrcB, TypeHymn, "B1\nB2"),
                El(IdC, SrcC, TypeHymn, "C1\nC2"),
            };

            ReImportResult result = new ReImportResult
            {
                BaseElements = baseChunks,
                NewElements = new List<ImportChunk> { baseChunks[1], baseChunks[2] }, // el-a no longer generated
                CurrentText = "B1\nB2\nC1\nC2\nA1\nA2\nD1", // D1 keeps the moved block's terminator
            };

            ReImportDiffReport report = Run(result);

            ElementDiff a = report.Elements.Single(e => e.Chunk.Id == IdA);
            Assert.AreEqual(ChunkClassification.REMOVED, a.Classification, "no THEIRS match; the user's copy is unedited");
            Assert.IsTrue(a.Relocated);
            Assert.AreEqual(ChunkDecision.KeepCurrent, a.Decision,
                "§D8: a relocated unit is never auto-deleted on the guess — Delete is forced to KeepCurrent");
        }

        [TestMethod]
        public void DegradedMapping_EntriesCarryTheFlag_AdoptForcedToKeep()
        {
            // 2001 base lines × 2001 current lines > MaxDpCells (4M) → the line-LCS degrades to
            // positional alignment (§D8): every unit is tracking-degraded, and a would-be adopt-new
            // default is forced to KeepCurrent. The entry carries the flag for the UI badge/banner.
            // CURRENT already equals NEW (the user edited to the new output) → GENERATED_UPDATED.
            ImportChunk b = El(IdA, SrcA, TypeHymn, DistinctLines(2001, "base-"));
            string newText = DistinctLines(2001, "new-");
            ImportChunk t = El(IdA, SrcA, TypeHymn, newText);

            ReImportDiffReport report = Run(One(b, t, newText));

            ElementDiff e = Entry(report);
            Assert.AreEqual(ChunkClassification.GENERATED_UPDATED, e.Classification,
                "the classification is still computed — only the default decision is forced");
            Assert.IsTrue(e.TrackingDegraded, "every unit of a capped mapping is flagged tracking-degraded (§D8)");
            Assert.IsFalse(e.Relocated);
            Assert.AreEqual(ChunkDecision.KeepCurrent, e.Decision,
                "§D8: degraded units are never auto-adopted — AdoptNew is forced to KeepCurrent");
        }

        // --- options delta vs. the persisted snapshot (plan §D4.2, §10.3) -------------

        [TestMethod]
        public void OptionsDelta_SettingChanged_OneRow_NoSentinel()
        {
            SnapshotOptions snapshot = new SnapshotOptions { Sha256 = "hash-a" };
            snapshot.Settings["UsePIPHymns"] = true;
            OptionsSnapshot current = new OptionsSnapshot { Sha256 = "hash-b" };
            current.Settings["UsePIPHymns"] = false;

            OptionsDelta delta = ThreeWayChunkDiffer.ComputeOptionsDelta(snapshot, current);

            Assert.HasCount(1, delta.Changes, "a stored-setting row must suppress the hash sentinel");
            OptionChange c = delta.Changes[0];
            Assert.AreEqual("UsePIPHymns", c.Name);
            Assert.IsTrue((bool)c.Previous);
            Assert.AreNotEqual(true, c.Current);
            Assert.IsFalse(c.AffectsElementCount,
                "v1 rule: the persisted delta never marks element-count impact (the §10.3 pre-warn uses the in-memory diff)");
        }

        [TestMethod]
        public void OptionsDelta_HashOnlyDiffers_ExactlyOneSentinelRow()
        {
            // Identical stored settings, different hash → the change is in an option the
            // snapshot does not store individually (theme libs / macros / planned cameras / Filter.*).
            SnapshotOptions snapshot = new SnapshotOptions { Sha256 = "hash-a" };
            snapshot.Settings["UsePIPHymns"] = true;
            OptionsSnapshot current = new OptionsSnapshot { Sha256 = "hash-b" };
            current.Settings["UsePIPHymns"] = true;

            OptionsDelta delta = ThreeWayChunkDiffer.ComputeOptionsDelta(snapshot, current);

            Assert.HasCount(1, delta.Changes);
            OptionChange c = delta.Changes[0];
            Assert.AreEqual(ThreeWayChunkDiffer.OptionsHashChangeName, c.Name);
            Assert.AreEqual("hash-a", c.Previous);
            Assert.AreEqual("hash-b", c.Current);
            Assert.IsFalse(c.AffectsElementCount);
        }

        [TestMethod]
        public void OptionsDelta_NothingChanged_Empty()
        {
            SnapshotOptions snapshot = new SnapshotOptions { Sha256 = "hash-a" };
            snapshot.Settings["UsePIPHymns"] = true;
            OptionsSnapshot current = new OptionsSnapshot { Sha256 = "hash-a" };
            current.Settings["UsePIPHymns"] = true;
            Assert.IsFalse(ThreeWayChunkDiffer.ComputeOptionsDelta(snapshot, current).HasChanges);

            // Nulls and missing hashes degrade to "no known change" (unknown, not changed).
            Assert.IsFalse(ThreeWayChunkDiffer.ComputeOptionsDelta(null, null).HasChanges);
        }

        [TestMethod]
        public void OptionsDelta_SettingAppeared_RowWithNullPrevious()
        {
            // The key must exist on the current LSBImportOptions — the v2 stale-key rule (§D6)
            // ignores snapshot keys the live type no longer carries.
            SnapshotOptions snapshot = new SnapshotOptions { Sha256 = "hash-a" };
            OptionsSnapshot current = new OptionsSnapshot { Sha256 = "hash-b" };
            current.Settings["UsePIPHymns"] = true;

            OptionsDelta delta = ThreeWayChunkDiffer.ComputeOptionsDelta(snapshot, current);

            Assert.HasCount(1, delta.Changes, "a setting row must suppress the hash sentinel");
            Assert.AreEqual("UsePIPHymns", delta.Changes[0].Name);
            Assert.IsNull(delta.Changes[0].Previous);
            Assert.IsTrue((bool)delta.Changes[0].Current);
        }

        [TestMethod]
        public void OptionsDelta_SettingDisappeared_RowWithNullCurrent()
        {
            // The key must exist on the current LSBImportOptions — the v2 stale-key rule (§D6)
            // ignores snapshot keys the live type no longer carries.
            SnapshotOptions snapshot = new SnapshotOptions { Sha256 = "hash-a" };
            snapshot.Settings["UsePIPHymns"] = true;
            OptionsSnapshot current = new OptionsSnapshot { Sha256 = "hash-b" };

            OptionsDelta delta = ThreeWayChunkDiffer.ComputeOptionsDelta(snapshot, current);

            Assert.HasCount(1, delta.Changes);
            Assert.AreEqual("UsePIPHymns", delta.Changes[0].Name);
            Assert.IsTrue((bool)delta.Changes[0].Previous);
            Assert.IsNull(delta.Changes[0].Current);
        }

        // --- G4 "why did this change?" (plan §D5) ------------------------------------

        [TestMethod]
        public void Reason_BothPreviewsPresentAndDifferent_SourceChanged()
        {
            ImportSnapshot snapshot = SnapshotOf(new List<ImportChunk> { El(IdA, SrcA, TypeHymn, "body-base") });
            TrackedUnit u = snapshot.TrackedUnits[0];
            u.Fingerprint = SrcA;
            u.SourceHtml = new SnapshotElementSourceHtml { PreviewHtml = "<p>old preview</p>" };

            ImportChunk theirs = El(IdA, SrcA, TypeHymn, "body-new");
            theirs.SourceHtmlPreview = "<p>new preview</p>";

            ElementDiff e = Entry(Run(
                One(
                    El(IdA, SrcA, TypeHymn, "body-base"),
                    theirs,
                    "body-base"),
                snapshot));

            Assert.AreEqual(ThreeWayChunkDiffer.ReasonSourceChanged, e.ChangeReason);
        }

        [TestMethod]
        public void Reason_BothPreviewsPresentAndEqual_NoSourceChange()
        {
            ImportSnapshot snapshot = SnapshotOf(new List<ImportChunk> { El(IdA, SrcA, TypeHymn, "body-base") });
            TrackedUnit u = snapshot.TrackedUnits[0];
            u.Fingerprint = SrcA;
            u.SourceHtml = new SnapshotElementSourceHtml { PreviewHtml = "<p>same preview</p>" };

            ImportChunk theirs = El(IdA, SrcA, TypeHymn, "body-new");
            theirs.SourceHtmlPreview = "<p>same preview</p>";

            ElementDiff e = Entry(Run(
                One(
                    El(IdA, SrcA, TypeHymn, "body-base"),
                    theirs,
                    "body-base"),
                snapshot));

            Assert.AreEqual(ThreeWayChunkDiffer.ReasonNoSourceChange, e.ChangeReason);
        }

        [TestMethod]
        [DataRow(false)]
        [DataRow(true)]
        public void Reason_NewPreviewMissing_FallsBackToOptionsHeuristic(bool optionsChanged)
        {
            // A missing new-side preview must not read as "source changed" — the options delta decides.
            ImportSnapshot snapshot = SnapshotOf(new List<ImportChunk> { El(IdA, SrcA, TypeHymn, "body-base") });
            TrackedUnit u = snapshot.TrackedUnits[0];
            u.Fingerprint = SrcA;
            u.SourceHtml = new SnapshotElementSourceHtml { PreviewHtml = "<p>old preview</p>" };
            if (optionsChanged)
            {
                snapshot.Options.Sha256 = "hash-a";
            }

            ReImportResult result = One(
                El(IdA, SrcA, TypeHymn, "body-base"),
                El(IdA, SrcA, TypeHymn, "body-new"), // SourceHtmlPreview stays ""
                "body-base");
            if (optionsChanged)
            {
                result.OptionsSnapshot = new OptionsSnapshot { Sha256 = "hash-b" };
            }

            ElementDiff e = Entry(Run(result, snapshot));

            Assert.AreEqual(
                optionsChanged ? ThreeWayChunkDiffer.ReasonNoSourceChange : ThreeWayChunkDiffer.ReasonSourceChanged,
                e.ChangeReason);
        }

        [TestMethod]
        [DataRow(false)]
        [DataRow(true)]
        public void Reason_AddedChunk_WithOptionsChange_NoSourceChange(bool optionsChanged)
        {
            ReImportResult result = new ReImportResult
            {
                BaseElements = new List<ImportChunk> { El(IdA, SrcA, TypeHymn, "body-base") },
                NewElements = new List<ImportChunk>
                {
                    El(IdA, SrcA, TypeHymn, "body-base"),
                    El(IdF, SrcF, TypeHymn, "body-new"),
                },
                CurrentText = "body-base",
            };

            ImportSnapshot snapshot = SnapshotOf(result.BaseElements);
            if (optionsChanged)
            {
                snapshot.Options.Sha256 = "hash-a";
                result.OptionsSnapshot = new OptionsSnapshot { Sha256 = "hash-b" };
            }

            ElementDiff added = Run(result, snapshot).Elements[1];

            Assert.AreEqual(
                optionsChanged ? ThreeWayChunkDiffer.ReasonNoSourceChange : ThreeWayChunkDiffer.ReasonSourceChanged,
                added.ChangeReason);
        }

        [TestMethod]
        public void Reason_SystemRegion_AlwaysNoSourceChange()
        {
            ReImportResult result = new ReImportResult
            {
                BaseElements = new List<ImportChunk> { Sys("sys:header", "hdr-base") },
                NewElements = new List<ImportChunk> { Sys("sys:header", "hdr-new") },
                CurrentText = "hdr-base",
            };

            ReImportDiffReport report = Run(result);
            ElementDiff e = Entry(report);
            Assert.AreEqual(ChunkClassification.GENERATED_UPDATED, e.Classification);
            Assert.AreEqual(ThreeWayChunkDiffer.ReasonNoSourceChange, e.ChangeReason,
                "system regions are generator-driven boilerplate, not source-driven content");
        }

        // --- report shape --------------------------------------------------------------

        [TestMethod]
        public void Report_EntriesFollowTheirsOrder_ThenRemoved_ThenUserOwned()
        {
            // Bodies are deliberately dissimilar (< 0.7 bigram Dice) so IdF/IdE do NOT fuzzy-match
            // IdA (ChunkAligner §D2 step 2) — only the shared SrcA fingerprint pairs IdA↔IdA.
            ReImportResult result = new ReImportResult
            {
                BaseElements = new List<ImportChunk>
                {
                    El(IdA, SrcA, TypeHymn, "hymn alpha one"),
                    El(IdE, SrcE, TypeHymn, "reading epsilon two"),
                },
                NewElements = new List<ImportChunk>
                {
                    El(IdF, SrcF, TypeHymn, "poem zeta three"),
                    El(IdA, SrcA, TypeHymn, "hymn alpha one"),
                },
                CurrentText = "user line\nhymn alpha one\nreading epsilon two",
            };

            ReImportDiffReport report = Run(result);
            Assert.HasCount(4, report.Elements);

            Assert.AreEqual(ChunkClassification.ADDED, report.Elements[0].Classification,
                "THEIRS document order: the added chunk comes first");
            Assert.AreEqual(ChunkClassification.UNCHANGED, report.Elements[1].Classification);
            Assert.AreEqual(ChunkClassification.REMOVED, report.Elements[2].Classification,
                "REMOVED entries follow the marked entries, in BASE order");
            Assert.AreEqual(ChunkClassification.USER_OWNED, report.Elements[3].Classification,
                "USER_OWNED entries come last, in OURS document order");
        }

        [TestMethod]
        public void Report_SourceHtmlChanged_OnlyWhenBothShasPresentAndDifferent()
        {
            ImportSnapshot snapshot = new ImportSnapshot();
            snapshot.SourceHtml.Sha256 = "sha-one";

            ReImportResult result = new ReImportResult { SourceHtmlSha256 = "sha-two" };
            Assert.IsTrue(ThreeWayChunkDiffer.Diff(result, snapshot).SourceHtmlChanged);

            result.SourceHtmlSha256 = "sha-one";
            Assert.IsFalse(ThreeWayChunkDiffer.Diff(result, snapshot).SourceHtmlChanged, "identical hashes are not a change");

            snapshot.SourceHtml.Sha256 = "";
            result.SourceHtmlSha256 = "sha-two";
            Assert.IsFalse(ThreeWayChunkDiffer.Diff(result, snapshot).SourceHtmlChanged,
                "a missing snapshot hash is 'unknown', not 'changed'");

            snapshot.SourceHtml.Sha256 = "sha-one";
            result.SourceHtmlSha256 = "";
            Assert.IsFalse(ThreeWayChunkDiffer.Diff(result, snapshot).SourceHtmlChanged,
                "a missing new-run hash is 'unknown', not 'changed'");
        }

        [TestMethod]
        public void Diff_NullInputs_DegradesToEmptyReport()
        {
            ReImportDiffReport report = ThreeWayChunkDiffer.Diff(null, null);

            Assert.IsNotNull(report);
            Assert.HasCount(0, report.Elements);
            Assert.AreEqual(0, report.UnchangedCount + report.GeneratedUpdatedCount + report.UserEditedCount
                + report.ConflictCount + report.AddedCount + report.RemovedCount + report.UserOwnedCount);
            Assert.IsFalse(report.SourceHtmlChanged);
            Assert.IsLessThanOrEqualTo(0, report.OptionsChangedCount);
        }

        // --- three-way rows / hunks wiring (reimport-diff-engine-spec §3.5, §4.9) --------

        [TestMethod]
        public void ThreeWay_GeneratedUpdated_ProducesModifiedNewRowsAndHunks()
        {
            ReImportDiffReport report = Run(One(
                El(IdA, SrcA, TypeHymn, "line1\nline2"),
                El(IdA, SrcA, TypeHymn, "line1\nline2-new"),
                "line1\nline2"));

            ElementDiff e = Entry(report);
            Assert.AreEqual(ChunkClassification.GENERATED_UPDATED, e.Classification);

            Assert.HasCount(2, e.ThreeWayLines);
            Assert.AreEqual(ThreeWayStatus.Equal, e.ThreeWayLines[0].Status);
            Assert.AreEqual(ThreeWayStatus.ModifiedNew, e.ThreeWayLines[1].Status);

            // One changed row → one hunk covering exactly that row (no padding in the span).
            Assert.HasCount(1, e.ThreeWayHunks);
            Assert.AreEqual(1, e.ThreeWayHunks[0].FirstRow);
            Assert.AreEqual(1, e.ThreeWayHunks[0].LastRow);
            Assert.IsFalse(e.ThreeWayHunks[0].HasConflict);
        }

        [TestMethod]
        public void ThreeWay_UserEdited_ProducesModifiedCurrentRows()
        {
            ReImportDiffReport report = Run(One(
                El(IdA, SrcA, TypeHymn, "line1\nline2"),
                El(IdA, SrcA, TypeHymn, "line1\nline2"),
                "line1\nline2 (user)"));

            ElementDiff e = Entry(report);
            Assert.AreEqual(ChunkClassification.USER_EDITED, e.Classification);

            Assert.HasCount(2, e.ThreeWayLines);
            Assert.AreEqual(ThreeWayStatus.Equal, e.ThreeWayLines[0].Status);
            Assert.AreEqual(ThreeWayStatus.ModifiedCurrent, e.ThreeWayLines[1].Status);
            Assert.HasCount(1, e.ThreeWayHunks);
            Assert.IsFalse(e.ThreeWayHunks[0].HasConflict);
        }

        [TestMethod]
        public void ThreeWay_Conflict_ProducesAtLeastOneConflictRow()
        {
            ReImportDiffReport report = Run(One(
                El(IdA, SrcA, TypeHymn, "line1\nline2"),
                El(IdA, SrcA, TypeHymn, "line1\nline2 (new)"),
                "line1\nline2 (user)"));

            ElementDiff e = Entry(report);
            Assert.AreEqual(ChunkClassification.CONFLICT, e.Classification);

            Assert.IsTrue(e.ThreeWayLines.Any(r => r.Status == ThreeWayStatus.Conflict),
                "a CONFLICT element must carry at least one Conflict row");
            Assert.HasCount(1, e.ThreeWayHunks);
            Assert.IsTrue(e.ThreeWayHunks[0].HasConflict);
        }

        [TestMethod]
        public void ThreeWay_Added_AllRowsAddedNew()
        {
            ReImportResult result = new ReImportResult
            {
                BaseElements = new List<ImportChunk> { El(IdA, SrcA, TypeHymn, "body-base") },
                NewElements = new List<ImportChunk>
                {
                    El(IdA, SrcA, TypeHymn, "body-base"),
                    El(IdF, SrcF, TypeHymn, "added line 1\nadded line 2"),
                },
                CurrentText = "body-base",
            };

            ElementDiff added = Run(result).Elements[1];
            Assert.AreEqual(ChunkClassification.ADDED, added.Classification);

            Assert.HasCount(2, added.ThreeWayLines);
            foreach (ThreeWayLineRow row in added.ThreeWayLines)
            {
                Assert.IsNull(row.Base);
                Assert.IsNull(row.Current);
                Assert.IsNotNull(row.New);
                Assert.AreEqual(ThreeWayStatus.AddedNew, row.Status);
            }

            // Both rows changed → one hunk spanning both.
            Assert.HasCount(1, added.ThreeWayHunks);
            Assert.AreEqual(0, added.ThreeWayHunks[0].FirstRow);
            Assert.AreEqual(1, added.ThreeWayHunks[0].LastRow);
            Assert.IsFalse(added.ThreeWayHunks[0].HasConflict);
        }

        [TestMethod]
        public void ThreeWay_RemovedUnedited_AllRowsRemovedNew()
        {
            ReImportResult result = new ReImportResult
            {
                BaseElements = new List<ImportChunk>
                {
                    El(IdA, SrcA, TypeHymn, "body-a"),
                    El(IdE, SrcE, TypeHymn, "rem line 1\nrem line 2"),
                },
                NewElements = new List<ImportChunk> { El(IdA, SrcA, TypeHymn, "body-a") },
                CurrentText = "body-a\nrem line 1\nrem line 2",
            };

            ElementDiff removed = Run(result).Elements[1];
            Assert.AreEqual(ChunkClassification.REMOVED, removed.Classification);

            Assert.HasCount(2, removed.ThreeWayLines);
            foreach (ThreeWayLineRow row in removed.ThreeWayLines)
            {
                Assert.IsNotNull(row.Base);
                Assert.IsNotNull(row.Current);
                Assert.IsNull(row.New);
                Assert.AreEqual(ThreeWayStatus.RemovedNew, row.Status);
            }

            Assert.HasCount(1, removed.ThreeWayHunks);
            Assert.AreEqual(0, removed.ThreeWayHunks[0].FirstRow);
            Assert.AreEqual(1, removed.ThreeWayHunks[0].LastRow);
            Assert.IsFalse(removed.ThreeWayHunks[0].HasConflict);
        }

        [TestMethod]
        public void ThreeWay_RemovedUserEdited_ProducesConflictRows()
        {
            ReImportResult result = new ReImportResult
            {
                BaseElements = new List<ImportChunk>
                {
                    El(IdA, SrcA, TypeHymn, "body-a"),
                    El(IdE, SrcE, TypeHymn, "rem base line"),
                },
                NewElements = new List<ImportChunk> { El(IdA, SrcA, TypeHymn, "body-a") },
                CurrentText = "body-a\nrem user line",
            };

            ElementDiff conflict = Run(result).Elements[1];
            Assert.AreEqual(ChunkClassification.CONFLICT, conflict.Classification,
                "R2-6: a user-edited removed element is a CONFLICT");

            Assert.HasCount(1, conflict.ThreeWayLines);
            Assert.AreEqual(ThreeWayStatus.Conflict, conflict.ThreeWayLines[0].Status);
            Assert.HasCount(1, conflict.ThreeWayHunks);
            Assert.IsTrue(conflict.ThreeWayHunks[0].HasConflict);
        }

        [TestMethod]
        public void ThreeWay_UserOwned_AllRowsAddedCurrent()
        {
            ReImportResult result = new ReImportResult
            {
                BaseElements = new List<ImportChunk> { El(IdA, SrcA, TypeHymn, "body-base") },
                NewElements = new List<ImportChunk> { El(IdA, SrcA, TypeHymn, "body-base") },
                CurrentText = "user line 1\nuser line 2\nbody-base",
            };

            ElementDiff owned = Run(result).Elements[1];
            Assert.AreEqual(ChunkClassification.USER_OWNED, owned.Classification);

            Assert.HasCount(2, owned.ThreeWayLines);
            foreach (ThreeWayLineRow row in owned.ThreeWayLines)
            {
                Assert.IsNull(row.Base);
                Assert.IsNotNull(row.Current);
                Assert.IsNull(row.New);
                Assert.AreEqual(ThreeWayStatus.AddedCurrent, row.Status);
            }

            Assert.HasCount(1, owned.ThreeWayHunks);
            Assert.IsFalse(owned.ThreeWayHunks[0].HasConflict);
        }

        [TestMethod]
        public void ThreeWay_Unchanged_AllRowsEqual_NoHunks()
        {
            ReImportDiffReport report = Run(One(
                El(IdA, SrcA, TypeHymn, "line1\nline2"),
                El(IdA, SrcA, TypeHymn, "line1\nline2"),
                "line1\nline2"));

            ElementDiff e = Entry(report);
            Assert.AreEqual(ChunkClassification.UNCHANGED, e.Classification);

            Assert.HasCount(2, e.ThreeWayLines);
            foreach (ThreeWayLineRow row in e.ThreeWayLines)
            {
                Assert.AreEqual(ThreeWayStatus.Equal, row.Status);
            }

            Assert.HasCount(0, e.ThreeWayHunks, "no changed rows → no hunks");
        }

        // --- aux-file file pass (reimport-multifile.plan.md D2/D3) -------------------------

        const string AuxName = "LSBImport-Panels.xenon";
        const string MainFile = "main.xenon";

        /// <summary>A result with CURRENT-side and/or NEW-side whole-file aux texts (no element chunks).</summary>
        static ReImportResult AuxRun(Dictionary<string, string> curAux, Dictionary<string, string> newAux)
        {
            var r = new ReImportResult();
            if (curAux != null)
            {
                foreach (var kv in curAux)
                {
                    r.CurrentAuxFiles[kv.Key] = kv.Value;
                }
            }

            if (newAux != null)
            {
                foreach (var kv in newAux)
                {
                    r.NewAuxFiles[kv.Key] = kv.Value;
                }
            }

            return r;
        }

        /// <summary>A snapshot with the target file name and optional BASE-side aux texts (D4).</summary>
        static ImportSnapshot AuxSnap(string targetFile, Dictionary<string, string> baseAux)
        {
            var s = new ImportSnapshot { TargetFile = targetFile };
            if (baseAux != null)
            {
                foreach (var kv in baseAux)
                {
                    s.AuxFileContents[kv.Key] = kv.Value;
                }
            }

            return s;
        }

        static ElementDiff AuxEntry(ReImportDiffReport report, string name)
        {
            ElementDiff e = report.Elements.FirstOrDefault(x => x.Chunk != null && x.Chunk.Id == "aux:" + name);
            Assert.IsNotNull(e, "expected an aux entry for " + name);
            return e;
        }

        static int AuxEntryCount(ReImportDiffReport report)
        {
            return report.Elements.Count(x => x.Chunk != null && (x.Chunk.Id ?? "").StartsWith("aux:", StringComparison.Ordinal));
        }

        // --- D3 matrix over whole-file texts ----------------------------------------------

        [TestMethod]
        public void Aux_Unchanged_WhenAllThreeSidesIdentical()
        {
            ReImportDiffReport report = Run(
                AuxRun(new Dictionary<string, string> { [AuxName] = "p1\np2" }, new Dictionary<string, string> { [AuxName] = "p1\np2" }),
                AuxSnap(MainFile, new Dictionary<string, string> { [AuxName] = "p1\np2" }));

            ElementDiff e = AuxEntry(report, AuxName);
            Assert.AreEqual(ChunkClassification.UNCHANGED, e.Classification);
            Assert.AreEqual(ChunkDecision.Default, e.Decision);
            Assert.AreEqual("", e.ChangeReason);
            Assert.AreEqual(AuxName, e.FileName);
            Assert.AreEqual("aux:" + AuxName, e.Chunk.Id);
            Assert.AreEqual("auxfile", e.Chunk.Type);
            Assert.IsFalse(e.Chunk.Marked, "a whole-file entry is not a tracked unit");
            Assert.AreEqual("p1\np2", e.BaseText);
            Assert.AreEqual("p1\np2", e.CurrentText);
            Assert.AreEqual("p1\np2", e.NewText);
            // Folded into the summary totals (D5).
            Assert.AreEqual(1, report.UnchangedCount);
        }

        [TestMethod]
        public void Aux_GeneratedUpdated_WhenBaseEqualsCurrentAndNewDiffers()
        {
            // O == B != T: online panel drift / option change → adopt NEW by default.
            ReImportDiffReport report = Run(
                AuxRun(new Dictionary<string, string> { [AuxName] = "p1\np2" }, new Dictionary<string, string> { [AuxName] = "p1\np3" }),
                AuxSnap(MainFile, new Dictionary<string, string> { [AuxName] = "p1\np2" }));

            ElementDiff e = AuxEntry(report, AuxName);
            Assert.AreEqual(ChunkClassification.GENERATED_UPDATED, e.Classification);
            Assert.AreEqual(ChunkDecision.AdoptNew, e.Decision);
            Assert.AreEqual("panel definitions changed between runs", e.ChangeReason);
            Assert.IsTrue(e.Hunks.Count > 0, "GENERATED_UPDATED carries line-level hunks");
            Assert.AreEqual(1, report.GeneratedUpdatedCount);
        }

        [TestMethod]
        public void Aux_UserEdited_TheReportedCase()
        {
            // O != B, T == B: the user edited the panel file, generation unchanged → keep CURRENT.
            ReImportDiffReport report = Run(
                AuxRun(new Dictionary<string, string> { [AuxName] = "p1 (user edit)" }, new Dictionary<string, string> { [AuxName] = "p1" }),
                AuxSnap(MainFile, new Dictionary<string, string> { [AuxName] = "p1" }));

            ElementDiff e = AuxEntry(report, AuxName);
            Assert.AreEqual(ChunkClassification.USER_EDITED, e.Classification);
            Assert.AreEqual(ChunkDecision.KeepCurrent, e.Decision);
            Assert.AreEqual("user edited panel file", e.ChangeReason);
            Assert.HasCount(0, e.Hunks, "hunks are only computed for CONFLICT / GENERATED_UPDATED");
            Assert.AreEqual(1, report.UserEditedCount);
        }

        [TestMethod]
        public void Aux_GeneratedUpdated_WhenUserAlreadyEditedToExactlyTheNewOutput()
        {
            // O == T != B: adopt-new and keep-current are byte-identical → nothing forced on the user.
            ReImportDiffReport report = Run(
                AuxRun(new Dictionary<string, string> { [AuxName] = "p1 (user)" }, new Dictionary<string, string> { [AuxName] = "p1 (user)" }),
                AuxSnap(MainFile, new Dictionary<string, string> { [AuxName] = "p1" }));

            ElementDiff e = AuxEntry(report, AuxName);
            Assert.AreEqual(ChunkClassification.GENERATED_UPDATED, e.Classification);
            Assert.AreEqual(ChunkDecision.AdoptNew, e.Decision);
        }

        [TestMethod]
        public void Aux_Conflict_WhenBothSidesDifferFromBaseAndEachOther()
        {
            // O != B, T != B, O != T: 3-way resolve over whole-file hunks; keep CURRENT by default.
            ReImportDiffReport report = Run(
                AuxRun(new Dictionary<string, string> { [AuxName] = "p1 (user)" }, new Dictionary<string, string> { [AuxName] = "p1 (new)" }),
                AuxSnap(MainFile, new Dictionary<string, string> { [AuxName] = "p1" }));

            ElementDiff e = AuxEntry(report, AuxName);
            Assert.AreEqual(ChunkClassification.CONFLICT, e.Classification);
            Assert.AreEqual(ChunkDecision.KeepCurrent, e.Decision);
            Assert.IsTrue(e.ThreeWayLines.Any(r => r.Status == ThreeWayStatus.Conflict),
                "a CONFLICT aux entry must carry at least one Conflict row");
            Assert.HasCount(1, e.ThreeWayHunks);
            Assert.IsTrue(e.ThreeWayHunks[0].HasConflict);
            // G4 heuristic (no per-file source markup): no options change in this run → source-changed string.
            Assert.AreEqual(ThreeWayChunkDiffer.ReasonSourceChanged, e.ChangeReason);
        }

        [TestMethod]
        public void Aux_Added_WhenOnlyTheNewSideIsPresent()
        {
            // Q4: a new panel file is adopted by default, like element ADDED.
            ReImportDiffReport report = Run(
                AuxRun(null, new Dictionary<string, string> { [AuxName] = "np1\nnp2" }),
                AuxSnap(MainFile, null));

            ElementDiff e = AuxEntry(report, AuxName);
            Assert.AreEqual(ChunkClassification.ADDED, e.Classification);
            Assert.AreEqual(ChunkDecision.AdoptNew, e.Decision);
            Assert.AreEqual("new panel file in this run", e.ChangeReason);
            foreach (ThreeWayLineRow row in e.ThreeWayLines)
            {
                Assert.AreEqual(ThreeWayStatus.AddedNew, row.Status);
            }

            Assert.AreEqual(1, report.AddedCount);
        }

        [TestMethod]
        public void Aux_Removed_DefaultsToDelete()
        {
            // B + O present, no NEW: no longer generated by this run (Q6: delete by default).
            ReImportDiffReport report = Run(
                AuxRun(new Dictionary<string, string> { [AuxName] = "p1\np2" }, null),
                AuxSnap(MainFile, new Dictionary<string, string> { [AuxName] = "p1\np2" }));

            ElementDiff e = AuxEntry(report, AuxName);
            Assert.AreEqual(ChunkClassification.REMOVED, e.Classification);
            Assert.AreEqual(ChunkDecision.Delete, e.Decision);
            Assert.AreEqual("no longer generated by this run", e.ChangeReason);
            foreach (ThreeWayLineRow row in e.ThreeWayLines)
            {
                Assert.AreEqual(ThreeWayStatus.RemovedNew, row.Status);
            }

            Assert.AreEqual(1, report.RemovedCount);
        }

        [TestMethod]
        public void Aux_Removed_OnlineFetchFailedWarning_KeepsByDefault()
        {
            // Q7: the absence is caused by a network blip → keep by default + reason.
            ReImportResult r = AuxRun(new Dictionary<string, string> { [AuxName] = "p1 (user)" }, null);
            r.Warnings.Add(PipelineRunner.WarningOnlinePanelFetchFailed + " — no aux files landed");

            ReImportDiffReport report = Run(r, AuxSnap(MainFile, new Dictionary<string, string> { [AuxName] = "p1" }));

            ElementDiff e = AuxEntry(report, AuxName);
            Assert.AreEqual(ChunkClassification.REMOVED, e.Classification);
            Assert.AreEqual(ChunkDecision.KeepCurrent, e.Decision);
            Assert.AreEqual("online panel fetch failed — kept by default; delete if intentional", e.ChangeReason);
        }

        [TestMethod]
        public void Aux_Removed_UnrelatedWarning_StillDeletesByDefault()
        {
            // Q7 is a prefix match on the fetch-failure warning only.
            ReImportResult r = AuxRun(new Dictionary<string, string> { [AuxName] = "p1" }, null);
            r.Warnings.Add("something else happened");

            ReImportDiffReport report = Run(r, AuxSnap(MainFile, new Dictionary<string, string> { [AuxName] = "p1" }));

            ElementDiff e = AuxEntry(report, AuxName);
            Assert.AreEqual(ChunkClassification.REMOVED, e.Classification);
            Assert.AreEqual(ChunkDecision.Delete, e.Decision);
            Assert.AreEqual("no longer generated by this run", e.ChangeReason);
        }

        [TestMethod]
        public void Aux_UserOwned_WhenOnlyTheCurrentSideIsPresent()
        {
            // A hand-added aux file the import never generated → never touched.
            ReImportDiffReport report = Run(
                AuxRun(new Dictionary<string, string> { [AuxName] = "hand added" }, null),
                AuxSnap(MainFile, null));

            ElementDiff e = AuxEntry(report, AuxName);
            Assert.AreEqual(ChunkClassification.USER_OWNED, e.Classification);
            Assert.AreEqual(ChunkDecision.Default, e.Decision);
            Assert.AreEqual("", e.ChangeReason);
            foreach (ThreeWayLineRow row in e.ThreeWayLines)
            {
                Assert.AreEqual(ThreeWayStatus.AddedCurrent, row.Status);
            }

            Assert.AreEqual(1, report.UserOwnedCount);
        }

        // --- Q2 no-BASE degradation --------------------------------------------------------

        [TestMethod]
        public void Aux_NoBaseRecorded_DegradesToUserEditedKeepDefault()
        {
            // Old snapshot (no aux BASE) with the file in CURRENT+NEW → keep-current + note, even when O == T.
            ReImportDiffReport report = Run(
                AuxRun(new Dictionary<string, string> { [AuxName] = "p1\np2" }, new Dictionary<string, string> { [AuxName] = "p1\np2" }),
                AuxSnap(MainFile, null));

            ElementDiff e = AuxEntry(report, AuxName);
            Assert.AreEqual(ChunkClassification.USER_EDITED, e.Classification);
            Assert.AreEqual(ChunkDecision.KeepCurrent, e.Decision);
            Assert.AreEqual("no base recorded for this file — showing new vs current only", e.ChangeReason);
        }

        [TestMethod]
        public void Aux_NoBaseRecorded_DegradesToUserEdited_WhenSidesDiffer()
        {
            // No BASE, O != T → still keep-current + note: never adopt NEW over user text without a decision.
            ReImportDiffReport report = Run(
                AuxRun(new Dictionary<string, string> { [AuxName] = "p1 (user)" }, new Dictionary<string, string> { [AuxName] = "p1 (new)" }),
                AuxSnap(MainFile, null));

            ElementDiff e = AuxEntry(report, AuxName);
            Assert.AreEqual(ChunkClassification.USER_EDITED, e.Classification);
            Assert.AreEqual(ChunkDecision.KeepCurrent, e.Decision);
            Assert.AreEqual("no base recorded for this file — showing new vs current only", e.ChangeReason);
        }

        // --- user-deleted files (no CURRENT side) ------------------------------------------

        [TestMethod]
        public void Aux_UserDeleted_NotRegenerated_KeepsTheDeletion()
        {
            // B present, no CURRENT, T == B: the user deleted a generated file; generation unchanged → keep the deletion.
            ReImportDiffReport report = Run(
                AuxRun(null, new Dictionary<string, string> { [AuxName] = "p1" }),
                AuxSnap(MainFile, new Dictionary<string, string> { [AuxName] = "p1" }));

            ElementDiff e = AuxEntry(report, AuxName);
            Assert.AreEqual(ChunkClassification.USER_EDITED, e.Classification);
            Assert.AreEqual(ChunkDecision.KeepCurrent, e.Decision);
        }

        [TestMethod]
        public void Aux_UserDeleted_RegeneratedDifferently_IsAConflict()
        {
            // B present, no CURRENT, T != B: generator update vs. user deletion → CONFLICT keep-default.
            ReImportDiffReport report = Run(
                AuxRun(null, new Dictionary<string, string> { [AuxName] = "p1 (new)" }),
                AuxSnap(MainFile, new Dictionary<string, string> { [AuxName] = "p1" }));

            ElementDiff e = AuxEntry(report, AuxName);
            Assert.AreEqual(ChunkClassification.CONFLICT, e.Classification);
            Assert.AreEqual(ChunkDecision.KeepCurrent, e.Decision);
        }

        [TestMethod]
        public void Aux_BaseOnly_NoLongerGeneratedAndAlreadyDeleted()
        {
            // B present, no CURRENT and no NEW: REMOVED delete-by-default — a no-op since the file is already gone.
            ReImportDiffReport report = Run(
                AuxRun(null, null),
                AuxSnap(MainFile, new Dictionary<string, string> { [AuxName] = "p1" }));

            ElementDiff e = AuxEntry(report, AuxName);
            Assert.AreEqual(ChunkClassification.REMOVED, e.Classification);
            Assert.AreEqual(ChunkDecision.Delete, e.Decision);
        }

        // --- FileName grouping + single-file regression gate ---------------------------------

        [TestMethod]
        public void MainEntries_CarryTheTargetFileName()
        {
            // D5: main-file entries carry the snapshot's target file name so the UI can group.
            ReImportDiffReport report = Run(
                One(El(IdA, SrcA, TypeHymn, "body"), El(IdA, SrcA, TypeHymn, "body"), "body"),
                SnapshotOf(new List<ImportChunk> { El(IdA, SrcA, TypeHymn, "body") }, MainFile));

            Assert.AreEqual(MainFile, report.Elements[0].FileName);
        }

        [TestMethod]
        public void FileName_Empty_WhenNoSnapshot()
        {
            ReImportDiffReport report = ThreeWayChunkDiffer.Diff(
                One(El(IdA, SrcA, TypeHymn, "body"), El(IdA, SrcA, TypeHymn, "body"), "body"),
                null);

            Assert.AreEqual("", report.Elements[0].FileName);
        }

        [TestMethod]
        public void NoAuxFiles_NoAuxEntries_SingleFileShapeUnchanged()
        {
            // Regression gate: no aux files anywhere → zero "aux:" entries, element pass untouched.
            ReImportDiffReport report = Run(
                One(El(IdA, SrcA, TypeHymn, "line1\nline2"), El(IdA, SrcA, TypeHymn, "line1\nline2-new"), "line1\nline2"),
                SnapshotOf(new List<ImportChunk> { El(IdA, SrcA, TypeHymn, "line1\nline2") }, MainFile));

            Assert.AreEqual(0, AuxEntryCount(report));
            ElementDiff e = report.Elements[0];
            Assert.AreEqual(ChunkClassification.GENERATED_UPDATED, e.Classification);
            Assert.AreEqual(MainFile, e.FileName);
        }

        [TestMethod]
        public void MultipleAuxFiles_AppendedAfterElementEntries_InNameOrder()
        {
            // Two aux files + one element: the aux entries come after the element entry, name-sorted.
            var r = new ReImportResult
            {
                BaseElements = new List<ImportChunk> { El(IdA, SrcA, TypeHymn, "body") },
                NewElements = new List<ImportChunk> { El(IdA, SrcA, TypeHymn, "body") },
                CurrentText = "body",
            };

            r.CurrentAuxFiles["b-panels.xenon"] = "bb";
            r.CurrentAuxFiles["a-panels.xenon"] = "aa (user)";
            r.NewAuxFiles["a-panels.xenon"] = "aa (new)"; // CURRENT+NEW, no BASE → Q2 degradation

            ReImportDiffReport report = Run(r, SnapshotOf(r.BaseElements, MainFile));

            Assert.HasCount(3, report.Elements);
            Assert.IsFalse((report.Elements[0].Chunk.Id ?? "").StartsWith("aux:", StringComparison.Ordinal),
                "element entries come first");
            Assert.AreEqual("aux:a-panels.xenon", report.Elements[1].Chunk.Id);
            Assert.AreEqual("aux:b-panels.xenon", report.Elements[2].Chunk.Id);
            // No BASE recorded: a-panels is in CURRENT+NEW → Q2 degradation; b-panels is CURRENT-only → USER_OWNED.
            Assert.AreEqual(ChunkClassification.USER_EDITED, report.Elements[1].Classification);
            Assert.AreEqual(ChunkClassification.USER_OWNED, report.Elements[2].Classification);
        }

        [TestMethod]
        public void Aux_OnlyDeltaIsEditedPanelFile_OneUserEditedAuxEntryAndZeroElementChanges()
        {
            // Phase B acceptance: the main text is unchanged between runs and the only delta is an
            // edited panel file → exactly one USER_EDITED aux entry, zero element changes.
            var r = new ReImportResult
            {
                BaseElements = new List<ImportChunk> { El(IdA, SrcA, TypeHymn, "line1\nline2") },
                NewElements = new List<ImportChunk> { El(IdA, SrcA, TypeHymn, "line1\nline2") },
                CurrentText = "line1\nline2",
            };

            r.CurrentAuxFiles[AuxName] = "panel line 1 (user edit)";
            r.NewAuxFiles[AuxName] = "panel line 1"; // regenerated identically to BASE

            ImportSnapshot snap = SnapshotOf(r.BaseElements, MainFile);
            snap.AuxFileContents[AuxName] = "panel line 1";
            ReImportDiffReport report = Run(r, snap);

            Assert.AreEqual(1, AuxEntryCount(report));
            ElementDiff aux = AuxEntry(report, AuxName);
            Assert.AreEqual(ChunkClassification.USER_EDITED, aux.Classification);
            Assert.AreEqual(ChunkDecision.KeepCurrent, aux.Decision);
            Assert.AreEqual("user edited panel file", aux.ChangeReason);

            var elementEntries = report.Elements.Where(x => x.Chunk != null && !(x.Chunk.Id ?? "").StartsWith("aux:", StringComparison.Ordinal)).ToList();
            Assert.HasCount(1, elementEntries);
            Assert.AreEqual(ChunkClassification.UNCHANGED, elementEntries[0].Classification);
        }
    }
}
