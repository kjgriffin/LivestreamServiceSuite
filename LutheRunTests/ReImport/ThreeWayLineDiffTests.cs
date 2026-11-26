using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using LutheRun.ReImport;

namespace LutheRunTests.ReImport
{
    /// <summary>
    /// W5.1 — <see cref="ThreeWayLineDiff"/>: the three-way (BASE / CURRENT / NEW) line
    /// alignment (reimport-diff-engine-spec §3.1–§3.4). Equal texts → all <see cref="ThreeWayStatus.Equal"/>
    /// rows, zero hunks; null/empty texts contribute zero lines; line-ending-only rewrites diff as
    /// Equal; every one of the 11 statuses is produced by its decision-table case with the exact
    /// null-cell pattern; change runs closer than 2·context merge into one hunk while distant runs
    /// stay separate; inputs past the DP cap degrade to positional alignment; concatenating a
    /// pane's non-null cells rebuilds that pane's input (modulo terminators); split boundaries are
    /// exactly the ones where both halves keep a changed row, and <see cref="ThreeWayLineDiff.Split"/>
    /// trims each side to its own changed span, progressively.
    /// </summary>
    [TestClass]
    public class ThreeWayLineDiffTests
    {
        // --- equal inputs → all Equal rows, zero hunks ----------------------------------

        [TestMethod]
        public void EqualTexts_AllRowsEqual_ZeroHunks()
        {
            List<ThreeWayLineRow> rows = ThreeWayLineDiff.Diff("a\nb\nc", "a\nb\nc", "a\nb\nc");

            Assert.HasCount(3, rows);
            Assert.IsTrue(rows.All(r => r.Status == ThreeWayStatus.Equal));
            Assert.AreEqual("a\n", rows[0].Base, "each cell carries the line plus its own terminator");
            Assert.AreEqual("b\n", rows[1].Current);
            Assert.AreEqual("c", rows[2].New, "the last line has no terminator");
            Assert.HasCount(0, ThreeWayLineDiff.GroupHunks(rows));
        }

        [TestMethod]
        public void NullOrEmptyTexts_ContributeNoRows()
        {
            // null/"" is ZERO lines in the three-way model (spec §3.1) — element absence must not
            // create phantom empty-line rows.
            Assert.HasCount(0, ThreeWayLineDiff.Diff(null, null, null));
            Assert.HasCount(0, ThreeWayLineDiff.Diff("", "", ""));
            Assert.HasCount(0, ThreeWayLineDiff.Diff(null, "", null));
        }

        [TestMethod]
        public void LineEndingOnlyRewrite_AllRowsEqual()
        {
            // Line equality ignores the terminator (CRLF/LF/CR), as LineDiff.
            List<ThreeWayLineRow> rows = ThreeWayLineDiff.Diff("a\r\nb\nc", "a\nb\nc", "a\rb\nc");

            Assert.HasCount(3, rows);
            Assert.IsTrue(rows.All(r => r.Status == ThreeWayStatus.Equal));
            Assert.HasCount(0, ThreeWayLineDiff.GroupHunks(rows));
        }

        // --- decision table: one status per test -----------------------------------------

        [TestMethod]
        public void ModifiedNew_CurrentKeptBase_NewDiffering()
        {
            List<ThreeWayLineRow> rows = ThreeWayLineDiff.Diff("x", "x", "y");

            Assert.HasCount(1, rows);
            ThreeWayLineRow r = rows[0];
            Assert.AreEqual(ThreeWayStatus.ModifiedNew, r.Status);
            Assert.AreEqual("x", r.Base);
            Assert.AreEqual("x", r.Current);
            Assert.AreEqual("y", r.New);
        }

        [TestMethod]
        public void ModifiedCurrent_NewKeptBase_CurrentDiffering()
        {
            List<ThreeWayLineRow> rows = ThreeWayLineDiff.Diff("x", "y", "x");

            Assert.HasCount(1, rows);
            ThreeWayLineRow r = rows[0];
            Assert.AreEqual(ThreeWayStatus.ModifiedCurrent, r.Status);
            Assert.AreEqual("x", r.Base);
            Assert.AreEqual("y", r.Current);
            Assert.AreEqual("x", r.New);
        }

        [TestMethod]
        public void ModifiedBoth_IdenticalEdit_NotConflict()
        {
            // Both sides made the SAME change → ModifiedBoth, deliberately not a Conflict
            // (the classifier treats O == T ≠ B as GENERATED_UPDATED).
            List<ThreeWayLineRow> rows = ThreeWayLineDiff.Diff("x", "y", "y");

            Assert.HasCount(1, rows);
            ThreeWayLineRow r = rows[0];
            Assert.AreEqual(ThreeWayStatus.ModifiedBoth, r.Status, "same edit on both sides is not a conflict");
            Assert.AreEqual("x", r.Base);
            Assert.AreEqual("y", r.Current);
            Assert.AreEqual("y", r.New);
        }

        [TestMethod]
        public void Conflict_BothChangedDifferently()
        {
            List<ThreeWayLineRow> rows = ThreeWayLineDiff.Diff("x", "y", "z");

            Assert.HasCount(1, rows);
            ThreeWayLineRow r = rows[0];
            Assert.AreEqual(ThreeWayStatus.Conflict, r.Status);
            Assert.AreEqual("x", r.Base);
            Assert.AreEqual("y", r.Current);
            Assert.AreEqual("z", r.New);
        }

        [TestMethod]
        public void AddedCurrent_OnlyCurrentInserted()
        {
            List<ThreeWayLineRow> rows = ThreeWayLineDiff.Diff("a", "b\na", "a");

            Assert.HasCount(2, rows);
            Assert.AreEqual(ThreeWayStatus.AddedCurrent, rows[0].Status);
            Assert.IsNull(rows[0].Base);
            Assert.AreEqual("b\n", rows[0].Current, "a present cell keeps its own terminator");
            Assert.IsNull(rows[0].New);
            Assert.AreEqual(ThreeWayStatus.Equal, rows[1].Status);
        }

        [TestMethod]
        public void AddedNew_OnlyNewInserted()
        {
            List<ThreeWayLineRow> rows = ThreeWayLineDiff.Diff("a", "a", "a\nb");

            Assert.HasCount(2, rows);
            Assert.AreEqual(ThreeWayStatus.Equal, rows[0].Status);
            Assert.AreEqual(ThreeWayStatus.AddedNew, rows[1].Status);
            Assert.IsNull(rows[1].Base);
            Assert.IsNull(rows[1].Current);
            Assert.AreEqual("b", rows[1].New);
        }

        [TestMethod]
        public void AddedBoth_BothInsertedIdenticalLine()
        {
            List<ThreeWayLineRow> rows = ThreeWayLineDiff.Diff("a", "a\nb", "a\nb");

            Assert.HasCount(2, rows);
            Assert.AreEqual(ThreeWayStatus.Equal, rows[0].Status);
            Assert.AreEqual(ThreeWayStatus.AddedBoth, rows[1].Status, "identical insertion on both sides is not a conflict");
            Assert.IsNull(rows[1].Base);
            Assert.AreEqual("b", rows[1].Current);
            Assert.AreEqual("b", rows[1].New);
        }

        [TestMethod]
        public void RemovedCurrent_CurrentDroppedBaseLine()
        {
            List<ThreeWayLineRow> rows = ThreeWayLineDiff.Diff("x", "", "x");

            Assert.HasCount(1, rows);
            ThreeWayLineRow r = rows[0];
            Assert.AreEqual(ThreeWayStatus.RemovedCurrent, r.Status);
            Assert.AreEqual("x", r.Base);
            Assert.IsNull(r.Current);
            Assert.AreEqual("x", r.New);
        }

        [TestMethod]
        public void RemovedNew_NewDroppedBaseLine()
        {
            List<ThreeWayLineRow> rows = ThreeWayLineDiff.Diff("x", "x", "");

            Assert.HasCount(1, rows);
            ThreeWayLineRow r = rows[0];
            Assert.AreEqual(ThreeWayStatus.RemovedNew, r.Status);
            Assert.AreEqual("x", r.Base);
            Assert.AreEqual("x", r.Current);
            Assert.IsNull(r.New);
        }

        [TestMethod]
        public void RemovedBoth_BothSidesDroppedBaseLine()
        {
            List<ThreeWayLineRow> rows = ThreeWayLineDiff.Diff("x", "", "");

            Assert.HasCount(1, rows);
            ThreeWayLineRow r = rows[0];
            Assert.AreEqual(ThreeWayStatus.RemovedBoth, r.Status);
            Assert.AreEqual("x", r.Base);
            Assert.IsNull(r.Current);
            Assert.IsNull(r.New);
        }

        [TestMethod]
        public void Conflict_CurrentDeleted_NewChanged()
        {
            List<ThreeWayLineRow> rows = ThreeWayLineDiff.Diff("x", "", "y");

            Assert.HasCount(1, rows);
            ThreeWayLineRow r = rows[0];
            Assert.AreEqual(ThreeWayStatus.Conflict, r.Status);
            Assert.AreEqual("x", r.Base);
            Assert.IsNull(r.Current);
            Assert.AreEqual("y", r.New);
        }

        [TestMethod]
        public void Conflict_CurrentChanged_NewDeleted()
        {
            List<ThreeWayLineRow> rows = ThreeWayLineDiff.Diff("x", "y", "");

            Assert.HasCount(1, rows);
            ThreeWayLineRow r = rows[0];
            Assert.AreEqual(ThreeWayStatus.Conflict, r.Status);
            Assert.AreEqual("x", r.Base);
            Assert.AreEqual("y", r.Current);
            Assert.IsNull(r.New);
        }

        [TestMethod]
        public void Conflict_BothInsertedDifferentAtSamePosition()
        {
            List<ThreeWayLineRow> rows = ThreeWayLineDiff.Diff("a", "x\na", "y\na");

            Assert.HasCount(2, rows);
            Assert.AreEqual(ThreeWayStatus.Conflict, rows[0].Status, "different insertions at the same position diverge");
            Assert.IsNull(rows[0].Base);
            Assert.AreEqual("x\n", rows[0].Current, "each side's inserted line keeps its own terminator");
            Assert.AreEqual("y\n", rows[0].New);
            Assert.AreEqual(ThreeWayStatus.Equal, rows[1].Status);
        }

        [TestMethod]
        public void MultiLineReplacement_FirstRowCarriesBaseCell_ExtrasAreAdded()
        {
            List<ThreeWayLineRow> rows = ThreeWayLineDiff.Diff("x", "y\nz", "x");

            Assert.HasCount(2, rows);
            Assert.AreEqual(ThreeWayStatus.ModifiedCurrent, rows[0].Status, "the first replacement line carries the base cell");
            Assert.AreEqual("x", rows[0].Base);
            Assert.AreEqual("y\n", rows[0].Current, "the replaced line keeps its own terminator");
            Assert.AreEqual("x", rows[0].New);
            Assert.AreEqual(ThreeWayStatus.AddedCurrent, rows[1].Status, "extra replacement lines are pure additions");
            Assert.IsNull(rows[1].Base);
            Assert.AreEqual("z", rows[1].Current);
            Assert.IsNull(rows[1].New);
        }

        [TestMethod]
        public void KeptCell_KeepsBaseTerminator_ChangedCellKeepsOwn()
        {
            List<ThreeWayLineRow> rows = ThreeWayLineDiff.Diff("a\r\nb\r\nc", "a\nB\nc", "a\nb\nc");

            Assert.HasCount(3, rows);
            ThreeWayLineRow r = rows[1];
            Assert.AreEqual(ThreeWayStatus.ModifiedCurrent, r.Status);
            Assert.AreEqual("b\r\n", r.Base, "kept-side cells carry the base line's terminator");
            Assert.AreEqual("B\n", r.Current, "a changed line keeps its side's own terminator");
            Assert.AreEqual("b\r\n", r.New);
        }

        // --- hunk grouping ---------------------------------------------------------------

        [TestMethod]
        public void ChangeRuns_GapBelowTwiceContext_MergeIntoOneHunk()
        {
            // One separating row (b) < 2·3 → the runs merge; the hunk span is the changed rows.
            List<ThreeWayLineRow> rows = ThreeWayLineDiff.Diff("a\nx\nb\ny\nc", "a\nX\nb\nY\nc", "a\nx\nb\ny\nc");
            List<ThreeWayHunk> hunks = ThreeWayLineDiff.GroupHunks(rows, 3);

            Assert.HasCount(1, hunks);
            Assert.AreEqual(1, hunks[0].FirstRow);
            Assert.AreEqual(3, hunks[0].LastRow, "the hunk spans both runs (display renders each hunk's own context window)");
            Assert.IsFalse(hunks[0].HasConflict);
        }

        [TestMethod]
        public void ChangeRuns_GapEqualToTwiceContext_StaySeparate()
        {
            // Two separating rows = 2·1 — the boundary case: NOT < 2·context → separate.
            List<ThreeWayLineRow> rows = ThreeWayLineDiff.Diff("a\nx\nb\nc\ny\nd", "a\nX\nb\nc\nY\nd", "a\nx\nb\nc\ny\nd");

            Assert.HasCount(2, ThreeWayLineDiff.GroupHunks(rows, 1));
        }

        [TestMethod]
        public void ChangeRuns_SameGap_WiderContext_Merges()
        {
            // The same gap is < 2·2 → one hunk.
            List<ThreeWayLineRow> rows = ThreeWayLineDiff.Diff("a\nx\nb\nc\ny\nd", "a\nX\nb\nc\nY\nd", "a\nx\nb\nc\ny\nd");

            List<ThreeWayHunk> hunks = ThreeWayLineDiff.GroupHunks(rows, 2);

            Assert.HasCount(1, hunks);
            Assert.AreEqual(1, hunks[0].FirstRow);
            Assert.AreEqual(4, hunks[0].LastRow);
        }

        [TestMethod]
        public void ContextZero_RunsNeverMerge()
        {
            List<ThreeWayLineRow> rows = ThreeWayLineDiff.Diff("a\nx\nb\ny\nc", "a\nX\nb\nY\nc", "a\nx\nb\ny\nc");

            List<ThreeWayHunk> hunks = ThreeWayLineDiff.GroupHunks(rows, 0);

            Assert.HasCount(2, hunks);
            Assert.AreEqual(1, hunks[0].FirstRow);
            Assert.AreEqual(1, hunks[0].LastRow);
            Assert.AreEqual(3, hunks[1].FirstRow);
            Assert.AreEqual(3, hunks[1].LastRow);
        }

        [TestMethod]
        public void HunkAtEdge_SpanTouchesFirstRow()
        {
            // A change on the first row: the span starts at 0 — the display clamps the context
            // window at the row edge (max(0, FirstRow − ctx)); the engine span stays exact.
            List<ThreeWayLineRow> rows = ThreeWayLineDiff.Diff("x\na", "X\na", "x\na");

            List<ThreeWayHunk> hunks = ThreeWayLineDiff.GroupHunks(rows);

            Assert.HasCount(1, hunks);
            Assert.AreEqual(0, hunks[0].FirstRow);
            Assert.AreEqual(0, hunks[0].LastRow);
        }

        [TestMethod]
        public void GroupHunks_NegativeContext_Throws()
        {
            List<ThreeWayLineRow> rows = ThreeWayLineDiff.Diff("a", "a", "a");
            Assert.Throws<ArgumentOutOfRangeException>(() => ThreeWayLineDiff.GroupHunks(rows, -1));
        }

        [TestMethod]
        public void GroupHunks_NullRows_Throws()
        {
            Assert.Throws<ArgumentNullException>(() => ThreeWayLineDiff.GroupHunks(null));
        }

        // --- reconstruction invariant -----------------------------------------------------

        [TestMethod]
        public void Reconstruction_PaneCellsRebuildInputText()
        {
            // Concatenating one pane's non-null cells in row order reproduces that pane's input
            // text (spec §4.8) — exactly when the panes share terminators, else modulo
            // terminators: kept-side cells carry the base line's terminator (spec §3.2 table).
            string[] bases =
            {
                "a\nb\nc",
                "x",
                "a",
                "a\r\nb",
            };
            string[] currents =
            {
                "a\nB\nc",
                "y\nz",
                "x\na",
                "a\nb",
            };
            string[] news =
            {
                "a\nb\nC",
                "x",
                "y\na",
                "a\rb",
            };

            for (int i = 0; i < bases.Length; i++)
            {
                List<ThreeWayLineRow> rows = ThreeWayLineDiff.Diff(bases[i], currents[i], news[i]);

                Assert.AreEqual(
                    NormalizeLineEndings(bases[i]), NormalizeLineEndings(PaneText(rows, r => r.Base)),
                    "fixture " + i + " — BASE pane modulo terminators");
                Assert.AreEqual(
                    NormalizeLineEndings(currents[i]), NormalizeLineEndings(PaneText(rows, r => r.Current)),
                    "fixture " + i + " — CURRENT pane modulo terminators");
                Assert.AreEqual(
                    NormalizeLineEndings(news[i]), NormalizeLineEndings(PaneText(rows, r => r.New)),
                    "fixture " + i + " — NEW pane modulo terminators");

                if (i < 3)
                {
                    // Fixtures 0–2 share \n terminators → the rebuild is byte-exact.
                    Assert.AreEqual(bases[i], PaneText(rows, r => r.Base), "fixture " + i + " — BASE pane exact");
                    Assert.AreEqual(currents[i], PaneText(rows, r => r.Current), "fixture " + i + " — CURRENT pane exact");
                    Assert.AreEqual(news[i], PaneText(rows, r => r.New), "fixture " + i + " — NEW pane exact");
                }
            }
        }

        // --- degenerate / safety ----------------------------------------------------------

        [TestMethod]
        public void LargeInputs_PastDpCap_DegradeToPositionalAlignment()
        {
            // 2500 x 2500 line cells = 6,250,000 > MaxDpCells → positional alignment (line i ↔ line i),
            // no exception (spec §3.5): every line changed by CURRENT, kept by NEW → ModifiedCurrent.
            string b = string.Join("\n", Enumerable.Range(0, 2500).Select(i => "b" + i));
            string c = string.Join("\n", Enumerable.Range(0, 2500).Select(i => "c" + i));

            List<ThreeWayLineRow> rows = ThreeWayLineDiff.Diff(b, c, b);

            Assert.HasCount(2500, rows);
            Assert.IsTrue(rows.All(r => r.Status == ThreeWayStatus.ModifiedCurrent));
            Assert.IsTrue(rows.All(r => r.Base != null && r.Current != null && r.New != null));
        }

        // --- user-driven hunk splitting (spec §3.4) ---------------------------------------

        [TestMethod]
        public void CanSplit_EveryInRangeBoundaryValid_WhenHunkIsWellFormed()
        {
            // Changed rows 0, 2, 4 with Equal rows between (one merged hunk): for a well-formed
            // hunk (FirstRow/LastRow changed) every in-range boundary keeps a changed row on both
            // sides, so every "split before N" (N = 1..5) is offered.
            List<ThreeWayLineRow> rows = ThreeWayLineDiff.Diff("a\nb\nc\nd\ne", "A\nb\nC\nd\nE", "a\nb\nc\nd\ne");
            ThreeWayHunk hunk = ThreeWayLineDiff.GroupHunks(rows, 3)[0];

            Assert.AreEqual(0, hunk.FirstRow);
            Assert.AreEqual(4, hunk.LastRow);
            for (int splitRow = 1; splitRow <= 4; splitRow++)
            {
                Assert.IsTrue(ThreeWayLineDiff.CanSplit(rows, hunk, splitRow), "boundary " + splitRow);
            }
        }

        [TestMethod]
        public void CanSplit_OutOfRangeSplitRow_Throws()
        {
            List<ThreeWayLineRow> rows = ThreeWayLineDiff.Diff("a\nx\nb\ny\nc", "a\nX\nb\nY\nc", "a\nx\nb\ny\nc");
            ThreeWayHunk hunk = ThreeWayLineDiff.GroupHunks(rows, 3)[0]; // [1, 3]

            Assert.Throws<ArgumentOutOfRangeException>(() => ThreeWayLineDiff.CanSplit(rows, hunk, hunk.FirstRow));
            Assert.Throws<ArgumentOutOfRangeException>(() => ThreeWayLineDiff.CanSplit(rows, hunk, hunk.LastRow + 1));
        }

        [TestMethod]
        public void Split_TrimToChangedSpan_MiddleEqualRowsDropOut()
        {
            // Hunk [1, 3] with an Equal row (2) inside: splitting before row 3 trims each side to
            // its own changed span — the middle Equal row leaves both hunks (it renders as the
            // display's "+N" gap).
            List<ThreeWayLineRow> rows = ThreeWayLineDiff.Diff("a\nx\nb\ny\nc", "a\nX\nb\nY\nc", "a\nx\nb\ny\nc");
            ThreeWayHunk hunk = ThreeWayLineDiff.GroupHunks(rows, 3)[0];

            (ThreeWayHunk Left, ThreeWayHunk Right) result = ThreeWayLineDiff.Split(rows, hunk, 3);

            Assert.AreEqual(1, result.Left.FirstRow, "left keeps only its own first changed row");
            Assert.AreEqual(1, result.Left.LastRow);
            Assert.AreEqual(3, result.Right.FirstRow);
            Assert.AreEqual(3, result.Right.LastRow);
            Assert.IsFalse(result.Left.HasConflict);
            Assert.IsFalse(result.Right.HasConflict);
        }

        [TestMethod]
        public void Split_Progressive_ReachesOneChangedRowPerHunk()
        {
            // Split the merged hunk [0, 4] (changed rows 0, 2, 4) twice — down to one changed row
            // per hunk (per-line decision granularity).
            List<ThreeWayLineRow> rows = ThreeWayLineDiff.Diff("a\nb\nc\nd\ne", "A\nb\nC\nd\nE", "a\nb\nc\nd\ne");
            ThreeWayHunk hunk = ThreeWayLineDiff.GroupHunks(rows, 3)[0];

            (ThreeWayHunk Left, ThreeWayHunk Right) first = ThreeWayLineDiff.Split(rows, hunk, 2);
            Assert.AreEqual(0, first.Left.FirstRow);
            Assert.AreEqual(0, first.Left.LastRow, "first sub-hunk is the single changed row 0");

            (ThreeWayHunk Left, ThreeWayHunk Right) second = ThreeWayLineDiff.Split(rows, first.Right, 3);
            Assert.AreEqual(2, second.Left.FirstRow);
            Assert.AreEqual(2, second.Left.LastRow);
            Assert.AreEqual(4, second.Right.FirstRow);
            Assert.AreEqual(4, second.Right.LastRow);

            // A one-row hunk has no in-range boundary — further splitting is out of range.
            Assert.Throws<ArgumentOutOfRangeException>(() => ThreeWayLineDiff.CanSplit(rows, first.Left, 1));
        }

        [TestMethod]
        public void Split_HasConflict_PerSubHunk()
        {
            // Row 1 is a Conflict (both changed differently), row 3 a ModifiedNew — one merged
            // hunk carrying HasConflict; splitting separates the flag with the conflict side.
            List<ThreeWayLineRow> rows = ThreeWayLineDiff.Diff("a\nx\nb\nc\nd", "a\ny\nb\nc\nd", "a\nz\nb\nC\nd");
            ThreeWayHunk hunk = ThreeWayLineDiff.GroupHunks(rows, 3)[0];

            Assert.AreEqual(1, hunk.FirstRow);
            Assert.AreEqual(3, hunk.LastRow);
            Assert.IsTrue(hunk.HasConflict, "the merged hunk carries the conflict");

            (ThreeWayHunk Left, ThreeWayHunk Right) result = ThreeWayLineDiff.Split(rows, hunk, 2);

            Assert.AreEqual(1, result.Left.FirstRow);
            Assert.AreEqual(1, result.Left.LastRow);
            Assert.IsTrue(result.Left.HasConflict, "the sub-hunk with the conflicting row keeps the flag");
            Assert.AreEqual(3, result.Right.FirstRow);
            Assert.AreEqual(3, result.Right.LastRow);
            Assert.IsFalse(result.Right.HasConflict, "the clean sub-hunk has no flag");
        }

        [TestMethod]
        public void CanSplit_CallerSuppliedSpanNoChangedRowOnOneSide_False_AndSplitThrows()
        {
            // The false/throw paths guard caller-supplied spans (GroupHunks spans are always
            // well-formed): a span whose interior is all Equal has no valid boundary.
            List<ThreeWayLineRow> rows = ThreeWayLineDiff.Diff("a\nb\nc", "a\nb\nc", "a\nb\nc");
            ThreeWayHunk span = new ThreeWayHunk { FirstRow = 0, LastRow = 2 };

            Assert.IsFalse(ThreeWayLineDiff.CanSplit(rows, span, 1), "neither half keeps a changed row");
            Assert.Throws<ArgumentOutOfRangeException>(() => ThreeWayLineDiff.Split(rows, span, 1));
        }

        [TestMethod]
        public void Split_NullArguments_Throw()
        {
            List<ThreeWayLineRow> rows = ThreeWayLineDiff.Diff("a\nx\nb\ny\nc", "a\nX\nb\nY\nc", "a\nx\nb\ny\nc");
            ThreeWayHunk hunk = ThreeWayLineDiff.GroupHunks(rows, 3)[0];

            Assert.Throws<ArgumentNullException>(() => ThreeWayLineDiff.Split(null, hunk, 2));
            Assert.Throws<ArgumentNullException>(() => ThreeWayLineDiff.Split(rows, null, 2));
            Assert.Throws<ArgumentNullException>(() => ThreeWayLineDiff.CanSplit(null, hunk, 2));
            Assert.Throws<ArgumentNullException>(() => ThreeWayLineDiff.CanSplit(rows, null, 2));
        }

        // --- helpers ----------------------------------------------------------------------

        /// <summary>Concatenates one pane's non-null cells in row order (the reconstruction invariant).</summary>
        static string PaneText(List<ThreeWayLineRow> rows, Func<ThreeWayLineRow, string> cell)
        {
            StringBuilder sb = new StringBuilder();
            foreach (ThreeWayLineRow r in rows)
            {
                string v = cell(r);
                if (v != null)
                {
                    sb.Append(v);
                }
            }

            return sb.ToString();
        }

        /// <summary>Normalizes CRLF/CR to LF so the reconstruction invariant can be checked "modulo terminators".</summary>
        static string NormalizeLineEndings(string text)
        {
            return text.Replace("\r\n", "\n").Replace('\r', '\n');
        }
    }
}
