using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using LutheRun.ReImport;

namespace LutheRun.ReImport.Tests
{
    /// <summary>
    /// W4.1 — <see cref="MergeRunner"/>: the pure, never-throwing merge (plan §D6.1 item 1):
    /// <see cref="ReImportDiffReport"/> + the user's per-element <see cref="ChunkDecision"/>s →
    /// the final Xenon text.
    /// <para>
    /// Coverage:
    /// <list type="bullet">
    /// <item><b>Idempotence</b> — an all-default merge of an unchanged project is the identity
    /// (verbatim spans), on a synthetic text and on the real fixture goldens.</item>
    /// <item><b>AdoptNew</b> — emits the verbatim span of the new text (the "fresh markers" of
    /// §D6.1, exactly as this run's generator wrote them), including a user override of a
    /// <c>USER_EDITED</c> chunk.</item>
    /// <item><b>KeepCurrent</b> — the verbatim OURS span (a <c>CONFLICT</c> kept by default, a
    /// user deletion kept over a changed generator text); a <c>REMOVED</c> entry the user keeps
    /// emits the verbatim BASE span.</item>
    /// <item><b>HandMerged</b> — the user's text re-wrapped in the chunk's markers; an empty
    /// hand-merged text falls back to the keep body with a warning.</item>
    /// <item><b>Delete</b> — the entry is omitted from the output (plan §5.2).</item>
    /// <item><b>User-owned text</b> — the unmarked OURS spans survive verbatim: before the first
    /// chunk, between chunks (multiple, relative order kept), after the last chunk, and re-placed
    /// next to the nearest surviving chunk when their anchor is removed.</item>
    /// <item><b>Safety</b> — a malformed chunk is never auto-adopted, neither by default nor by
    /// explicit user override (plan §6.1 / §7 R2); a null report degrades to a failure, never
    /// throws.</item>
    /// <item><b>Re-wrap fallbacks</b> — hand-built reports whose source texts carry no matching
    /// span (ours body, BASE body, <c>sys:</c> id-only, no-id).</item>
    /// </list>
    /// </para>
    /// <para>
    /// The reports come from the real <see cref="ThreeWayChunkDiffer"/> over hand-built three-way
    /// texts (the same shape <c>PipelineRunner</c> hands it), so the per-entry bodies
    /// (<c>BaseText</c>/<c>CurrentText</c>/<c>NewText</c>) are filled by the differ exactly as in
    /// production. Element chunks carry realistic markers (<c>type</c>/<c>src</c> — the aligner's
    /// exact-identity key, plan §D2); <c>sys:</c> regions are id-only, as the generator emits them.
    /// </para>
    /// </summary>
    [TestClass]
    public class MergeRunnerTests
    {
        // 16-hex source fingerprints (the marker's src identity — first 16 of the element sha1).
        const string SrcA = "a1b2c3d4e5f60718";
        const string SrcB = "b2c3d4e5f607189a";
        const string SrcC = "c3d4e5f607189ab2";

        public TestContext TestContext { get; set; }

        #region helpers

        /// <summary>Resolves a fixture file under the test output's <c>ReImport\Fixtures</c> directory.</summary>
        static string FixturePath(string name)
        {
            string p = Path.Combine(AppContext.BaseDirectory, "ReImport", "Fixtures", name);
            Assert.IsTrue(File.Exists(p), $"fixture missing: {p}");
            return p;
        }

        /// <summary>A <c>sys:</c> region span, id-only — exactly as the generator emits it.</summary>
        static string Wrap(string id, string body)
        {
            return XenonMarkerWriter.WrapChunk(id, body);
        }

        /// <summary>
        /// An element chunk span with realistic markers (<c>type</c>/<c>src</c> — the aligner's
        /// exact-identity key, plan §D2) — exactly as the generator emits it.
        /// </summary>
        static string El(string id, string src, string type, string body)
        {
            return XenonMarkerWriter.WrapChunk(id, body, type, null, 0, false, src, null);
        }

        /// <summary>
        /// A three-way <see cref="ReImportResult"/> over hand-built texts — the shape
        /// <c>PipelineRunner</c> produces (each text plus the marker chunks parsed out of it).
        /// </summary>
        static ReImportResult Sides(string baseText, string currentText, string newText)
        {
            return new ReImportResult
            {
                BaseText = baseText ?? "",
                CurrentText = currentText ?? "",
                NewText = newText ?? "",
                BaseElements = XenonMarkerParser.Parse(baseText ?? "").Chunks,
                NewElements = XenonMarkerParser.Parse(newText ?? "").Chunks,
            };
        }

        /// <summary>Runs the real differ over the three texts (no snapshot — the merge does not need one).</summary>
        static ReImportDiffReport Diff(string baseText, string currentText, string newText)
        {
            return ThreeWayChunkDiffer.Diff(Sides(baseText, currentText, newText), null);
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
            // A realistic OURS text: unmarked text before, between and after marked chunks,
            // a sys: region (id-only) and an element chunk with an empty body.
            string text = "User preamble\r\n"
                + Wrap("sys:header", "// preamble comment")
                + "middle user text\r\n"
                + El("el-1", SrcA, "Hymn", "hymn one")
                + El("el-2", SrcB, "Hymn", "");

            ReImportDiffReport report = Diff(text, text, text);

            // Sanity: the differ sees an unchanged project (nothing to adopt).
            Assert.HasCount(5, report.Elements, "test setup: 3 UNCHANGED + 2 USER_OWNED");
            Assert.AreEqual(3, report.UnchangedCount, "test setup");
            Assert.IsGreaterThanOrEqualTo(2, report.UserOwnedCount, "test setup");

            MergeResult m = MergeRunner.Merge(report);
            Assert.IsTrue(m.Succeeded, string.Join("; ", m.Errors));
            Assert.AreEqual(text, m.MergedText, "an all-default merge of an unchanged project must be the identity");
            Assert.HasCount(0, m.Warnings, "the identity merge must not degrade anything");
        }

        [TestMethod]
        [DataRow("fixture1-marked.xenon")]
        [DataRow("fixture2-marked.xenon")]
        [DataRow("fixture3-marked.xenon")]
        public void Idempotent_Merge_Of_Fixture_Golden_Is_Identity(string fixtureName)
        {
            string text = File.ReadAllText(FixturePath(fixtureName));

            ReImportDiffReport report = Diff(text, text, text);
            MergeResult m = MergeRunner.Merge(report);

            Assert.IsTrue(m.Succeeded, string.Join("; ", m.Errors));
            Assert.AreEqual(text, m.MergedText,
                $"{fixtureName}: an all-default merge of the unchanged golden must reproduce it byte-for-byte");
            Assert.HasCount(0, m.Warnings, $"{fixtureName}: the identity merge must not degrade anything");
        }

        #endregion

        #region decisions — adopt / keep / hand-merge / delete

        [TestMethod]
        public void AdoptNew_Emits_The_Verbatim_Span_Of_The_New_Text()
        {
            // B: el-a v1, el-b v1   O: same   T: el-a v1, el-b v2 → el-b GENERATED_UPDATED (default adopt).
            string baseText = El("el-a", SrcA, "Hymn", "a v1") + El("el-b", SrcB, "Hymn", "b v1");
            string ours = baseText;
            string newText = El("el-a", SrcA, "Hymn", "a v1") + El("el-b", SrcB, "Hymn", "b v2");

            ReImportDiffReport report = Diff(baseText, ours, newText);
            Assert.AreEqual(ChunkClassification.GENERATED_UPDATED, ById(report, "el-b").Classification, "test setup");

            MergeResult m = MergeRunner.Merge(report);
            Assert.IsTrue(m.Succeeded, string.Join("; ", m.Errors));
            Assert.AreEqual(newText, m.MergedText,
                "the adopted chunk must be the new text's span verbatim (fresh markers of §D6.1)");
            Assert.HasCount(0, m.Warnings);
        }

        [TestMethod]
        public void AdoptNew_Overrides_A_User_Edited_Chunk()
        {
            // O: el-a edited, T: el-a re-emitted exactly as the base (USER_EDITED — default keep);
            // the user still forces the new text.
            string baseText = El("el-a", SrcA, "Hymn", "a v1");
            string ours = El("el-a", SrcA, "Hymn", "a user-edited");
            string newText = baseText; // generator text unchanged → USER_EDITED

            ReImportDiffReport report = Diff(baseText, ours, newText);
            ElementDiff d = ByClass(report, ChunkClassification.USER_EDITED);
            Assert.AreEqual("el-a", d.Chunk.Id, "test setup");
            d.Decision = ChunkDecision.AdoptNew;

            MergeResult m = MergeRunner.Merge(report);
            Assert.IsTrue(m.Succeeded, string.Join("; ", m.Errors));
            Assert.AreEqual(newText, m.MergedText, "the adopted body is the verbatim NEW span");
            Assert.HasCount(0, m.Warnings);
        }

        [TestMethod]
        public void KeepCurrent_Emits_The_Verbatim_Ours_Span()
        {
            // O: el-a edited; T: el-a changed too (CONFLICT — default keep).
            string baseText = El("el-a", SrcA, "Hymn", "a v1");
            string ours = El("el-a", SrcA, "Hymn", "a user-edited");
            string newText = El("el-a", SrcA, "Hymn", "a v2");

            ReImportDiffReport report = Diff(baseText, ours, newText);
            Assert.AreEqual(ChunkClassification.CONFLICT, ById(report, "el-a").Classification, "test setup");

            MergeResult m = MergeRunner.Merge(report);
            Assert.IsTrue(m.Succeeded, string.Join("; ", m.Errors));
            Assert.AreEqual(ours, m.MergedText, "a CONFLICT kept by default must keep the OURS span verbatim");
            Assert.HasCount(0, m.Warnings);
        }

        [TestMethod]
        public void User_Deleted_Chunk_Kept_By_Default_Emits_The_Verbatim_Base_Span()
        {
            // The user removed el-a from OURS, but the new run's text still matches the base
            // (USER_EDITED, O absent) and the user keeps it → the BASE span verbatim.
            string baseText = El("el-a", SrcA, "Hymn", "a v1") + El("el-b", SrcB, "Hymn", "b v1");
            string ours = El("el-b", SrcB, "Hymn", "b v1");
            string newText = baseText;

            ReImportDiffReport report = Diff(baseText, ours, newText);
            ElementDiff d = ById(report, "el-a");
            Assert.AreEqual(ChunkClassification.USER_EDITED, d.Classification, "test setup: O absent, T == B");
            Assert.AreEqual("", d.CurrentText, "test setup: the user has no copy");

            MergeResult m = MergeRunner.Merge(report);
            Assert.IsTrue(m.Succeeded, string.Join("; ", m.Errors));
            Assert.AreEqual(baseText, m.MergedText, "a kept user-deleted entry must emit its BASE span verbatim");
            Assert.HasCount(0, m.Warnings);
        }

        [TestMethod]
        public void RemovedEntry_Kept_By_The_User_Emits_The_Verbatim_Base_Span()
        {
            // The new run dropped el-b entirely (REMOVED — no THEIRS match). R2-6: an unedited
            // removed element defaults to REMOVE, so keeping it is now an explicit user override.
            string baseText = El("el-a", SrcA, "Hymn", "a v1") + El("el-b", SrcB, "Hymn", "b v1");
            string ours = El("el-a", SrcA, "Hymn", "a v1");
            string newText = El("el-a", SrcA, "Hymn", "a v1");

            ReImportDiffReport report = Diff(baseText, ours, newText);
            ElementDiff rem = ByClass(report, ChunkClassification.REMOVED);
            Assert.AreEqual("el-b", rem.Chunk.Id, "test setup");
            Assert.AreEqual(ChunkDecision.Delete, rem.Decision, "test setup: R2-6 — an unedited removed element defaults to REMOVE");

            rem.Decision = ChunkDecision.KeepCurrent; // the user overrides: keep it

            MergeResult m = MergeRunner.Merge(report);
            Assert.IsTrue(m.Succeeded, string.Join("; ", m.Errors));
            // el-b is kept from BASE (the user has no copy) and lands after el-a — report order.
            Assert.AreEqual(baseText, m.MergedText, "a kept REMOVED entry must emit its BASE span verbatim");
            Assert.HasCount(0, m.Warnings);
        }

        [TestMethod]
        public void HandMerged_Rewraps_The_User_Text_In_The_Chunk_S_Markers()
        {
            string baseText = El("el-a", SrcA, "Hymn", "a v1");
            string ours = El("el-a", SrcA, "Hymn", "a user-edited");
            string newText = El("el-a", SrcA, "Hymn", "a v2");

            ReImportDiffReport report = Diff(baseText, ours, newText);
            ElementDiff d = ByClass(report, ChunkClassification.CONFLICT);
            d.Decision = ChunkDecision.HandMerged;
            d.HandMergedText = "a hand-merged";

            MergeResult m = MergeRunner.Merge(report);
            Assert.IsTrue(m.Succeeded, string.Join("; ", m.Errors));

            // The chunk's markers (type/src from the parsed THEIRS chunk; order/inf non-nullable).
            string expected = XenonMarkerWriter.WrapChunk("el-a", "a hand-merged", "Hymn", null, 0, false, SrcA, null);
            Assert.AreEqual(expected, m.MergedText, "a hand-merged body must be re-wrapped in the chunk's markers");
            Assert.HasCount(0, m.Warnings);
        }

        [TestMethod]
        public void HandMerged_With_Empty_Text_Falls_Back_To_The_Kept_Body_With_A_Warning()
        {
            string baseText = El("el-a", SrcA, "Hymn", "a v1");
            string ours = El("el-a", SrcA, "Hymn", "a user-edited");
            string newText = El("el-a", SrcA, "Hymn", "a v2");

            ReImportDiffReport report = Diff(baseText, ours, newText);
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
            string baseText = El("el-a", SrcA, "Hymn", "a v1") + El("el-b", SrcB, "Hymn", "b v1");
            string ours = El("el-a", SrcA, "Hymn", "a v1");
            string newText = El("el-a", SrcA, "Hymn", "a v1");

            ReImportDiffReport report = Diff(baseText, ours, newText);
            ByClass(report, ChunkClassification.REMOVED).Decision = ChunkDecision.Delete;

            MergeResult m = MergeRunner.Merge(report);
            Assert.IsTrue(m.Succeeded, string.Join("; ", m.Errors));
            Assert.AreEqual(El("el-a", SrcA, "Hymn", "a v1"), m.MergedText, "a deleted entry must leave no trace in the output");
            Assert.DoesNotContain("el-b", m.MergedText, "the deleted id must not appear anywhere");
            Assert.HasCount(0, m.Warnings);
        }

        [TestMethod]
        public void Added_Entry_Is_Adopted_By_Default_At_Its_New_Position()
        {
            // B: el-a v1   O: el-a v1   T: el-a v1, el-c (new) → el-c ADDED, default adopt.
            string baseText = El("el-a", SrcA, "Hymn", "a v1");
            string ours = baseText;
            string newText = baseText + El("el-c", SrcC, "Hymn", "c v1");

            ReImportDiffReport report = Diff(baseText, ours, newText);
            ElementDiff added = ByClass(report, ChunkClassification.ADDED);
            Assert.AreEqual("el-c", added.Chunk.Id, "test setup");

            MergeResult m = MergeRunner.Merge(report);
            Assert.IsTrue(m.Succeeded, string.Join("; ", m.Errors));
            Assert.AreEqual(newText, m.MergedText, "an ADDED chunk defaults to adopt at its new (THEIRS) position");
            Assert.HasCount(0, m.Warnings);
        }

        [TestMethod]
        public void Delete_On_An_Added_Entry_Omits_It()
        {
            string baseText = El("el-a", SrcA, "Hymn", "a v1");
            string ours = baseText;
            string newText = baseText + El("el-c", SrcC, "Hymn", "c v1");

            ReImportDiffReport report = Diff(baseText, ours, newText);
            ByClass(report, ChunkClassification.ADDED).Decision = ChunkDecision.Delete;

            MergeResult m = MergeRunner.Merge(report);
            Assert.IsTrue(m.Succeeded, string.Join("; ", m.Errors));
            Assert.AreEqual(baseText, m.MergedText);
            Assert.DoesNotContain("el-c", m.MergedText, "the deleted ADDED id must not appear anywhere");
        }

        #endregion

        #region user-owned (unmarked) text — preserved verbatim at its OURS neighborhood

        [TestMethod]
        public void UserOwned_Span_Before_The_First_Chunk_Keeps_Its_Position()
        {
            // OURS: [unmarked, A, B]; A is removed from the new run and deleted → the span must
            // land BEFORE B (anchored to the nearest surviving chunk), not at the end.
            string baseText = El("el-a", SrcA, "Hymn", "a v1") + El("el-b", SrcB, "Hymn", "b v1");
            string span = "user preamble text\r\n";
            string ours = span + El("el-a", SrcA, "Hymn", "a v1") + El("el-b", SrcB, "Hymn", "b v1");
            string newText = El("el-b", SrcB, "Hymn", "b v1");

            ReImportDiffReport report = Diff(baseText, ours, newText);
            ElementDiff remA = ByClass(report, ChunkClassification.REMOVED);
            Assert.AreEqual("el-a", remA.Chunk.Id, "test setup");
            remA.Decision = ChunkDecision.Delete;

            MergeResult m = MergeRunner.Merge(report);
            Assert.IsTrue(m.Succeeded, string.Join("; ", m.Errors));
            Assert.AreEqual(span + El("el-b", SrcB, "Hymn", "b v1"), m.MergedText,
                "the user-owned span must keep its position before the first surviving chunk");
            Assert.HasCount(0, m.Warnings);
        }

        [TestMethod]
        public void UserOwned_Spans_Between_Two_Chunks_Keep_Their_Relative_Order()
        {
            // OURS: [A, U1, U2, B]; A is removed and deleted → both spans must land BEFORE B,
            // U1 then U2 (OURS relative order kept within the slot).
            string baseText = El("el-a", SrcA, "Hymn", "a v1") + El("el-b", SrcB, "Hymn", "b v1");
            string u1 = "first user block\r\n";
            string u2 = "second user block\r\n";
            string ours = El("el-a", SrcA, "Hymn", "a v1") + u1 + u2 + El("el-b", SrcB, "Hymn", "b v1");
            string newText = El("el-b", SrcB, "Hymn", "b v1");

            ReImportDiffReport report = Diff(baseText, ours, newText);
            ByClass(report, ChunkClassification.REMOVED).Decision = ChunkDecision.Delete;

            MergeResult m = MergeRunner.Merge(report);
            Assert.IsTrue(m.Succeeded, string.Join("; ", m.Errors));
            Assert.AreEqual(u1 + u2 + El("el-b", SrcB, "Hymn", "b v1"), m.MergedText,
                "both spans must land before the surviving chunk, in OURS order");
            Assert.HasCount(0, m.Warnings);
        }

        [TestMethod]
        public void UserOwned_Text_Survives_Around_Kept_And_Adopted_Chunks()
        {
            // OURS: [U0, A, U1, B, U2]; A deleted; B adopted new. Every unmarked span survives
            // verbatim, anchored to the nearest surviving chunk.
            string baseText = El("el-a", SrcA, "Hymn", "a v1") + El("el-b", SrcB, "Hymn", "b v1");
            string u0 = "preamble\r\n";
            string u1 = "between\r\n";
            string u2 = "epilogue\r\n";
            string ours = u0 + El("el-a", SrcA, "Hymn", "a v1") + u1 + El("el-b", SrcB, "Hymn", "b v1") + u2;
            string newText = El("el-b", SrcB, "Hymn", "b v2");

            ReImportDiffReport report = Diff(baseText, ours, newText);
            ByClass(report, ChunkClassification.REMOVED).Decision = ChunkDecision.Delete;

            MergeResult m = MergeRunner.Merge(report);
            Assert.IsTrue(m.Succeeded, string.Join("; ", m.Errors));
            Assert.AreEqual(u0 + u1 + newText + u2, m.MergedText,
                "each unmarked span keeps its neighborhood relative to the surviving chunks");
            Assert.HasCount(0, m.Warnings);
        }

        [TestMethod]
        public void Unanchored_UserOwned_Text_Is_Appended_With_A_Warning()
        {
            // No marked chunk survives the merge (both deleted by the user) — the span has no
            // surviving neighbor: it is appended, with a warning (plan §7 R2).
            string baseText = El("el-a", SrcA, "Hymn", "a v1") + El("el-b", SrcB, "Hymn", "b v1");
            string span = "orphan user text\r\n";
            string ours = span; // the user deleted both marked chunks
            string newText = El("el-a", SrcA, "Hymn", "a v1") + El("el-b", SrcB, "Hymn", "b v2");

            ReImportDiffReport report = Diff(baseText, ours, newText);
            // Both entries pair (O absent): el-a USER_EDITED (T == B), el-b CONFLICT (T != B).
            ByClass(report, ChunkClassification.USER_EDITED).Decision = ChunkDecision.Delete;
            ByClass(report, ChunkClassification.CONFLICT).Decision = ChunkDecision.Delete;

            MergeResult m = MergeRunner.Merge(report);

            Assert.IsTrue(m.Succeeded, string.Join("; ", m.Errors));
            Assert.AreEqual(span, m.MergedText, "with no surviving chunk the orphan span is the whole output");
            Assert.IsTrue(m.Warnings.Any(w => w.Contains("could not be placed")),
                "expected the unplaced-span warning: " + string.Join("; ", m.Warnings));
        }

        #endregion

        #region safety — malformed chunks are never auto-adopted (plan §6.1 / §7 R2)

        [TestMethod]
        public void Malformed_Chunk_Is_Not_Auto_Adopted_By_Default()
        {
            // The new run produced a malformed el-a (unbalanced markers): the base body "a v1"
            // vs. the new body "broken" (GENERATED_UPDATED — default adopt), but the differ's
            // malformed guard (plan §6.1 / §7 R2) must have forced keep already.
            string baseText = El("el-a", SrcA, "Hymn", "a v1") + El("el-b", SrcB, "Hymn", "b v1");
            string newText = "/// @lsb-import v1 id=\"el-a\" type=\"Hymn\" src=\"" + SrcA + "\"\r\nbroken\r\n"
                + El("el-b", SrcB, "Hymn", "b v1");

            ReImportDiffReport report = Diff(baseText, baseText, newText);
            ElementDiff d = ById(report, "el-a");
            Assert.IsTrue(d.Chunk.Malformed, "test setup: the parser must flag the unbalanced chunk");
            Assert.AreEqual(ChunkClassification.GENERATED_UPDATED, d.Classification, "test setup");
            Assert.AreEqual(ChunkDecision.KeepCurrent, d.Decision, "test setup: the differ's malformed guard must already force keep");

            MergeResult m = MergeRunner.Merge(report);
            Assert.IsTrue(m.Succeeded, string.Join("; ", m.Errors));
            // Kept: OURS copy present (O == B) → the verbatim OURS span.
            Assert.Contains(El("el-a", SrcA, "Hymn", "a v1"), m.MergedText,
                "the malformed chunk must be kept, not adopted");
            Assert.DoesNotContain("broken", m.MergedText, "the malformed new body must not leak into the output");
        }

        [TestMethod]
        public void Malformed_Chunk_Explicit_AdoptNew_Override_Is_Forced_To_Keep_With_A_Warning()
        {
            string baseText = El("el-a", SrcA, "Hymn", "a v1") + El("el-b", SrcB, "Hymn", "b v1");
            string newText = "/// @lsb-import v1 id=\"el-a\" type=\"Hymn\" src=\"" + SrcA + "\"\r\nbroken\r\n"
                + El("el-b", SrcB, "Hymn", "b v1");

            ReImportDiffReport report = Diff(baseText, baseText, newText);
            ElementDiff d = ById(report, "el-a");
            d.Decision = ChunkDecision.AdoptNew; // the user insists — the merge re-guards (W4.1)

            MergeResult m = MergeRunner.Merge(report);
            Assert.IsTrue(m.Succeeded, string.Join("; ", m.Errors));
            Assert.Contains(El("el-a", SrcA, "Hymn", "a v1"), m.MergedText,
                "an explicit AdoptNew on a malformed chunk must still keep the current text");
            Assert.DoesNotContain("broken", m.MergedText, "the malformed new body must not leak into the output");
            Assert.IsTrue(m.Warnings.Any(w => w.Contains("never auto-merge a malformed chunk")),
                "expected the malformed-chunk guard warning: " + string.Join("; ", m.Warnings));
        }

        #endregion

        #region re-wrap fallbacks — hand-built reports whose source texts carry no matching span

        [TestMethod]
        public void Keep_With_No_Matching_Ours_Span_Rewraps_The_Ours_Body()
        {
            // Hand-built entry: the bodies come from the report fields, but the OURS text carries
            // no span for el-a (the differ would have found one in production). The unmarked
            // surroundings are kept verbatim (plan §7 R2); with no surviving chunk anchored
            // around them they are appended, with a warning.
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
            // Element re-wraps carry the chunk's full marker set (order/inf are non-nullable on
            // ImportChunk).
            string expected = XenonMarkerWriter.WrapChunk("el-a", "ours body", "Hymn", null, 0, false, SrcA, null);
            Assert.AreEqual(expected + "unmarked surroundings only", m.MergedText,
                "a kept body with no source span must be re-wrapped in the chunk's markers; the unmarked OURS text is kept");
            Assert.IsTrue(m.Warnings.Any(w => w.Contains("the current text does not carry the span")),
                "expected the re-wrap warning: " + string.Join("; ", m.Warnings));
            Assert.IsTrue(m.Warnings.Any(w => w.Contains("could not be placed")),
                "the unanchored unmarked text must warn on append: " + string.Join("; ", m.Warnings));
        }

        [TestMethod]
        public void Keep_With_No_Ours_Body_Rewraps_The_Base_Body()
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
            string expected = XenonMarkerWriter.WrapChunk("el-a", "base body", "Hymn", null, 0, false, SrcA, null);
            Assert.AreEqual(expected, m.MergedText, "a REMOVED keep with no BASE span must re-wrap the BASE body");
            Assert.IsTrue(m.Warnings.Any(w => w.Contains("the BASE text does not carry the span")),
                "expected the BASE re-wrap warning: " + string.Join("; ", m.Warnings));
        }

        [TestMethod]
        public void ReWrapped_SysRegion_Is_IdOnly()
        {
            // The generator emits sys:* regions id-only; the re-wrap fallback must too (an
            // ImportChunk's non-nullable ElementOrder/Inferred must not add order="0" inf="false").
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
            Assert.AreEqual(XenonMarkerWriter.WrapChunk("sys:header", "sys body"), m.MergedText,
                "a sys:* re-wrap must be id-only (no order/inf attributes)");
        }

        [TestMethod]
        public void Adopted_Body_With_No_Id_Is_Emitted_Bare_With_A_Warning()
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
            Assert.AreEqual("body", m.MergedText, "a no-id body is emitted bare (it cannot be marked)");
            Assert.IsTrue(m.Warnings.Any(w => w.Contains("no marker id")),
                "expected the no-id warning: " + string.Join("; ", m.Warnings));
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
            string baseText,
            string currentText,
            string newText,
            Dictionary<string, string>? baseAux,
            Dictionary<string, string>? curAux,
            Dictionary<string, string>? newAux)
        {
            var r = Sides(baseText, currentText, newText);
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

            var snap = new ImportSnapshot { TargetFile = "main.xenon" };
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
            string main = El("el-1", SrcA, "Hymn", "body");

            ReImportDiffReport report = DiffWithAux(
                main, main, main,
                new Dictionary<string, string> { [AuxName] = "p1\np2" },
                new Dictionary<string, string> { [AuxName] = "p1\np2" },
                new Dictionary<string, string> { [AuxName] = "p1\np2" });

            Assert.AreEqual(ChunkClassification.UNCHANGED, AuxEntry(report, AuxName).Classification, "test setup");

            MergeResult m = MergeRunner.Merge(report);
            Assert.IsTrue(m.Succeeded, string.Join("; ", m.Errors));
            Assert.AreEqual(main, m.MergedText, "the main text is the identity (unchanged project)");
            Assert.AreEqual("p1\np2", m.MergedFiles[AuxName], "an UNCHANGED aux file materializes its current text");
            Assert.HasCount(0, m.DeletedFiles, "nothing was deleted");
        }

        [TestMethod]
        public void Aux_GeneratedUpdated_DefaultAdopt_MaterializesNewText()
        {
            // O == B != T: online panel drift / option change → adopt NEW by default (D3).
            string main = El("el-1", SrcA, "Hymn", "body");

            ReImportDiffReport report = DiffWithAux(
                main, main, main,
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
            string main = El("el-1", SrcA, "Hymn", "body");

            ReImportDiffReport report = DiffWithAux(
                main, main, main,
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
            string main = El("el-1", SrcA, "Hymn", "body");

            ReImportDiffReport report = DiffWithAux(
                main, main, main,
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
            string main = El("el-1", SrcA, "Hymn", "body");

            ReImportDiffReport report = DiffWithAux(
                main, main, main,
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
            string main = El("el-1", SrcA, "Hymn", "body");

            ReImportDiffReport report = DiffWithAux(
                main, main, main,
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
            string main = El("el-1", SrcA, "Hymn", "body");

            ReImportDiffReport report = DiffWithAux(
                main, main, main,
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
            string main = El("el-1", SrcA, "Hymn", "body");

            ReImportDiffReport report = DiffWithAux(
                main, main, main,
                null,
                new Dictionary<string, string> { [AuxName] = "hand added" },
                null);

            Assert.AreEqual(ChunkClassification.USER_OWNED, AuxEntry(report, AuxName).Classification, "test setup");

            MergeResult m = MergeRunner.Merge(report);
            Assert.IsTrue(m.Succeeded, string.Join("; ", m.Errors));
            Assert.IsFalse(m.MergedFiles.ContainsKey(AuxName), "a USER_OWNED file is never written by the merge");
            Assert.HasCount(0, m.DeletedFiles, "a USER_OWNED file is never deleted by the merge");
            Assert.AreEqual(main, m.MergedText, "the main text is unaffected");
        }

        [TestMethod]
        public void Aux_KeepCurrent_NoCurrentCopy_FallsBackToTheBaseText()
        {
            // B present, no CURRENT (the user deleted a generated file), T == B: the differ keeps
            // the deletion (USER_EDITED keep-default); the merge's keep body falls back to the BASE
            // text — re-creating the file exactly as it was generated.
            string main = El("el-1", SrcA, "Hymn", "body");

            ReImportDiffReport report = DiffWithAux(
                main, main, main,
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
            string main = El("el-1", SrcA, "Hymn", "body");

            ReImportDiffReport report = DiffWithAux(main, main, main, null, null, null);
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
