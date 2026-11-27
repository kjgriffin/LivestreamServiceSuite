using System.Collections.Generic;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using LutheRun.ReImport;

using SlideCreater;

namespace SlideCreaterTests
{
    /// <summary>
    /// Round 5 Phase A — <see cref="SlideCreater.MergeProductComposer"/>: the merge product over
    /// the three-way row model (plan D10). All pick combinations compose per side; user edits win
    /// over every pick (even outside hunks); a picked version's absent cell drops the line from
    /// the product (D2) while keeping its ghost in the provenance; unpicked CONFLICT hunks are
    /// unresolved and take CURRENT on apply (reference-side text in display mode), unpicked
    /// GENERATED_UPDATED hunks are implicitly NEW (D4); terminators come from the chosen side's
    /// cells, so an all-NEW / all-CURRENT product is that side's text byte-exact (reconstruction
    /// invariant, engine spec §4.8).
    /// </summary>
    [TestClass]
    public class MergeProductComposerTests
    {
        // --- helpers ---------------------------------------------------------------------

        static ThreeWayLineRow Row(string? b, string? c, string? n, ThreeWayStatus st)
        {
            return new ThreeWayLineRow { Base = b, Current = c, New = n, Status = st };
        }

        static ElementDiff Entry(ChunkClassification cls, List<ThreeWayLineRow> rows, List<ThreeWayHunk>? hunks = null)
        {
            return new ElementDiff
            {
                Classification = cls,
                ThreeWayLines = rows,
                ThreeWayHunks = hunks ?? new List<ThreeWayHunk>(),
            };
        }

        static ThreeWayHunk H(int first, int last)
        {
            return new ThreeWayHunk { FirstRow = first, LastRow = last };
        }

        // A three-way element with one conflict row between two equal rows (CRLF throughout):
        //   r0 Equal  a / a / a
        //   r1 Conflict b1 / c1 / n1
        //   r2 Equal  e / e / e
        static ElementDiff OneConflictHunk(ChunkClassification cls, out List<ThreeWayLineRow> rows)
        {
            rows = new List<ThreeWayLineRow>
            {
                Row("a\r\n", "a\r\n", "a\r\n", ThreeWayStatus.Equal),
                Row("b1\r\n", "c1\r\n", "n1\r\n", ThreeWayStatus.Conflict),
                Row("e\r\n", "e\r\n", "e\r\n", ThreeWayStatus.Equal),
            };
            return Entry(cls, rows, new List<ThreeWayHunk> { H(1, 1) });
        }

        // --- reconstruction invariant (byte-exact per side) ---------------------------------

        [TestMethod]
        public void AllNewPicks_ReproducesNewText_ByteExact()
        {
            string baseT = "L1\r\nL2\r\nL3\r\n";
            string curT = "L1\r\nX2\r\nL3\r\n";
            string newT = "L1\r\nY2\r\nL3\r\n";

            List<ThreeWayLineRow> rows = ThreeWayLineDiff.Diff(baseT, curT, newT);
            List<ThreeWayHunk> hunks = ThreeWayLineDiff.GroupHunks(rows);
            Assert.HasCount(1, hunks);

            ElementDiff entry = Entry(ChunkClassification.CONFLICT, rows, hunks);
            var picks = new Dictionary<string, HunkPick>();
            foreach (ThreeWayHunk h in hunks)
            {
                picks[MergeProductComposer.HunkSpanKey(h)] = HunkPick.New;
            }

            Assert.AreEqual(newT, MergeProductComposer.ComposeMergeProduct(entry, picks, null));
        }

        [TestMethod]
        public void AllCurrentPicks_ReproducesCurrentText_ByteExact()
        {
            string baseT = "L1\r\nL2\r\nL3\r\n";
            string curT = "L1\r\nX2\r\nL3\r\n";
            string newT = "L1\r\nY2\r\nL3\r\n";

            List<ThreeWayLineRow> rows = ThreeWayLineDiff.Diff(baseT, curT, newT);
            List<ThreeWayHunk> hunks = ThreeWayLineDiff.GroupHunks(rows);

            ElementDiff entry = Entry(ChunkClassification.CONFLICT, rows, hunks);
            var picks = new Dictionary<string, HunkPick>();
            foreach (ThreeWayHunk h in hunks)
            {
                picks[MergeProductComposer.HunkSpanKey(h)] = HunkPick.Current;
            }

            Assert.AreEqual(curT, MergeProductComposer.ComposeMergeProduct(entry, picks, null));
        }

        [TestMethod]
        public void AllBasePicks_ReproducesBaseText_ByteExact()
        {
            string baseT = "L1\r\nL2\r\nL3\r\n";
            string curT = "L1\r\nX2\r\nL3\r\n";
            string newT = "L1\r\nY2\r\nL3\r\n";

            List<ThreeWayLineRow> rows = ThreeWayLineDiff.Diff(baseT, curT, newT);
            List<ThreeWayHunk> hunks = ThreeWayLineDiff.GroupHunks(rows);

            ElementDiff entry = Entry(ChunkClassification.CONFLICT, rows, hunks);
            var picks = new Dictionary<string, HunkPick>();
            foreach (ThreeWayHunk h in hunks)
            {
                picks[MergeProductComposer.HunkSpanKey(h)] = HunkPick.Base;
            }

            Assert.AreEqual(baseT, MergeProductComposer.ComposeMergeProduct(entry, picks, null));
        }

        // --- defaults for unpicked hunks (D4 / D6) ----------------------------------------

        [TestMethod]
        public void UnpickedConflict_TakesCurrentOnApply_MarkedUnresolved()
        {
            ElementDiff entry = OneConflictHunk(ChunkClassification.CONFLICT, out List<ThreeWayLineRow> rows);

            Assert.AreEqual("a\r\nc1\r\ne\r\n", MergeProductComposer.ComposeMergeProduct(entry, null, null));

            List<MergeLine> lines = MergeProductComposer.ComposeMergeProvenance(entry, entry.ThreeWayHunks, null, null);
            Assert.HasCount(3, lines);
            Assert.AreEqual(MergeLineKind.Ctx, lines[0].Kind);
            Assert.AreEqual(MergeLineKind.Unresolved, lines[1].Kind, "no pick yet — unresolved");
            Assert.AreEqual("c1\r\n", lines[1].Text, "apply mode: the classification default (CURRENT) stands in");
            Assert.IsNull(lines[1].Origin);
        }

        [TestMethod]
        public void UnpickedGeneratedUpdated_IsImplicitNew_NotUnresolved()
        {
            ElementDiff entry = OneConflictHunk(ChunkClassification.GENERATED_UPDATED, out _);

            Assert.AreEqual("a\r\nn1\r\ne\r\n", MergeProductComposer.ComposeMergeProduct(entry, null, null));

            List<MergeLine> lines = MergeProductComposer.ComposeMergeProvenance(entry, entry.ThreeWayHunks, null, null);
            Assert.AreEqual(MergeLineKind.FromNew, lines[1].Kind, "D4: shown decided, not unresolved");
            Assert.AreEqual(HunkPick.New, lines[1].Origin);
        }

        [TestMethod]
        public void UnresolvedDisplayMode_ShowsReferenceSideText()
        {
            ElementDiff entry = OneConflictHunk(ChunkClassification.CONFLICT, out _);

            List<MergeLine> fromBase = MergeProductComposer.ComposeMergeProvenance(entry, entry.ThreeWayHunks, null, null, refSide: HunkPick.Base);
            Assert.AreEqual(MergeLineKind.Unresolved, fromBase[1].Kind);
            Assert.AreEqual("b1\r\n", fromBase[1].Text, "display mode: the reference side's text");

            List<MergeLine> fromNew = MergeProductComposer.ComposeMergeProvenance(entry, entry.ThreeWayHunks, null, null, refSide: HunkPick.New);
            Assert.AreEqual("n1\r\n", fromNew[1].Text);
        }

        // --- mixed picks over multiple hunks ----------------------------------------------

        [TestMethod]
        public void MixedPicks_TwoHunks_ComposePerSide()
        {
            List<ThreeWayLineRow> rows = new List<ThreeWayLineRow>
            {
                Row("a\r\n", "a\r\n", "a\r\n", ThreeWayStatus.Equal),
                Row("b1\r\n", "c1\r\n", "n1\r\n", ThreeWayStatus.Conflict),
                Row("e\r\n", "e\r\n", "e\r\n", ThreeWayStatus.Equal),
                Row(null, null, "n3\r\n", ThreeWayStatus.AddedNew),
            };
            List<ThreeWayHunk> hunks = new List<ThreeWayHunk> { H(1, 1), H(3, 3) };
            ElementDiff entry = Entry(ChunkClassification.CONFLICT, rows, hunks);

            var picks = new Dictionary<string, HunkPick>
            {
                ["1-1"] = HunkPick.Base,
                ["3-3"] = HunkPick.New,
            };

            Assert.AreEqual("a\r\nb1\r\ne\r\nn3\r\n", MergeProductComposer.ComposeMergeProduct(entry, hunks, picks, null));

            List<MergeLine> lines = MergeProductComposer.ComposeMergeProvenance(entry, hunks, picks, null);
            Assert.AreEqual(MergeLineKind.Ctx, lines[0].Kind);
            Assert.AreEqual(MergeLineKind.FromBase, lines[1].Kind);
            Assert.AreEqual(HunkPick.Base, lines[1].Origin);
            Assert.AreEqual(MergeLineKind.Ctx, lines[2].Kind);
            Assert.AreEqual(MergeLineKind.FromNew, lines[3].Kind);
            Assert.AreEqual(HunkPick.New, lines[3].Origin);
        }

        [TestMethod]
        public void ThreeWayPicks_EachHunkItsOwnVersion()
        {
            List<ThreeWayLineRow> rows = new List<ThreeWayLineRow>
            {
                Row("b1\r\n", "c1\r\n", "n1\r\n", ThreeWayStatus.Conflict),
                Row("e\r\n", "e\r\n", "e\r\n", ThreeWayStatus.Equal),
                Row("b2\r\n", "c2\r\n", "n2\r\n", ThreeWayStatus.Conflict),
            };
            List<ThreeWayHunk> hunks = new List<ThreeWayHunk> { H(0, 0), H(2, 2) };
            ElementDiff entry = Entry(ChunkClassification.CONFLICT, rows, hunks);

            var picks = new Dictionary<string, HunkPick>
            {
                ["0-0"] = HunkPick.Base,
                ["2-2"] = HunkPick.Current,
            };

            Assert.AreEqual("b1\r\ne\r\nc2\r\n", MergeProductComposer.ComposeMergeProduct(entry, hunks, picks, null));
        }

        // --- dropped lines (D2) -----------------------------------------------------------

        [TestMethod]
        public void PickedSideAbsent_DropsLine_KeepsGhostInProvenance()
        {
            List<ThreeWayLineRow> rows = new List<ThreeWayLineRow>
            {
                Row("a\r\n", "a\r\n", "a\r\n", ThreeWayStatus.Equal),
                Row(null, null, "n3\r\n", ThreeWayStatus.AddedNew),
            };
            List<ThreeWayHunk> hunks = new List<ThreeWayHunk> { H(1, 1) };
            ElementDiff entry = Entry(ChunkClassification.CONFLICT, rows, hunks);

            var picks = new Dictionary<string, HunkPick> { ["1-1"] = HunkPick.Base };

            Assert.AreEqual("a\r\n", MergeProductComposer.ComposeMergeProduct(entry, hunks, picks, null), "the dropped line is not in the product");

            List<MergeLine> lines = MergeProductComposer.ComposeMergeProvenance(entry, hunks, picks, null);
            Assert.AreEqual(MergeLineKind.Dropped, lines[1].Kind);
            Assert.AreEqual("n3\r\n", lines[1].Text, "the ghost text for the struck-through display");
            Assert.AreEqual(HunkPick.Base, lines[1].Origin);
        }

        [TestMethod]
        public void UnresolvedConflictRowAbsentInCurrent_DropsOnApply()
        {
            // A line only NEW has: keeping CURRENT (the unresolved default) drops it.
            List<ThreeWayLineRow> rows = new List<ThreeWayLineRow>
            {
                Row("a\r\n", "a\r\n", "a\r\n", ThreeWayStatus.Equal),
                Row(null, null, "n3\r\n", ThreeWayStatus.AddedNew),
            };
            List<ThreeWayHunk> hunks = new List<ThreeWayHunk> { H(1, 1) };
            ElementDiff entry = Entry(ChunkClassification.CONFLICT, rows, hunks);

            Assert.AreEqual("a\r\n", MergeProductComposer.ComposeMergeProduct(entry, null, null));

            List<MergeLine> lines = MergeProductComposer.ComposeMergeProvenance(entry, hunks, null, null);
            Assert.AreEqual(MergeLineKind.Dropped, lines[1].Kind);
        }

        // --- user edits (win over everything) ---------------------------------------------

        [TestMethod]
        public void EditWinsOverPick_InsideHunk()
        {
            ElementDiff entry = OneConflictHunk(ChunkClassification.CONFLICT, out _);
            var picks = new Dictionary<string, HunkPick> { ["1-1"] = HunkPick.New };
            var edits = new Dictionary<int, string> { [1] = "edited\r\n" };

            Assert.AreEqual("a\r\nedited\r\ne\r\n", MergeProductComposer.ComposeMergeProduct(entry, entry.ThreeWayHunks, picks, edits));

            List<MergeLine> lines = MergeProductComposer.ComposeMergeProvenance(entry, entry.ThreeWayHunks, picks, edits);
            Assert.AreEqual(MergeLineKind.User, lines[1].Kind);
            Assert.IsNull(lines[1].Origin);
        }

        [TestMethod]
        public void MultiLineEdit_ComposedVerbatim()
        {
            ElementDiff entry = OneConflictHunk(ChunkClassification.CONFLICT, out _);
            var picks = new Dictionary<string, HunkPick> { ["1-1"] = HunkPick.New };
            var edits = new Dictionary<int, string> { [1] = "x\r\ny" }; // two lines, no terminator on the last

            Assert.AreEqual("a\r\nx\r\nye\r\n", MergeProductComposer.ComposeMergeProduct(entry, entry.ThreeWayHunks, picks, edits));
        }

        [TestMethod]
        public void EditOutsideAnyHunk_StillWins()
        {
            ElementDiff entry = OneConflictHunk(ChunkClassification.CONFLICT, out _);
            var edits = new Dictionary<int, string> { [0] = "A\r\n" }; // a ctx row

            Assert.AreEqual("A\r\nc1\r\ne\r\n", MergeProductComposer.ComposeMergeProduct(entry, null, edits));

            List<MergeLine> lines = MergeProductComposer.ComposeMergeProvenance(entry, entry.ThreeWayHunks, null, edits);
            Assert.AreEqual(MergeLineKind.User, lines[0].Kind);
        }

        // --- terminators (reconstruction invariant §4.8) ----------------------------------

        [TestMethod]
        public void MixedTerminators_ChosenSideCarriesItsOwn()
        {
            // r0 is Equal content-wise but CURRENT rewrote its line ending to LF; the hunk row
            // has a different terminator per side. The product must carry each chosen cell's own
            // terminator — never normalize.
            List<ThreeWayLineRow> rows = new List<ThreeWayLineRow>
            {
                Row("a\r\n", "a\n", "a\r\n", ThreeWayStatus.Equal),
                Row("b\r\n", "c\n", "d\r\n", ThreeWayStatus.Conflict),
            };
            List<ThreeWayHunk> hunks = new List<ThreeWayHunk> { H(1, 1) };
            ElementDiff entry = Entry(ChunkClassification.CONFLICT, rows, hunks);

            var pickCurrent = new Dictionary<string, HunkPick> { ["1-1"] = HunkPick.Current };
            Assert.AreEqual("a\nc\n", MergeProductComposer.ComposeMergeProduct(entry, hunks, pickCurrent, null),
                "ctx keeps CURRENT's terminator; the picked row carries its own");

            var pickNew = new Dictionary<string, HunkPick> { ["1-1"] = HunkPick.New };
            Assert.AreEqual("a\nd\r\n", MergeProductComposer.ComposeMergeProduct(entry, hunks, pickNew, null));
        }

        // --- degenerate inputs -------------------------------------------------------------

        [TestMethod]
        public void NoHunks_AllCtx_CurrentText()
        {
            List<ThreeWayLineRow> rows = new List<ThreeWayLineRow>
            {
                Row("a\r\n", "a\r\n", "a\r\n", ThreeWayStatus.Equal),
                Row("b", "b", "b", ThreeWayStatus.Equal),
            };
            ElementDiff entry = Entry(ChunkClassification.CONFLICT, rows);

            Assert.AreEqual("a\r\nb", MergeProductComposer.ComposeMergeProduct(entry, null, null));

            List<MergeLine> lines = MergeProductComposer.ComposeMergeProvenance(entry, entry.ThreeWayHunks, null, null);
            Assert.IsTrue(lines.All(l => l.Kind == MergeLineKind.Ctx));
        }

        [TestMethod]
        public void NonDecidableClass_IgnoresPicksAndEdits()
        {
            List<ThreeWayLineRow> rows = new List<ThreeWayLineRow>
            {
                Row("a\r\n", "a\r\n", "a\r\n", ThreeWayStatus.Equal),
                Row(null, null, "n1\r\n", ThreeWayStatus.AddedNew),
            };
            ElementDiff entry = Entry(ChunkClassification.ADDED, rows, new List<ThreeWayHunk> { H(1, 1) });

            var picks = new Dictionary<string, HunkPick> { ["1-1"] = HunkPick.Base };
            var edits = new Dictionary<int, string> { [0] = "X\r\n" };

            Assert.AreEqual("a\r\nn1\r\n", MergeProductComposer.ComposeMergeProduct(entry, entry.ThreeWayHunks, picks, edits),
                "picks/edits apply to CONFLICT / GENERATED_UPDATED only");
        }

        [TestMethod]
        public void EmptyOrNullInputs_ReturnEmpty()
        {
            ElementDiff empty = Entry(ChunkClassification.CONFLICT, new List<ThreeWayLineRow>());
            Assert.AreEqual("", MergeProductComposer.ComposeMergeProduct(empty, null, null));
            Assert.HasCount(0, MergeProductComposer.ComposeMergeProvenance(empty, null, null, null));

            Assert.AreEqual("", MergeProductComposer.ComposeMergeProduct(null!, null, null));
        }

        // --- key + default helpers ----------------------------------------------------------

        [TestMethod]
        public void HunkSpanKey_IsRowSpan_DefaultPick_FollowsClassification()
        {
            Assert.AreEqual("1-3", MergeProductComposer.HunkSpanKey(H(1, 3)));
            Assert.AreEqual(HunkPick.New, MergeProductComposer.DefaultPick(ChunkClassification.GENERATED_UPDATED));
            Assert.AreEqual(HunkPick.Current, MergeProductComposer.DefaultPick(ChunkClassification.CONFLICT));
        }
    }
}
