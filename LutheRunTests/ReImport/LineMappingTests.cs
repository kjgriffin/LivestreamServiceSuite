using System;
using System.Collections.Generic;
using System.Linq;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using LutheRun.ReImport;

namespace LutheRunTests.ReImport
{
    /// <summary>
    /// Phase B (element-tracking-v2.plan.md §D3) — <see cref="LineMapping"/>: the BASE↔CURRENT line
    /// correspondence. Kept/changed/deleted fates; pure-insertion run positions (including 0 at file
    /// edges); CRLF/LF terminator insensitivity; zero-line semantics for empty inputs; cap
    /// degradation to positional alignment (flagged). Also pins the public <see cref="LineDiff.EditScript"/>
    /// API that feeds it.
    /// </summary>
    [TestClass]
    public class LineMappingTests
    {
        // --- EditScript (the mapping's input) ---------------------------------------------

        [TestMethod]
        public void EditScript_EqualTexts_AllEqualOps()
        {
            List<EditOp> ops = LineDiff.EditScript("a\nb\nc", "a\nb\nc");

            Assert.HasCount(3, ops);
            for (int i = 0; i < 3; i++)
            {
                Assert.AreEqual(EditOpKind.Equal, ops[i].Kind, "op " + i);
                Assert.AreEqual(i + 1, ops[i].OldLine, "old line of op " + i);
                Assert.AreEqual(i + 1, ops[i].NewLine, "new line of op " + i);
            }
        }

        [TestMethod]
        public void EditScript_ZeroLineSemantics_EmptySidesHaveNoLines()
        {
            // Unlike Diff's hunk split (one phantom empty line), an empty text has no lines at all.
            Assert.HasCount(0, LineDiff.EditScript("", ""));
            Assert.HasCount(0, LineDiff.EditScript(null, null));

            List<EditOp> inserts = LineDiff.EditScript("", "x\ny");
            Assert.HasCount(2, inserts);
            Assert.AreEqual(EditOpKind.Insert, inserts[0].Kind);
            Assert.AreEqual(0, inserts[0].OldLine);
            Assert.AreEqual(1, inserts[0].NewLine);
            Assert.AreEqual(2, inserts[1].NewLine);

            List<EditOp> deletes = LineDiff.EditScript("x\ny", "");
            Assert.HasCount(2, deletes);
            Assert.AreEqual(EditOpKind.Delete, deletes[0].Kind);
            Assert.AreEqual(1, deletes[0].OldLine);
            Assert.AreEqual(0, deletes[0].NewLine);
            Assert.AreEqual(2, deletes[1].OldLine);
        }

        [TestMethod]
        public void EditScript_InterleavedChangeBlock_OpsInDocumentOrder()
        {
            // old: a x c / new: a y z c → Equal(a), Insert(y), Insert(z), Delete(x), Equal(c).
            // Within one change block the insertions precede the deletions in document order —
            // the "old side first" tie-break applies to the BACKWARD traceback, so deleted old
            // lines are consumed last (i.e. rightmost) inside the block.
            List<EditOp> ops = LineDiff.EditScript("a\nx\nc", "a\ny\nz\nc");

            Assert.HasCount(5, ops);
            Assert.AreEqual(EditOpKind.Equal, ops[0].Kind);
            Assert.AreEqual(1, ops[0].OldLine);
            Assert.AreEqual(1, ops[0].NewLine);
            Assert.AreEqual(EditOpKind.Insert, ops[1].Kind);
            Assert.AreEqual(0, ops[1].OldLine);
            Assert.AreEqual(2, ops[1].NewLine);
            Assert.AreEqual(EditOpKind.Insert, ops[2].Kind);
            Assert.AreEqual(3, ops[2].NewLine);
            Assert.AreEqual(EditOpKind.Delete, ops[3].Kind);
            Assert.AreEqual(2, ops[3].OldLine);
            Assert.AreEqual(0, ops[3].NewLine);
            Assert.AreEqual(EditOpKind.Equal, ops[4].Kind);
            Assert.AreEqual(3, ops[4].OldLine);
            Assert.AreEqual(4, ops[4].NewLine);
        }

        [TestMethod]
        public void EditScript_CapExceeded_ReturnsNull()
        {
            string big = string.Join("\n", Enumerable.Range(0, 2500).Select(i => "line" + i));
            Assert.IsNull(LineDiff.EditScript(big, big + "\nextra")); // 2500 × 2501 > 4M cells
        }

        // --- kept / changed / deleted fates ----------------------------------------------

        [TestMethod]
        public void EqualTexts_AllKeptOneToOne_NoInsertionRuns()
        {
            LineCorrespondence corr = LineMapping.Map("a\nb\nc", "a\nb\nc");

            Assert.IsFalse(corr.Degraded);
            Assert.HasCount(3, corr.Fates);
            for (int i = 0; i < 3; i++)
            {
                BaseLineFate f = corr.Fates[i];
                Assert.AreEqual(LineFate.Kept, f.Fate, "fate of base line " + (i + 1));
                Assert.AreEqual(i + 1, f.CurrentStart);
                Assert.AreEqual(i + 1, f.CurrentEnd);
            }

            Assert.HasCount(0, corr.InsertionRuns);
        }

        [TestMethod]
        public void LineEndingOnlyRewrite_AllKept()
        {
            // CRLF/LF/CR each one terminator; equality ignores the terminator.
            LineCorrespondence corr = LineMapping.Map("a\r\nb\rc", "a\nb\nc");

            Assert.IsFalse(corr.Degraded);
            Assert.HasCount(3, corr.Fates);
            for (int i = 0; i < 3; i++)
            {
                Assert.AreEqual(LineFate.Kept, corr.Fates[i].Fate, "fate of base line " + (i + 1));
                Assert.AreEqual(i + 1, corr.Fates[i].CurrentStart);
            }

            Assert.HasCount(0, corr.InsertionRuns);
        }

        [TestMethod]
        public void SingleLineChange_ChangedFate_SharedReplacementRun()
        {
            // old: a x c / new: a y1 y2 c → base line 2 (x) is Changed over the replacement run [2..3].
            LineCorrespondence corr = LineMapping.Map("a\nx\nc", "a\ny1\ny2\nc");

            Assert.AreEqual(LineFate.Kept, corr.Fates[0].Fate);
            Assert.AreEqual(1, corr.Fates[0].CurrentStart);

            BaseLineFate f = corr.Fates[1];
            Assert.AreEqual(LineFate.Changed, f.Fate);
            Assert.AreEqual(2, f.CurrentStart, "first line of the replacement run");
            Assert.AreEqual(3, f.CurrentEnd, "last line of the replacement run");

            Assert.AreEqual(LineFate.Kept, corr.Fates[2].Fate);
            Assert.AreEqual(4, corr.Fates[2].CurrentStart);
            Assert.HasCount(0, corr.InsertionRuns, "a change block with deletions is not an insertion run");
        }

        [TestMethod]
        public void WholeFileReplaced_AllChanged_SharedRun()
        {
            // No equal lines: one change block — every base line Changed over the whole new file.
            LineCorrespondence corr = LineMapping.Map("a\nb", "x\ny");

            Assert.HasCount(2, corr.Fates);
            for (int i = 0; i < 2; i++)
            {
                BaseLineFate f = corr.Fates[i];
                Assert.AreEqual(LineFate.Changed, f.Fate, "fate of base line " + (i + 1));
                Assert.AreEqual(1, f.CurrentStart);
                Assert.AreEqual(2, f.CurrentEnd);
            }

            Assert.HasCount(0, corr.InsertionRuns);
        }

        [TestMethod]
        public void DeletionOnly_DeletedFate_NoInsertionRuns()
        {
            LineCorrespondence corr = LineMapping.Map("a\nx\nc", "a\nc");

            Assert.AreEqual(LineFate.Kept, corr.Fates[0].Fate);
            Assert.AreEqual(1, corr.Fates[0].CurrentStart);

            BaseLineFate f = corr.Fates[1];
            Assert.AreEqual(LineFate.Deleted, f.Fate);
            Assert.AreEqual(0, f.CurrentStart);
            Assert.AreEqual(0, f.CurrentEnd);

            Assert.AreEqual(LineFate.Kept, corr.Fates[2].Fate);
            Assert.AreEqual(2, corr.Fates[2].CurrentStart);
            Assert.HasCount(0, corr.InsertionRuns);
        }

        // --- pure insertion runs ---------------------------------------------------------

        [TestMethod]
        public void InsertionBetweenKeptLines_RunCarriesBothFlanks()
        {
            // old: a b c / new: a n1 n2 b c → run [2..3], after base line 1, before base line 2.
            LineCorrespondence corr = LineMapping.Map("a\nb\nc", "a\nn1\nn2\nb\nc");

            Assert.HasCount(1, corr.InsertionRuns);
            InsertionRun run = corr.InsertionRuns[0];
            Assert.AreEqual(2, run.StartLine);
            Assert.AreEqual(3, run.EndLine);
            Assert.AreEqual(1, run.AfterBaseLine, "the last kept base line before the run");
            Assert.AreEqual(2, run.BeforeBaseLine, "the next equal base line after the run");

            // All base lines still Kept one-to-one (shifted past the run).
            Assert.AreEqual(LineFate.Kept, corr.Fates[0].Fate);
            Assert.AreEqual(1, corr.Fates[0].CurrentStart);
            Assert.AreEqual(4, corr.Fates[1].CurrentStart);
            Assert.AreEqual(5, corr.Fates[2].CurrentStart);
        }

        [TestMethod]
        public void InsertionAtTopEdge_AfterBaseLineZero()
        {
            LineCorrespondence corr = LineMapping.Map("b\nc", "n\nb\nc");

            Assert.HasCount(1, corr.InsertionRuns);
            InsertionRun run = corr.InsertionRuns[0];
            Assert.AreEqual(1, run.StartLine);
            Assert.AreEqual(1, run.EndLine);
            Assert.AreEqual(0, run.AfterBaseLine, "top edge — no kept base line before the run");
            Assert.AreEqual(1, run.BeforeBaseLine);
        }

        [TestMethod]
        public void InsertionAtBottomEdge_BeforeBaseLineZero()
        {
            LineCorrespondence corr = LineMapping.Map("a\nb", "a\nb\nn");

            Assert.HasCount(1, corr.InsertionRuns);
            InsertionRun run = corr.InsertionRuns[0];
            Assert.AreEqual(3, run.StartLine);
            Assert.AreEqual(3, run.EndLine);
            Assert.AreEqual(2, run.AfterBaseLine);
            Assert.AreEqual(0, run.BeforeBaseLine, "bottom edge — no equal base line after the run");
        }

        [TestMethod]
        public void TwoDistantInsertions_TwoSeparateRuns()
        {
            // old: a b c d / new: a n1 b m2 c d → two runs with distinct flanks.
            LineCorrespondence corr = LineMapping.Map("a\nb\nc\nd", "a\nn1\nb\nm2\nc\nd");

            Assert.HasCount(2, corr.InsertionRuns);
            InsertionRun r1 = corr.InsertionRuns[0];
            Assert.AreEqual(2, r1.StartLine);
            Assert.AreEqual(2, r1.EndLine);
            Assert.AreEqual(1, r1.AfterBaseLine);
            Assert.AreEqual(2, r1.BeforeBaseLine);

            InsertionRun r2 = corr.InsertionRuns[1];
            Assert.AreEqual(4, r2.StartLine);
            Assert.AreEqual(4, r2.EndLine);
            Assert.AreEqual(2, r2.AfterBaseLine);
            Assert.AreEqual(3, r2.BeforeBaseLine);
        }

        // --- empty inputs (zero-line semantics) ------------------------------------------

        [TestMethod]
        public void EmptyBase_NonEmptyCurrent_OneRunOverWholeFile()
        {
            LineCorrespondence corr = LineMapping.Map("", "a\nb");

            Assert.IsFalse(corr.Degraded);
            Assert.HasCount(0, corr.Fates, "an empty base text has no lines — hence no fates");
            Assert.HasCount(1, corr.InsertionRuns);
            InsertionRun run = corr.InsertionRuns[0];
            Assert.AreEqual(1, run.StartLine);
            Assert.AreEqual(2, run.EndLine);
            Assert.AreEqual(0, run.AfterBaseLine);
            Assert.AreEqual(0, run.BeforeBaseLine);
        }

        [TestMethod]
        public void NonEmptyBase_EmptyCurrent_AllDeleted_NoRuns()
        {
            LineCorrespondence corr = LineMapping.Map("a\nb", "");

            Assert.HasCount(2, corr.Fates);
            for (int i = 0; i < 2; i++)
            {
                Assert.AreEqual(LineFate.Deleted, corr.Fates[i].Fate, "fate of base line " + (i + 1));
            }

            Assert.HasCount(0, corr.InsertionRuns);
        }

        [TestMethod]
        public void BothEmpty_Nothing()
        {
            LineCorrespondence corr = LineMapping.Map("", "");

            Assert.IsFalse(corr.Degraded);
            Assert.HasCount(0, corr.Fates);
            Assert.HasCount(0, corr.InsertionRuns);
        }

        // --- cap degradation (§D8) --------------------------------------------------------

        [TestMethod]
        public void CapExceeded_Degraded_PositionalFates_Flagged_NoInsertionRuns()
        {
            string baseText = string.Join("\n", Enumerable.Range(0, 3000).Select(i => "b" + i)); // 3000 lines
            string currentText = string.Join("\n", Enumerable.Range(0, 2000).Select(i => "c" + i)); // 2000 lines
            // 3000 × 2000 > MaxDpCells → degraded mode.

            LineCorrespondence corr = LineMapping.Map(baseText, currentText);

            Assert.IsTrue(corr.Degraded, "the cap must flag the correspondence as degraded");
            Assert.HasCount(3000, corr.Fates);
            for (int i = 0; i < 3000; i++)
            {
                BaseLineFate f = corr.Fates[i];
                Assert.AreEqual(LineFate.Kept, f.Fate, "degraded mode maps every base line");
                Assert.AreEqual(f.CurrentStart, f.CurrentEnd, "proportional mapping is one-to-one per line");
            }

            // The same proportional formula as LineDiff.MapLines: j = i·(M−1)/(N−1), 0-based.
            Assert.AreEqual(1, corr.Fates[0].CurrentStart, "first base line maps to the first current line");
            Assert.AreEqual(2000, corr.Fates[2999].CurrentStart, "last base line maps to the last current line");
            int mid = (int)((long)1499 * 1999 / 2999);
            Assert.AreEqual(mid + 1, corr.Fates[1499].CurrentStart, "midpoint follows the position ratio");

            Assert.HasCount(0, corr.InsertionRuns, "degraded mode produces no insertion runs");
        }
    }
}
