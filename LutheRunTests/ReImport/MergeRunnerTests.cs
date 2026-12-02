using System;
using System.Collections.Generic;
using System.Linq;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using LutheRun.ReImport;

namespace LutheRun.ReImport.Tests
{
    /// <summary>
    /// W4.1 — <see cref="MergeRunner"/> (element-tracking-v2.plan.md §D5): the pure, never-throwing
    /// merge with NO MARKERS IN OR OUT: <see cref="ReImportDiffReport"/> + the user's per-element
    /// <see cref="ChunkDecision"/>s → the final clean Xenon text.
    /// <para>
    /// Coverage:
    /// <list type="bullet">
    /// <item><b>Idempotence</b> — an all-default merge of an unchanged project is the identity
    /// (verbatim current-region slices, zero user-owned runs), on a synthetic unmarked text. The
    /// fixture-level G6 through the v2 path lives in <c>IdempotenceG6Tests</c>.</item>
    /// <item><b>AdoptNew</b> — emits the verbatim NEW-side slice (the new text's chunk geometry, no
    /// span lookup), including a user override of a <c>USER_EDITED</c> chunk.</item>
    /// <item><b>KeepCurrent</b> — the verbatim CURRENT-region slice (a <c>CONFLICT</c> kept by
    /// default); a kept entry with no current copy emits the verbatim BASE-side slice (a user
    /// deletion kept over an unchanged generator text, a <c>REMOVED</c> element the user keeps).</item>
    /// <item><b>HandMerged</b> — the user's text verbatim (nothing is ever re-wrapped in v2); an
    /// empty hand-merged text falls back to the keep body with a warning.</item>
    /// <item><b>Delete</b> — the entry is omitted from the output (plan §5.2).</item>
    /// <item><b>User-owned text</b> — the re-anchor's user-owned runs survive verbatim: before the
    /// first chunk, between chunks, after the last chunk, and re-placed next to the nearest
    /// surviving unit when their anchor is removed; an unanchored run is appended with a warning.</item>
    /// <item><b>Safety</b> — a malformed chunk is never auto-adopted, neither by default nor by
    /// explicit user override (plan §6.1 / §7 R2); a null report degrades to a failure, never
    /// throws.</item>
    /// <item><b>Stored-body fallbacks</b> — hand-built reports whose entries carry no per-side
    /// geometry emit the entry's stored body with a warning (never reconstructed).</item>
    /// </list>
    /// </para>
    /// <para>
    /// The reports come from the real <see cref="ThreeWayChunkDiffer"/> over hand-built three-way v2
    /// inputs: BASE/NEW are the verbatim concatenations of their chunk lists (the emission invariant,
    /// §D1), CURRENT is a live unmarked project text, and the snapshot indexes the BASE side exactly
    /// as <c>ImportSnapshotBuilder</c> does — so the re-anchor resolves every unit against the live
    /// current text just as in production. Chunk bodies carry their own trailing newline, exactly as
    /// the generator emits them (<c>XenonGenerator</c> appends one per element body).
    /// </para>
    /// </summary>
    [TestClass]
    public class MergeRunnerTests
    {
        // 16-hex source fingerprints (the src identity — first 16 of the element sha1).
        const string SrcA = "a1b2c3d4e5f60718";
        const string SrcB = "b2c3d4e5f607189a";
        const string SrcC = "c3d4e5f607189ab2";

        public TestContext TestContext { get; set; }

        #region helpers

        /// <summary>
        /// A v2 element chunk — a bare body (no markers) plus the 16-hex src identity (the aligner's
        /// exact-identity key, plan §D2). The body carries its own trailing newline, exactly as an
        /// emission chunk does in production.
        /// </summary>
        static ImportChunk El(string id, string src, string type, string body)
        {
            return new ImportChunk
            {
                Id = id,
                SourceFingerprint = src,
                Type = type,
                XenonCode = body ?? "",
                Marked = true,
            };
        }

        /// <summary>A v2 <c>sys:</c> region chunk — id-only (no element identity), as the generator emits it.</summary>
        static ImportChunk Sys(string id, string body)
        {
            return new ImportChunk { Id = id, XenonCode = body ?? "", Marked = true };
        }

        /// <summary>
        /// The unmarked v2 text of one side — the verbatim concatenation of its chunk bodies (the
        /// emission invariant, element-tracking-v2.plan.md §D1) — and stamps each chunk with its line
        /// range in that text (the chunk-list geometry the differ's BASE/NEW-side ranges come from).
        /// An empty body contributes no characters: an inverted (zero-line) range at its boundary.
        /// </summary>
        static string TextOf(List<ImportChunk> chunks)
        {
            string text = "";
            foreach (ImportChunk c in chunks ?? new List<ImportChunk>())
            {
                string body = c?.XenonCode ?? "";
                int startOffset = text.Length;
                text += body;
                int endOffset = text.Length;

                List<LineSpan> lines = LineGeometry.SplitLines(text);
                c.LineStart = LineGeometry.LineOf(lines, startOffset);
                c.LineEnd = body.Length == 0 ? c.LineStart - 1 : LineGeometry.LineOf(lines, endOffset - 1);
            }

            return text;
        }

        /// <summary>
        /// A consistent v2 snapshot for the given BASE chunks (element-tracking-v2.plan.md §D4 test
        /// convention): BaseText is the verbatim concatenation of the chunk bodies — exactly what the
        /// v2 pipeline emits — and each chunk becomes a unit with its exact line geometry and slice
        /// hash, mirroring <c>ImportSnapshotBuilder</c>'s derivation. The re-anchor then resolves every
        /// unit against the live current text exactly as in production.
        /// </summary>
        static ImportSnapshot SnapshotOf(List<ImportChunk> baseChunks, string targetFile = "")
        {
            var snap = new ImportSnapshot { TargetFile = targetFile ?? "" };

            string text = "";
            foreach (ImportChunk c in baseChunks ?? new List<ImportChunk>())
            {
                text += c?.XenonCode ?? "";
            }
            snap.BaseText = text;

            List<LineSpan> lines = LineGeometry.SplitLines(text);
            int cursor = 0;
            foreach (ImportChunk c in baseChunks ?? new List<ImportChunk>())
            {
                string body = c?.XenonCode ?? "";
                int startOffset = cursor;
                cursor += body.Length;

                var unit = new TrackedUnit
                {
                    Kind = (c?.Id ?? "").StartsWith("sys:", StringComparison.Ordinal) ? TrackedUnit.KindRegion : TrackedUnit.KindElement,
                    Id = c?.Id ?? "",
                    File = snap.TargetFile,
                    StartLine = LineGeometry.LineOf(lines, startOffset),
                };
                unit.EndLine = body.Length == 0 ? unit.StartLine - 1 : LineGeometry.LineOf(lines, cursor - 1);
                unit.LineCount = unit.EndLine >= unit.StartLine ? unit.EndLine - unit.StartLine + 1 : 0;
                unit.Sha256 = OptionsHasher.Sha256Hex(unit.LineCount == 0 ? "" : LineGeometry.Slice(text, unit.StartLine, unit.EndLine));
                snap.TrackedUnits.Add(unit);
            }

            return snap;
        }

        /// <summary>
        /// Runs the real differ over a three-way v2 input: BASE/NEW are the verbatim concatenations of
        /// their chunk lists (the emission invariant), CURRENT is the live project text, and the
        /// snapshot indexes the BASE side.
        /// </summary>
        static ReImportDiffReport Diff(string currentText, List<ImportChunk> baseChunks, List<ImportChunk> newChunks)
        {
            string baseText = TextOf(baseChunks);
            string newText = TextOf(newChunks);

            var r = new ReImportResult
            {
                BaseText = baseText,
                CurrentText = currentText ?? "",
                NewText = newText,
                BaseElements = baseChunks ?? new List<ImportChunk>(),
                NewElements = newChunks ?? new List<ImportChunk>(),
            };

            return ThreeWayChunkDiffer.Diff(r, SnapshotOf(baseChunks));
        }

        static ElementDiff ById(ReImportDiffReport report, string id)
        {
            ElementDiff? d = report.Elements.Find(e => e != null && e.Chunk != null && e.Chunk.Id == id);
            Assert.IsNotNull(d, id + " not in the report");
            return d!;
        }

        static ElementDiff ByClass(ReImportDiffReport report, ChunkClassification cls, int index = 0)
        {
            List<ElementDiff> matches = report.Elements.FindAll(e => e != null && e.Classification == cls);
            Assert.IsGreaterThanOrEqualTo(index, matches.Count - 1,
                "report has fewer than " + (index + 1) + " " + cls + " entries");
            return matches[index];
        }

        #endregion

        #region idempotence — an unchanged project merges to itself

        [TestMethod]
        public void Idempotent_Merge_Of_Unchanged_Project_Is_Identity()
        {
            // A realistic unmarked v2 text: a sys: region (id-only), two element bodies, and an
            // empty-body element (zero-line unit — the inverted-range convention). Every line is
            // covered by a unit body, so an unchanged project has NO user-owned runs (§D5 G6 argument).
            var baseChunks = new List<ImportChunk>
            {
                Sys("sys:header", "// preamble comment\n"),
                El("el-1", SrcA, "Hymn", "hymn one line\n"),
                El("el-empty", SrcB, "Hymn", ""),
                El("el-2", SrcC, "Hymn", "\nhymn two line\n"),
            };

            string text = TextOf(baseChunks);
            ReImportDiffReport report = Diff(text, baseChunks, baseChunks);

            // Sanity: the differ sees an unchanged project — every tracked entry UNCHANGED and no
            // user-owned runs (all lines are covered by unit bodies).
            Assert.HasCount(4, report.Elements, "test setup: 4 tracked entries");
            Assert.AreEqual(4, report.UnchangedCount, "test setup");
            Assert.AreEqual(0, report.UserOwnedCount, "test setup: an unchanged project has no user-owned runs");

            MergeResult m = MergeRunner.Merge(report);
            Assert.IsTrue(m.Succeeded, string.Join("; ", m.Errors));
            Assert.AreEqual(text, m.MergedText, "an all-default merge of an unchanged project must be the identity");
            Assert.HasCount(0, m.Warnings, "the identity merge must not degrade anything");

            // The construction geometry records every emitted unit — including the empty body as an
            // inverted (zero-line) range with the "" hash.
            Assert.HasCount(4, m.Units, "one record per tracked unit in document order");
            MergedUnitRecord empty = m.Units.Single(u => u.Id == "el-empty");
            Assert.AreEqual(0, empty.LineCount, "the empty body is a zero-line unit");
            Assert.IsTrue(empty.EndLine < empty.StartLine, "the empty body keeps its inverted range");
            Assert.AreEqual(OptionsHasher.Sha256Hex(""), empty.Sha256, "the empty body hashes the empty string");
        }

        #endregion

        #region decisions — adopt / keep / hand-merge / delete

        [TestMethod]
        public void AdoptNew_Emits_The_Verbatim_Span_Of_The_New_Text()
        {
            // B: el-a v1, el-b v1   O: same   T: el-a v1, el-b v2 → el-b GENERATED_UPDATED (default adopt).
            var baseChunks = new List<ImportChunk> { El("el-a", SrcA, "Hymn", "a v1\n"), El("el-b", SrcB, "Hymn", "b v1\n") };
            var newChunks = new List<ImportChunk> { El("el-a", SrcA, "Hymn", "a v1\n"), El("el-b", SrcB, "Hymn", "b v2\n") };

            string baseText = TextOf(baseChunks);
            ReImportDiffReport report = Diff(baseText, baseChunks, newChunks);
            Assert.AreEqual(ChunkClassification.GENERATED_UPDATED, ById(report, "el-b").Classification, "test setup");

            MergeResult m = MergeRunner.Merge(report);
            Assert.IsTrue(m.Succeeded, string.Join("; ", m.Errors));
            Assert.AreEqual(TextOf(newChunks), m.MergedText,
                "the adopted chunk must be the new text's slice verbatim (this run's emission)");
            Assert.HasCount(0, m.Warnings);
        }

        [TestMethod]
        public void AdoptNew_Overrides_A_User_Edited_Chunk()
        {
            // O: el-a edited; T: el-a re-emitted exactly as the base (USER_EDITED — default keep);
            // the user still forces the new text.
            var baseChunks = new List<ImportChunk> { El("el-a", SrcA, "Hymn", "a v1\n") };
            string newText = TextOf(new List<ImportChunk> { El("el-a", SrcA, "Hymn", "a v1\n") });

            ReImportDiffReport report = Diff("a user-edited\n", baseChunks, new List<ImportChunk> { El("el-a", SrcA, "Hymn", "a v1\n") });
            ElementDiff d = ByClass(report, ChunkClassification.USER_EDITED);
            Assert.AreEqual("el-a", d.Chunk.Id, "test setup");
            d.Decision = ChunkDecision.AdoptNew;

            MergeResult m = MergeRunner.Merge(report);
            Assert.IsTrue(m.Succeeded, string.Join("; ", m.Errors));
            Assert.AreEqual(newText, m.MergedText, "the adopted body is the verbatim NEW-side slice");
            Assert.HasCount(0, m.Warnings);
        }

        [TestMethod]
        public void KeepCurrent_Emits_The_Verbatim_Ours_Span()
        {
            // O: el-a edited; T: el-a changed too (CONFLICT — default keep).
            var baseChunks = new List<ImportChunk> { El("el-a", SrcA, "Hymn", "a v1\n") };
            string ours = "a user-edited\n";

            ReImportDiffReport report = Diff(ours, baseChunks, new List<ImportChunk> { El("el-a", SrcA, "Hymn", "a v2\n") });
            Assert.AreEqual(ChunkClassification.CONFLICT, ById(report, "el-a").Classification, "test setup");

            MergeResult m = MergeRunner.Merge(report);
            Assert.IsTrue(m.Succeeded, string.Join("; ", m.Errors));
            Assert.AreEqual(ours, m.MergedText, "a CONFLICT kept by default must keep the CURRENT-region slice verbatim");
            Assert.HasCount(0, m.Warnings);
        }

        [TestMethod]
        public void User_Deleted_Chunk_Kept_By_Default_Emits_The_Verbatim_Base_Span()
        {
            // The user removed el-a from OURS, but the new run's text still matches the base
            // (USER_EDITED, O absent) and the user keeps it → the BASE-side slice verbatim.
            var baseChunks = new List<ImportChunk> { El("el-a", SrcA, "Hymn", "a v1\n"), El("el-b", SrcB, "Hymn", "b v1\n") };

            ReImportDiffReport report = Diff("b v1\n", baseChunks, baseChunks);
            ElementDiff d = ById(report, "el-a");
            Assert.AreEqual(ChunkClassification.USER_EDITED, d.Classification, "test setup: O absent, T == B");
            Assert.AreEqual("", d.CurrentText, "test setup: the user has no copy");

            MergeResult m = MergeRunner.Merge(report);
            Assert.IsTrue(m.Succeeded, string.Join("; ", m.Errors));
            Assert.AreEqual(TextOf(baseChunks), m.MergedText, "a kept user-deleted entry must emit its BASE-side slice verbatim");
            Assert.HasCount(0, m.Warnings);
        }

        [TestMethod]
        public void RemovedEntry_Kept_By_The_User_Emits_The_Verbatim_Base_Span()
        {
            // The new run dropped el-b entirely (REMOVED — no THEIRS match). R2-6: an unedited
            // removed element defaults to REMOVE, so keeping it is now an explicit user override.
            var baseChunks = new List<ImportChunk> { El("el-a", SrcA, "Hymn", "a v1\n"), El("el-b", SrcB, "Hymn", "b v1\n") };

            ReImportDiffReport report = Diff("a v1\n", baseChunks, new List<ImportChunk> { El("el-a", SrcA, "Hymn", "a v1\n") });
            ElementDiff rem = ByClass(report, ChunkClassification.REMOVED);
            Assert.AreEqual("el-b", rem.Chunk.Id, "test setup");
            Assert.AreEqual(ChunkDecision.Delete, rem.Decision, "test setup: R2-6 — an unedited removed element defaults to REMOVE");

            rem.Decision = ChunkDecision.KeepCurrent; // the user overrides: keep it

            MergeResult m = MergeRunner.Merge(report);
            Assert.IsTrue(m.Succeeded, string.Join("; ", m.Errors));
            // el-b is kept from BASE (the user has no copy) and lands after el-a — report order.
            Assert.AreEqual(TextOf(baseChunks), m.MergedText, "a kept REMOVED entry must emit its BASE-side slice verbatim");
            Assert.HasCount(0, m.Warnings);
        }

        [TestMethod]
        public void HandMerged_Emits_The_User_Text_Verbatim()
        {
            // v2: nothing is ever re-wrapped (§D5) — the user's hand-merged text IS the output.
            var baseChunks = new List<ImportChunk> { El("el-a", SrcA, "Hymn", "a v1\n") };

            ReImportDiffReport report = Diff("a user-edited\n", baseChunks, new List<ImportChunk> { El("el-a", SrcA, "Hymn", "a v2\n") });
            ElementDiff d = ByClass(report, ChunkClassification.CONFLICT);
            d.Decision = ChunkDecision.HandMerged;
            d.HandMergedText = "a hand-merged";

            MergeResult m = MergeRunner.Merge(report);
            Assert.IsTrue(m.Succeeded, string.Join("; ", m.Errors));
            Assert.AreEqual("a hand-merged", m.MergedText, "a hand-merged body is emitted verbatim (no re-wrapping in v2)");
            Assert.HasCount(0, m.Warnings);
        }

        [TestMethod]
        public void HandMerged_With_Empty_Text_Falls_Back_To_The_Kept_Body_With_A_Warning()
        {
            var baseChunks = new List<ImportChunk> { El("el-a", SrcA, "Hymn", "a v1\n") };
            string ours = "a user-edited\n";

            ReImportDiffReport report = Diff(ours, baseChunks, new List<ImportChunk> { El("el-a", SrcA, "Hymn", "a v2\n") });
            ElementDiff d = ByClass(report, ChunkClassification.CONFLICT);
            d.Decision = ChunkDecision.HandMerged;
            d.HandMergedText = "";

            MergeResult m = MergeRunner.Merge(report);
            Assert.IsTrue(m.Succeeded, string.Join("; ", m.Errors), "an empty hand-merge degrades, it does not fail");
            Assert.AreEqual(ours, m.MergedText, "the empty hand-merge must fall back to the keep body");
            Assert.IsTrue(m.Warnings.Any(w => w.Contains("hand-merged text is empty")),
                "expected the empty-hand-merge warning: " + string.Join("; ", m.Warnings));
        }

        [TestMethod]
        public void Delete_Removes_The_Entry_From_The_Output()
        {
            // el-b REMOVED (no OURS copy); the explicit Delete (R2-6's default, pinned here as an
            // explicit decision) — nothing may be emitted for el-b.
            var baseChunks = new List<ImportChunk> { El("el-a", SrcA, "Hymn", "a v1\n"), El("el-b", SrcB, "Hymn", "b v1\n") };

            ReImportDiffReport report = Diff("a v1\n", baseChunks, new List<ImportChunk> { El("el-a", SrcA, "Hymn", "a v1\n") });
            ByClass(report, ChunkClassification.REMOVED).Decision = ChunkDecision.Delete;

            MergeResult m = MergeRunner.Merge(report);
            Assert.IsTrue(m.Succeeded, string.Join("; ", m.Errors));
            Assert.AreEqual("a v1\n", m.MergedText, "a deleted entry must leave no trace in the output");
            Assert.HasCount(0, m.Warnings);
        }

        [TestMethod]
        public void Added_Entry_Is_Adopted_By_Default_At_Its_New_Position()
        {
            // B: el-a v1   O: el-a v1   T: el-a v1, el-c (new) → el-c ADDED, default adopt.
            var baseChunks = new List<ImportChunk> { El("el-a", SrcA, "Hymn", "a v1\n") };
            var newChunks = new List<ImportChunk> { El("el-a", SrcA, "Hymn", "a v1\n"), El("el-c", SrcC, "Hymn", "c v1\n") };

            ReImportDiffReport report = Diff(TextOf(baseChunks), baseChunks, newChunks);
            ElementDiff added = ByClass(report, ChunkClassification.ADDED);
            Assert.AreEqual("el-c", added.Chunk.Id, "test setup");

            MergeResult m = MergeRunner.Merge(report);
            Assert.IsTrue(m.Succeeded, string.Join("; ", m.Errors));
            Assert.AreEqual(TextOf(newChunks), m.MergedText, "an ADDED chunk defaults to adopt at its new (THEIRS) position");
            Assert.HasCount(0, m.Warnings);
        }

        [TestMethod]
        public void Delete_On_An_Added_Entry_Omits_It()
        {
            var baseChunks = new List<ImportChunk> { El("el-a", SrcA, "Hymn", "a v1\n") };
            var newChunks = new List<ImportChunk> { El("el-a", SrcA, "Hymn", "a v1\n"), El("el-c", SrcC, "Hymn", "c v1\n") };

            ReImportDiffReport report = Diff(TextOf(baseChunks), baseChunks, newChunks);
            ByClass(report, ChunkClassification.ADDED).Decision = ChunkDecision.Delete;

            MergeResult m = MergeRunner.Merge(report);
            Assert.IsTrue(m.Succeeded, string.Join("; ", m.Errors));
            Assert.AreEqual("a v1\n", m.MergedText, "the deleted ADDED entry leaves no trace (v2 output is unmarked — the id never appears)");
        }

        #endregion

        #region user-owned (untracked) text — preserved verbatim at its CURRENT neighborhood

        [TestMethod]
        public void UserOwned_Span_Before_The_First_Chunk_Keeps_Its_Position()
        {
            // OURS: [user preamble, A, B]; A is removed from the new run and deleted → the span must
            // land BEFORE B (anchored to the nearest surviving unit), not at the end.
            var baseChunks = new List<ImportChunk> { El("el-a", SrcA, "Hymn", "a v1\n"), El("el-b", SrcB, "Hymn", "b v1\n") };
            string span = "user preamble text\n";

            ReImportDiffReport report = Diff(span + TextOf(baseChunks), baseChunks, new List<ImportChunk> { El("el-b", SrcB, "Hymn", "b v1\n") });
            ElementDiff remA = ByClass(report, ChunkClassification.REMOVED);
            Assert.AreEqual("el-a", remA.Chunk.Id, "test setup");
            remA.Decision = ChunkDecision.Delete;

            MergeResult m = MergeRunner.Merge(report);
            Assert.IsTrue(m.Succeeded, string.Join("; ", m.Errors));
            Assert.AreEqual(span + "b v1\n", m.MergedText,
                "the user-owned span must keep its position before the first surviving chunk");
            Assert.HasCount(0, m.Warnings);
        }

        [TestMethod]
        public void UserOwned_Spans_Between_Two_Chunks_Keep_Their_Relative_Order()
        {
            // OURS: [A, U1+U2 (one contiguous run), B]; A is removed and deleted → the whole run must
            // land BEFORE B with both blocks verbatim in their CURRENT order.
            var baseChunks = new List<ImportChunk> { El("el-a", SrcA, "Hymn", "a v1\n"), El("el-b", SrcB, "Hymn", "b v1\n") };
            string u1 = "first user block\n";
            string u2 = "second user block\n";

            ReImportDiffReport report = Diff(TextOf(baseChunks).Replace("a v1\n", "a v1\n" + u1 + u2), baseChunks, new List<ImportChunk> { El("el-b", SrcB, "Hymn", "b v1\n") });
            ByClass(report, ChunkClassification.REMOVED).Decision = ChunkDecision.Delete;

            MergeResult m = MergeRunner.Merge(report);
            Assert.IsTrue(m.Succeeded, string.Join("; ", m.Errors));
            Assert.AreEqual(u1 + u2 + "b v1\n", m.MergedText,
                "the user-owned run must land before the surviving chunk, verbatim in CURRENT order");
        }

        [TestMethod]
        public void UserOwned_Text_Survives_Around_Kept_And_Adopted_Chunks()
        {
            // OURS: [U0, A, U1, B, U2]; A deleted; B adopted new. Every user-owned run survives
            // verbatim, anchored to the nearest surviving unit (A's keep slice, then B's CURRENT region).
            var baseChunks = new List<ImportChunk> { El("el-a", SrcA, "Hymn", "a v1\n"), El("el-b", SrcB, "Hymn", "b v1\n") };
            string u0 = "preamble\n";
            string u1 = "between\n";
            string u2 = "epilogue\n";

            ReImportDiffReport report = Diff(
                u0 + TextOf(baseChunks).Replace("b v1\n", u1 + "b v1\n" + u2),
                baseChunks,
                new List<ImportChunk> { El("el-b", SrcB, "Hymn", "b v2\n") });
            ByClass(report, ChunkClassification.REMOVED).Decision = ChunkDecision.Delete;

            MergeResult m = MergeRunner.Merge(report);
            Assert.IsTrue(m.Succeeded, string.Join("; ", m.Errors));
            Assert.AreEqual(u0 + u1 + "b v2\n" + u2, m.MergedText,
                "each user-owned run keeps its neighborhood relative to the surviving chunks");
            Assert.HasCount(0, m.Warnings);
        }

        [TestMethod]
        public void Unanchored_UserOwned_Text_Is_Appended_With_A_Warning()
        {
            // OURS: [orphan run, A]; B is gone from current (absent). The user deletes BOTH entries —
            // no surviving unit remains to anchor the orphan run: it is appended, with a warning
            // (plan §7 R2). (At least one unit must resolve in CURRENT for the orphan line to be an
            // uncovered insertion run rather than absorbed into a changed region.)
            var baseChunks = new List<ImportChunk> { El("el-a", SrcA, "Hymn", "a v1\n"), El("el-b", SrcB, "Hymn", "b v1\n") };
            string span = "orphan user text\n";

            ReImportDiffReport report = Diff(span + "a v1\n", baseChunks, new List<ImportChunk> { El("el-a", SrcA, "Hymn", "a v1\n"), El("el-b", SrcB, "Hymn", "b v2\n") });
            // el-a UNCHANGED (O == B == T); el-b CONFLICT (O absent, T != B).
            ByClass(report, ChunkClassification.UNCHANGED).Decision = ChunkDecision.Delete;
            ByClass(report, ChunkClassification.CONFLICT).Decision = ChunkDecision.Delete;

            MergeResult m = MergeRunner.Merge(report);

            Assert.IsTrue(m.Succeeded, string.Join("; ", m.Errors));
            Assert.AreEqual(span, m.MergedText, "with no surviving unit the orphan run is the whole output");
            Assert.IsTrue(m.Warnings.Any(w => w.Contains("could not be placed")),
                "expected the unplaced-run warning: " + string.Join("; ", m.Warnings));
        }

        #endregion

        #region safety — malformed chunks are never auto-adopted (plan §6.1 / §7 R2)

        [TestMethod]
        public void Malformed_Chunk_Is_Not_Auto_Adopted_By_Default()
        {
            // The new run produced a malformed el-a: the base body "a v1" vs. the new body "broken"
            // (GENERATED_UPDATED — default adopt), but the differ's malformed guard (plan §6.1 / §7 R2)
            // must have forced keep already.
            var baseChunks = new List<ImportChunk> { El("el-a", SrcA, "Hymn", "a v1\n"), El("el-b", SrcB, "Hymn", "b v1\n") };
            var brokenNew = El("el-a", SrcA, "Hymn", "broken\n");
            brokenNew.Malformed = true;

            ReImportDiffReport report = Diff(TextOf(baseChunks), baseChunks, new List<ImportChunk> { brokenNew, El("el-b", SrcB, "Hymn", "b v1\n") });
            ElementDiff d = ById(report, "el-a");
            Assert.IsTrue(d.Chunk.Malformed, "test setup: the chunk carries the malformed flag");
            Assert.AreEqual(ChunkClassification.GENERATED_UPDATED, d.Classification, "test setup");
            Assert.AreEqual(ChunkDecision.KeepCurrent, d.Decision, "test setup: the differ's malformed guard must already force keep");

            MergeResult m = MergeRunner.Merge(report);
            Assert.IsTrue(m.Succeeded, string.Join("; ", m.Errors));
            // Kept: OURS copy present (O == B) → the verbatim CURRENT-region slice.
            Assert.AreEqual(TextOf(baseChunks), m.MergedText, "the malformed chunk must be kept, not adopted");
            Assert.DoesNotContain("broken", m.MergedText, "the malformed new body must not leak into the output");
        }

        [TestMethod]
        public void Malformed_Chunk_Explicit_AdoptNew_Override_Is_Forced_To_Keep_With_A_Warning()
        {
            var baseChunks = new List<ImportChunk> { El("el-a", SrcA, "Hymn", "a v1\n"), El("el-b", SrcB, "Hymn", "b v1\n") };
            var brokenNew = El("el-a", SrcA, "Hymn", "broken\n");
            brokenNew.Malformed = true;

            ReImportDiffReport report = Diff(TextOf(baseChunks), baseChunks, new List<ImportChunk> { brokenNew, El("el-b", SrcB, "Hymn", "b v1\n") });
            ElementDiff d = ById(report, "el-a");
            d.Decision = ChunkDecision.AdoptNew; // the user insists — the merge re-guards (W4.1)

            MergeResult m = MergeRunner.Merge(report);
            Assert.IsTrue(m.Succeeded, string.Join("; ", m.Errors));
            Assert.AreEqual(TextOf(baseChunks), m.MergedText, "an explicit AdoptNew on a malformed chunk must still keep the current text");
            Assert.DoesNotContain("broken", m.MergedText, "the malformed new body must not leak into the output");
            Assert.IsTrue(m.Warnings.Any(w => w.Contains("never auto-merge a malformed chunk")),
                "expected the malformed-chunk guard warning: " + string.Join("; ", m.Warnings));
        }

        #endregion

        #region stored-body fallbacks — hand-built reports whose entries carry no per-side geometry

        [TestMethod]
        public void Keep_With_No_Geometry_Emits_The_Stored_Ours_Body_With_A_Warning()
        {
            // Hand-built entry: the body comes from the report's stored fields, but neither side
            // carries line geometry (the differ would have filled it in production). v2 never
            // reconstructs — it emits the stored body verbatim and records a warning.
            ReImportResult r = new ReImportResult
            {
                BaseText = "",
                CurrentText = "unmarked surroundings only",
                NewText = "",
                BaseElements = new List<ImportChunk>(),
                NewElements = new List<ImportChunk>(),
            };

            var chunk = new ImportChunk
            {
                Id = "el-a",
                Type = "Hymn",
                ElementOrder = 0,
                Inferred = false,
                SourceFingerprint = SrcA,
                XenonCode = "ours body",
            };

            var report = new ReImportDiffReport
            {
                Result = r,
                Elements = new List<ElementDiff>
                {
                    new ElementDiff
                    {
                        Chunk = chunk,
                        Classification = ChunkClassification.USER_EDITED,
                        CurrentText = "ours body",
                        Decision = ChunkDecision.KeepCurrent,
                    },
                },
            };

            MergeResult m = MergeRunner.Merge(report);
            Assert.IsTrue(m.Succeeded, string.Join("; ", m.Errors));
            Assert.AreEqual("ours body", m.MergedText,
                "a kept body with no per-side geometry is emitted from the stored fields (never reconstructed)");
            Assert.IsTrue(m.Warnings.Any(w => w.Contains("no per-side geometry")),
                "expected the stored-body fallback warning: " + string.Join("; ", m.Warnings));
        }

        [TestMethod]
        public void Keep_With_No_Ours_Body_Emits_The_Stored_Base_Body_With_A_Warning()
        {
            var chunk = new ImportChunk
            {
                Id = "el-a",
                Type = "Hymn",
                ElementOrder = 0,
                Inferred = false,
                SourceFingerprint = SrcA,
                XenonCode = "base body",
            };

            var report = new ReImportDiffReport
            {
                Result = new ReImportResult(),
                Elements = new List<ElementDiff>
                {
                    new ElementDiff
                    {
                        Chunk = chunk,
                        Classification = ChunkClassification.REMOVED,
                        BaseText = "base body",
                        Decision = ChunkDecision.KeepCurrent,
                    },
                },
            };

            MergeResult m = MergeRunner.Merge(report);
            Assert.IsTrue(m.Succeeded, string.Join("; ", m.Errors));
            Assert.AreEqual("base body", m.MergedText, "a REMOVED keep with no current copy emits the stored BASE body");
            Assert.IsTrue(m.Warnings.Any(w => w.Contains("no per-side geometry")),
                "expected the stored-body fallback warning: " + string.Join("; ", m.Warnings));
        }

        [TestMethod]
        public void Kept_SysRegion_Emits_Its_Body_Verbatim()
        {
            // v2 has no markers to re-wrap — a kept sys:* region emits its body exactly as stored,
            // through the same keep path as elements.
            var chunk = new ImportChunk { Id = "sys:header", XenonCode = "sys body" };

            var report = new ReImportDiffReport
            {
                Result = new ReImportResult(),
                Elements = new List<ElementDiff>
                {
                    new ElementDiff
                    {
                        Chunk = chunk,
                        Classification = ChunkClassification.USER_EDITED,
                        CurrentText = "sys body",
                        Decision = ChunkDecision.KeepCurrent,
                    },
                },
            };

            MergeResult m = MergeRunner.Merge(report);
            Assert.IsTrue(m.Succeeded, string.Join("; ", m.Errors));
            Assert.AreEqual("sys body", m.MergedText, "a kept region emits its stored body verbatim (nothing is ever wrapped)");
        }

        [TestMethod]
        public void Adopted_Body_With_No_Geometry_Is_Emitted_Bare_With_A_Warning()
        {
            var chunk = new ImportChunk { Id = "", XenonCode = "body" };

            var report = new ReImportDiffReport
            {
                Result = new ReImportResult(),
                Elements = new List<ElementDiff>
                {
                    new ElementDiff
                    {
                        Chunk = chunk,
                        Classification = ChunkClassification.ADDED,
                        NewText = "body",
                        Decision = ChunkDecision.AdoptNew,
                    },
                },
            };

            MergeResult m = MergeRunner.Merge(report);
            Assert.IsTrue(m.Succeeded, string.Join("; ", m.Errors));
            Assert.AreEqual("body", m.MergedText, "a body with no NEW-side geometry is emitted bare from the stored fields");
            Assert.IsTrue(m.Warnings.Any(w => w.Contains("no NEW-side geometry")),
                "expected the no-geometry warning: " + string.Join("; ", m.Warnings));
        }

        #endregion

        #region aux-file entries (reimport-multifile.plan.md D6)

        const string AuxName = "LSBImport-Panels.xenon";

        /// <summary>
        /// Runs the real differ over three main texts PLUS whole-file aux texts
        /// (reimport-multifile.plan.md D2/D3): the BASE-side aux texts ride in the snapshot's
        /// <c>AuxFileContents</c>, exactly as production pairs them from the project. The report's
        /// aux entries are then materialized by the merge per D6.1.
        /// </summary>
        static ReImportDiffReport DiffWithAux(
            string currentText,
            List<ImportChunk> baseChunks,
            List<ImportChunk> newChunks,
            Dictionary<string, string>? baseAux,
            Dictionary<string, string>? curAux,
            Dictionary<string, string>? newAux)
        {
            string baseText = TextOf(baseChunks);
            string newText = TextOf(newChunks);

            var r = new ReImportResult
            {
                BaseText = baseText,
                CurrentText = currentText ?? "",
                NewText = newText,
                BaseElements = baseChunks ?? new List<ImportChunk>(),
                NewElements = newChunks ?? new List<ImportChunk>(),
            };

            if (curAux != null)
            {
                foreach (KeyValuePair<string, string> kv in curAux)
                {
                    r.CurrentAuxFiles[kv.Key] = kv.Value;
                }
            }

            if (newAux != null)
            {
                foreach (KeyValuePair<string, string> kv in newAux)
                {
                    r.NewAuxFiles[kv.Key] = kv.Value;
                }
            }

            var snap = SnapshotOf(baseChunks, "main.xenon");
            if (baseAux != null)
            {
                foreach (KeyValuePair<string, string> kv in baseAux)
                {
                    snap.AuxFileContents[kv.Key] = kv.Value;
                }
            }

            return ThreeWayChunkDiffer.Diff(r, snap);
        }

        static ElementDiff AuxEntry(ReImportDiffReport report, string name)
        {
            ElementDiff? e = report.Elements.FirstOrDefault(x => x != null && x.Chunk != null && x.Chunk.Id == "aux:" + name);
            Assert.IsNotNull(e, "expected an aux entry for " + name);
            return e!;
        }

        [TestMethod]
        public void Aux_Unchanged_Default_Materializes_CurrentText_IntoMergedFiles()
        {
            // All three sides identical: the file is in its post-write state already — the merge
            // records it (the apply flow's skip-if-unchanged then leaves it untouched).
            var mainChunks = new List<ImportChunk> { El("el-1", SrcA, "Hymn", "body\n") };

            ReImportDiffReport report = DiffWithAux(
                TextOf(mainChunks), mainChunks, mainChunks,
                new Dictionary<string, string> { [AuxName] = "p1\np2" },
                new Dictionary<string, string> { [AuxName] = "p1\np2" },
                new Dictionary<string, string> { [AuxName] = "p1\np2" });

            Assert.AreEqual(ChunkClassification.UNCHANGED, AuxEntry(report, AuxName).Classification, "test setup");

            MergeResult m = MergeRunner.Merge(report);
            Assert.IsTrue(m.Succeeded, string.Join("; ", m.Errors));
            Assert.AreEqual("body\n", m.MergedText, "the main text is the identity (unchanged project)");
            Assert.AreEqual("p1\np2", m.MergedFiles[AuxName], "an UNCHANGED aux file materializes its current text");
            Assert.HasCount(0, m.DeletedFiles, "nothing was deleted");
        }

        [TestMethod]
        public void Aux_GeneratedUpdated_DefaultAdopt_MaterializesNewText()
        {
            // O == B != T: online panel drift / option change → adopt NEW by default (D3).
            var mainChunks = new List<ImportChunk> { El("el-1", SrcA, "Hymn", "body\n") };

            ReImportDiffReport report = DiffWithAux(
                TextOf(mainChunks), mainChunks, mainChunks,
                new Dictionary<string, string> { [AuxName] = "p1" },
                new Dictionary<string, string> { [AuxName] = "p1" },
                new Dictionary<string, string> { [AuxName] = "p1 (new)" });

            Assert.AreEqual(ChunkClassification.GENERATED_UPDATED, AuxEntry(report, AuxName).Classification, "test setup");

            MergeResult m = MergeRunner.Merge(report);
            Assert.IsTrue(m.Succeeded, string.Join("; ", m.Errors));
            Assert.AreEqual("p1 (new)", m.MergedFiles[AuxName], "the default adopt materializes the NEW file text verbatim");
            Assert.HasCount(0, m.DeletedFiles);
        }

        [TestMethod]
        public void Aux_UserEdited_DefaultKeep_MaterializesCurrentText()
        {
            // O != B, T == B: THE REPORTED CASE — the user edited the panel file, generation
            // unchanged → keep CURRENT (D3). The merge must not touch the user's text.
            var mainChunks = new List<ImportChunk> { El("el-1", SrcA, "Hymn", "body\n") };

            ReImportDiffReport report = DiffWithAux(
                TextOf(mainChunks), mainChunks, mainChunks,
                new Dictionary<string, string> { [AuxName] = "p1" },
                new Dictionary<string, string> { [AuxName] = "p1 (user edit)" },
                new Dictionary<string, string> { [AuxName] = "p1" });

            Assert.AreEqual(ChunkClassification.USER_EDITED, AuxEntry(report, AuxName).Classification, "test setup");

            MergeResult m = MergeRunner.Merge(report);
            Assert.IsTrue(m.Succeeded, string.Join("; ", m.Errors));
            Assert.AreEqual("p1 (user edit)", m.MergedFiles[AuxName], "the default keep materializes the CURRENT file text verbatim");
            Assert.HasCount(0, m.DeletedFiles);
        }

        [TestMethod]
        public void Aux_Conflict_HandMerged_UsesTheUsersText()
        {
            // O != B, T != B: 3-way resolve — the user's hand-merged whole-file text wins (D6.1).
            var mainChunks = new List<ImportChunk> { El("el-1", SrcA, "Hymn", "body\n") };

            ReImportDiffReport report = DiffWithAux(
                TextOf(mainChunks), mainChunks, mainChunks,
                new Dictionary<string, string> { [AuxName] = "p1" },
                new Dictionary<string, string> { [AuxName] = "p1 (user)" },
                new Dictionary<string, string> { [AuxName] = "p1 (new)" });

            ElementDiff aux = AuxEntry(report, AuxName);
            Assert.AreEqual(ChunkClassification.CONFLICT, aux.Classification, "test setup");
            aux.Decision = ChunkDecision.HandMerged;
            aux.HandMergedText = "merged panel text";

            MergeResult m = MergeRunner.Merge(report);
            Assert.IsTrue(m.Succeeded, string.Join("; ", m.Errors));
            Assert.AreEqual("merged panel text", m.MergedFiles[AuxName], "a hand-merged aux entry materializes the user's file text");
            Assert.HasCount(0, m.DeletedFiles);
        }

        [TestMethod]
        public void Aux_Conflict_EmptyHandMerge_FallsBackToTheKeptBody_WithAWarning()
        {
            // An empty hand-merged whole-file text must not silently emit an empty file — the merge
            // falls back to the kept (CURRENT) body with a warning (D6.1, cf. the element path).
            var mainChunks = new List<ImportChunk> { El("el-1", SrcA, "Hymn", "body\n") };

            ReImportDiffReport report = DiffWithAux(
                TextOf(mainChunks), mainChunks, mainChunks,
                new Dictionary<string, string> { [AuxName] = "p1" },
                new Dictionary<string, string> { [AuxName] = "p1 (user)" },
                new Dictionary<string, string> { [AuxName] = "p1 (new)" });

            ElementDiff aux = AuxEntry(report, AuxName);
            aux.Decision = ChunkDecision.HandMerged; // HandMergedText stays ""

            MergeResult m = MergeRunner.Merge(report);
            Assert.IsTrue(m.Succeeded, string.Join("; ", m.Errors));
            Assert.AreEqual("p1 (user)", m.MergedFiles[AuxName], "the empty hand-merge falls back to the kept body");
            Assert.IsTrue(m.Warnings.Any(w => w.Contains(AuxName) && w.Contains("hand-merged text is empty")),
                "the fallback is recorded as a warning: " + string.Join("; ", m.Warnings));
        }

        [TestMethod]
        public void Aux_Removed_DefaultDelete_LandsInDeletedFiles_NotWritten()
        {
            // B + O present, no NEW: no longer generated by this run → delete by default (Q6). The
            // file name goes to DeletedFiles for the apply flow; it is NOT a MergedFiles entry.
            var mainChunks = new List<ImportChunk> { El("el-1", SrcA, "Hymn", "body\n") };

            ReImportDiffReport report = DiffWithAux(
                TextOf(mainChunks), mainChunks, mainChunks,
                new Dictionary<string, string> { [AuxName] = "p1\np2" },
                new Dictionary<string, string> { [AuxName] = "p1\np2" },
                null);

            Assert.AreEqual(ChunkClassification.REMOVED, AuxEntry(report, AuxName).Classification, "test setup");

            MergeResult m = MergeRunner.Merge(report);
            Assert.IsTrue(m.Succeeded, string.Join("; ", m.Errors));
            CollectionAssert.Contains(m.DeletedFiles, AuxName, "the REMOVED default delete names the file for removal");
            Assert.IsFalse(m.MergedFiles.ContainsKey(AuxName), "a deleted file is not a merged-file entry");
        }

        [TestMethod]
        public void Aux_Added_DefaultAdopt_MaterializesNewText_AsANewFileEntry()
        {
            // Only the NEW side: a new panel file this run generates → adopt by default (Q4). The
            // apply flow's write creates the ExtraSourceFiles entry (CreatedNewFile).
            var mainChunks = new List<ImportChunk> { El("el-1", SrcA, "Hymn", "body\n") };

            ReImportDiffReport report = DiffWithAux(
                TextOf(mainChunks), mainChunks, mainChunks,
                null,
                null,
                new Dictionary<string, string> { [AuxName] = "np1\nnp2" });

            Assert.AreEqual(ChunkClassification.ADDED, AuxEntry(report, AuxName).Classification, "test setup");

            MergeResult m = MergeRunner.Merge(report);
            Assert.IsTrue(m.Succeeded, string.Join("; ", m.Errors));
            Assert.AreEqual("np1\nnp2", m.MergedFiles[AuxName], "the default adopt materializes the NEW file text verbatim");
            Assert.HasCount(0, m.DeletedFiles);
        }

        [TestMethod]
        public void Aux_UserOwned_NeverMaterialized()
        {
            // Only the CURRENT side: a hand-added aux file the import never generated → never
            // touched (D3). It lands in neither MergedFiles nor DeletedFiles — the merge leaves it
            // to the project as-is.
            var mainChunks = new List<ImportChunk> { El("el-1", SrcA, "Hymn", "body\n") };

            ReImportDiffReport report = DiffWithAux(
                TextOf(mainChunks), mainChunks, mainChunks,
                null,
                new Dictionary<string, string> { [AuxName] = "hand added" },
                null);

            Assert.AreEqual(ChunkClassification.USER_OWNED, AuxEntry(report, AuxName).Classification, "test setup");

            MergeResult m = MergeRunner.Merge(report);
            Assert.IsTrue(m.Succeeded, string.Join("; ", m.Errors));
            Assert.IsFalse(m.MergedFiles.ContainsKey(AuxName), "a USER_OWNED file is never written by the merge");
            Assert.HasCount(0, m.DeletedFiles, "a USER_OWNED file is never deleted by the merge");
            Assert.AreEqual("body\n", m.MergedText, "the main text is unaffected");
        }

        [TestMethod]
        public void Aux_KeepCurrent_NoCurrentCopy_FallsBackToTheBaseText()
        {
            // B present, no CURRENT (the user deleted a generated file), T == B: the differ keeps
            // the deletion (USER_EDITED keep-default); the merge's keep body falls back to the BASE
            // text — re-creating the file exactly as it was generated.
            var mainChunks = new List<ImportChunk> { El("el-1", SrcA, "Hymn", "body\n") };

            ReImportDiffReport report = DiffWithAux(
                TextOf(mainChunks), mainChunks, mainChunks,
                new Dictionary<string, string> { [AuxName] = "p1" },
                null,
                new Dictionary<string, string> { [AuxName] = "p1" });

            Assert.AreEqual(ChunkClassification.USER_EDITED, AuxEntry(report, AuxName).Classification, "test setup");

            MergeResult m = MergeRunner.Merge(report);
            Assert.IsTrue(m.Succeeded, string.Join("; ", m.Errors));
            Assert.AreEqual("p1", m.MergedFiles[AuxName], "with no CURRENT copy the keep body is the BASE text");
        }

        [TestMethod]
        public void SingleFile_Merge_MainEntryIsTheOnlyMergedFile_DeletedFilesEmpty()
        {
            // Regression gate (D6.1): with no aux entries anywhere, MergedFiles carries exactly one
            // entry — the main file under its name — equal to MergedText, and DeletedFiles is empty.
            var mainChunks = new List<ImportChunk> { El("el-1", SrcA, "Hymn", "body\n") };

            ReImportDiffReport report = DiffWithAux(TextOf(mainChunks), mainChunks, mainChunks, null, null, null);
            Assert.HasCount(0, report.Elements.Where(e => e != null && (e.Chunk?.Id ?? "").StartsWith("aux:", StringComparison.Ordinal)),
                "test setup: no aux entries");

            MergeResult m = MergeRunner.Merge(report);
            Assert.IsTrue(m.Succeeded, string.Join("; ", m.Errors));
            Assert.HasCount(1, m.MergedFiles, "no aux entries → exactly one merged file (the main)");
            Assert.AreEqual("main.xenon", m.MergedFiles.Keys.Single(), "the single entry is the main file under its name");
            Assert.AreEqual(m.MergedText, m.MergedFiles["main.xenon"], "the main entry IS MergedText");
            Assert.HasCount(0, m.DeletedFiles);
        }

        #endregion

        #region never-throw contract

        [TestMethod]
        public void Null_Report_Fails_Without_Throwing()
        {
            MergeResult m = MergeRunner.Merge(null);
            Assert.IsFalse(m.Succeeded);
            Assert.IsGreaterThanOrEqualTo(1, m.Errors.Count, "a null report must record an error");
            Assert.AreEqual("", m.MergedText);
        }

        [TestMethod]
        public void Null_Result_Falls_Back_To_An_Empty_Run()
        {
            var report = new ReImportDiffReport
            {
                Result = null,
                Elements = new List<ElementDiff>(),
            };

            MergeResult m = MergeRunner.Merge(report);
            Assert.IsTrue(m.Succeeded, string.Join("; ", m.Errors));
            Assert.AreEqual("", m.MergedText);
        }

        [TestMethod]
        public void Null_Texts_Degrade_To_Empty_Strings()
        {
            var report = new ReImportDiffReport
            {
                Result = new ReImportResult
                {
                    BaseText = null,
                    CurrentText = null,
                    NewText = null,
                },
                Elements = new List<ElementDiff>(),
            };

            MergeResult m = MergeRunner.Merge(report);
            Assert.IsTrue(m.Succeeded, string.Join("; ", m.Errors));
            Assert.AreEqual("", m.MergedText);
        }

        #endregion
    }
}
