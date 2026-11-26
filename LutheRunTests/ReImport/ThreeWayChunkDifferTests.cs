using System.Collections.Generic;
using System.Linq;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using LutheRun.ReImport;

namespace LutheRunTests.ReImport
{
    /// <summary>
    /// W3.2 — <see cref="ThreeWayChunkDiffer"/>: the seven-way (BASE, OURS, THEIRS) classification
    /// of plan §D5, the default decisions, the malformed-chunk KeepCurrent forcing (plan §6.1/§7 R2),
    /// the options-delta sentinel row, the G4 "why did this change?" reasons, the source-HTML
    /// identity summary, and the report entry order.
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

        /// <summary>A well-formed OURS (current-project) text: start marker + body + end marker (plan §6.1 grammar).</summary>
        static string OursText(string id, string body)
        {
            return "/// @lsb-import v1 id=\"" + id + "\" type=\"LSBElementHymn\" src=\"a1b2c3d4e5f60718\"\n"
                 + body + "\n"
                 + "/// @lsb-import /v1 id=\"" + id + "\"";
        }

        static ReImportDiffReport Run(ReImportResult result, ImportSnapshot snapshot = null)
        {
            return ThreeWayChunkDiffer.Diff(result, snapshot ?? new ImportSnapshot());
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
                OursText(IdA, "body-base")));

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
                OursText(IdA, "line1\nline2")));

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
                OursText(IdA, "line1\nline2 (user edit)")));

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
                OursText(IdA, "line1\nline2 (user)")));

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
                OursText(IdA, "body-new")));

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
                CurrentText = OursText(IdA, "body-base"),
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
                CurrentText = OursText(IdA, "body-a") + "\n" + OursText(IdE, "body-e"),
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
                CurrentText = OursText(IdA, "body-a") + "\n" + OursText(IdE, "body-e (user edit)"),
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
                CurrentText = "user line 1\nuser line 2\n" + OursText(IdA, "body-base"),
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
                CurrentText = "user line\n"
                    + OursText(IdA, "a-base") + "\n"
                    + OursText(IdB, "b-base") + "\n"
                    + OursText(IdC, "c-user") + "\n"
                    + OursText(IdD, "d-user") + "\n"
                    + OursText(IdE, "e-base"),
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
                OursText(IdA, "body-base")));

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
                OursText(IdA, "body-base")));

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
                CurrentText = OursText(IdA, "body-base"),
            };

            ReImportDiffReport report = Run(result);

            ElementDiff e = report.Elements[1];
            Assert.AreEqual(ChunkClassification.ADDED, e.Classification);
            Assert.AreEqual(ChunkDecision.KeepCurrent, e.Decision,
                "a malformed added chunk is never auto-merged (plan §6.1/§7 R2)");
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
            SnapshotOptions snapshot = new SnapshotOptions { Sha256 = "hash-a" };
            OptionsSnapshot current = new OptionsSnapshot { Sha256 = "hash-b" };
            current.Settings["NewSetting"] = true;

            OptionsDelta delta = ThreeWayChunkDiffer.ComputeOptionsDelta(snapshot, current);

            Assert.HasCount(1, delta.Changes, "a setting row must suppress the hash sentinel");
            Assert.AreEqual("NewSetting", delta.Changes[0].Name);
            Assert.IsNull(delta.Changes[0].Previous);
            Assert.IsTrue((bool)delta.Changes[0].Current);
        }

        [TestMethod]
        public void OptionsDelta_SettingDisappeared_RowWithNullCurrent()
        {
            SnapshotOptions snapshot = new SnapshotOptions { Sha256 = "hash-a" };
            snapshot.Settings["OldSetting"] = true;
            OptionsSnapshot current = new OptionsSnapshot { Sha256 = "hash-b" };

            OptionsDelta delta = ThreeWayChunkDiffer.ComputeOptionsDelta(snapshot, current);

            Assert.HasCount(1, delta.Changes);
            Assert.AreEqual("OldSetting", delta.Changes[0].Name);
            Assert.IsTrue((bool)delta.Changes[0].Previous);
            Assert.IsNull(delta.Changes[0].Current);
        }

        // --- G4 "why did this change?" (plan §D5) ------------------------------------

        [TestMethod]
        public void Reason_BothPreviewsPresentAndDifferent_SourceChanged()
        {
            ImportSnapshot snapshot = new ImportSnapshot();
            snapshot.Elements.Add(new SnapshotElement
            {
                Id = IdA,
                Fingerprint = SrcA,
                SourceHtml = new SnapshotElementSourceHtml { PreviewHtml = "<p>old preview</p>" },
            });

            ImportChunk theirs = El(IdA, SrcA, TypeHymn, "body-new");
            theirs.SourceHtmlPreview = "<p>new preview</p>";

            ElementDiff e = Entry(Run(
                One(
                    El(IdA, SrcA, TypeHymn, "body-base"),
                    theirs,
                    OursText(IdA, "body-base")),
                snapshot));

            Assert.AreEqual(ThreeWayChunkDiffer.ReasonSourceChanged, e.ChangeReason);
        }

        [TestMethod]
        public void Reason_BothPreviewsPresentAndEqual_NoSourceChange()
        {
            ImportSnapshot snapshot = new ImportSnapshot();
            snapshot.Elements.Add(new SnapshotElement
            {
                Id = IdA,
                Fingerprint = SrcA,
                SourceHtml = new SnapshotElementSourceHtml { PreviewHtml = "<p>same preview</p>" },
            });

            ImportChunk theirs = El(IdA, SrcA, TypeHymn, "body-new");
            theirs.SourceHtmlPreview = "<p>same preview</p>";

            ElementDiff e = Entry(Run(
                One(
                    El(IdA, SrcA, TypeHymn, "body-base"),
                    theirs,
                    OursText(IdA, "body-base")),
                snapshot));

            Assert.AreEqual(ThreeWayChunkDiffer.ReasonNoSourceChange, e.ChangeReason);
        }

        [TestMethod]
        [DataRow(false)]
        [DataRow(true)]
        public void Reason_NewPreviewMissing_FallsBackToOptionsHeuristic(bool optionsChanged)
        {
            // A missing new-side preview must not read as "source changed" — the options delta decides.
            ImportSnapshot snapshot = new ImportSnapshot();
            snapshot.Elements.Add(new SnapshotElement
            {
                Id = IdA,
                Fingerprint = SrcA,
                SourceHtml = new SnapshotElementSourceHtml { PreviewHtml = "<p>old preview</p>" },
            });
            if (optionsChanged)
            {
                snapshot.Options.Sha256 = "hash-a";
            }

            ReImportResult result = One(
                El(IdA, SrcA, TypeHymn, "body-base"),
                El(IdA, SrcA, TypeHymn, "body-new"), // SourceHtmlPreview stays ""
                OursText(IdA, "body-base"));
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
                CurrentText = OursText(IdA, "body-base"),
            };

            ImportSnapshot snapshot = new ImportSnapshot();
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
                CurrentText = "/// @lsb-import v1 id=\"sys:header\" type=\"header\"\n"
                            + "hdr-base\n"
                            + "/// @lsb-import /v1 id=\"sys:header\"",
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
                CurrentText = "user line\n" + OursText(IdA, "hymn alpha one") + "\n" + OursText(IdE, "reading epsilon two"),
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
                OursText(IdA, "line1\nline2")));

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
                OursText(IdA, "line1\nline2 (user)")));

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
                OursText(IdA, "line1\nline2 (user)")));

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
                CurrentText = OursText(IdA, "body-base"),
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
                CurrentText = OursText(IdA, "body-a") + "\n" + OursText(IdE, "rem line 1\nrem line 2"),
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
                CurrentText = OursText(IdA, "body-a") + "\n" + OursText(IdE, "rem user line"),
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
                CurrentText = "user line 1\nuser line 2\n" + OursText(IdA, "body-base"),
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
                OursText(IdA, "line1\nline2")));

            ElementDiff e = Entry(report);
            Assert.AreEqual(ChunkClassification.UNCHANGED, e.Classification);

            Assert.HasCount(2, e.ThreeWayLines);
            foreach (ThreeWayLineRow row in e.ThreeWayLines)
            {
                Assert.AreEqual(ThreeWayStatus.Equal, row.Status);
            }

            Assert.HasCount(0, e.ThreeWayHunks, "no changed rows → no hunks");
        }
    }
}
