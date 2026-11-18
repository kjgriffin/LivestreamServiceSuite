using System;
using System.Linq;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using LutheRun.ReImport;

namespace LutheRunTests.ReImport
{
    /// <summary>
    /// W3.2 — <see cref="LineDiff"/>: the line-level diff utility (plan §D5). Equal texts → no
    /// hunks; line-ending-only rewrites diff as equal; hunk text is a byte-exact slice of each
    /// side (original terminators preserved); change runs closer than the context window merge
    /// into one hunk while distant runs stay separate; the DP size cap degrades to a single
    /// whole-body hunk; a negative context throws.
    /// </summary>
    [TestClass]
    public class LineDiffTests
    {
        // --- equal texts → no hunks ---------------------------------------------------

        [TestMethod]
        public void EqualTexts_ReturnsEmpty()
        {
            Assert.HasCount(0, LineDiff.Diff("a\nb\nc", "a\nb\nc"));
            Assert.HasCount(0, LineDiff.Diff("", ""));
            Assert.HasCount(0, LineDiff.Diff(null, null));
            Assert.HasCount(0, LineDiff.Diff(null, ""));
        }

        [TestMethod]
        public void LineEndingOnlyRewrite_DiffsEqual()
        {
            // Line equality ignores the terminator — a CRLF/LF/CR-only rewrite has no changes.
            Assert.HasCount(0, LineDiff.Diff("a\r\nb\r\nc", "a\nb\nc"));
            Assert.HasCount(0, LineDiff.Diff("a\rb", "a\nb"));
            Assert.HasCount(0, LineDiff.Diff("a\nb", "a\rb"));
        }

        // --- hunk shape ----------------------------------------------------------------

        [TestMethod]
        public void ContextZero_HunkContainsOnlyChangedLines()
        {
            System.Collections.Generic.List<Hunk> hunks = LineDiff.Diff("a\nx\nb", "a\ny\nb", 0);

            Assert.HasCount(1, hunks);
            Hunk h = hunks[0];
            Assert.IsTrue(h.IsChange);
            Assert.AreEqual(0, h.CurrentStartLine, "the hunk opens with the THEIRS insertion — no OURS line at its start");
            Assert.AreEqual(2, h.NewStartLine, "the replaced THEIRS line is line 2");
            Assert.AreEqual(1, h.CurrentLineCount);
            Assert.AreEqual(1, h.NewLineCount);
            Assert.AreEqual("x\n", h.CurrentText, "hunk text keeps the line's own terminator");
            Assert.AreEqual("y\n", h.NewText);
        }

        [TestMethod]
        public void ChangeRuns_CloserThanContextWindow_MergeIntoOneHunk()
        {
            // One separating context line (a, b = 2 lines) is inside 1 + 1 → the runs merge.
            System.Collections.Generic.List<Hunk> hunks = LineDiff.Diff("x\na\nb\ny", "x2\na\nb\ny2", 1);

            Assert.HasCount(1, hunks);
            Hunk h = hunks[0];
            Assert.IsTrue(h.IsChange);
            Assert.AreEqual(0, h.CurrentStartLine, "the merged hunk opens with the first run's THEIRS insertion");
            Assert.AreEqual(1, h.NewStartLine);
            Assert.AreEqual(4, h.CurrentLineCount);
            Assert.AreEqual(4, h.NewLineCount);
            Assert.AreEqual("x\na\nb\ny", h.CurrentText);
            Assert.AreEqual("x2\na\nb\ny2", h.NewText);
        }

        [TestMethod]
        public void ChangeRuns_FartherThanContextWindow_StaySeparateHunks()
        {
            // Four separating lines (a..d) are wider than 1 + 1 → two hunks.
            System.Collections.Generic.List<Hunk> hunks = LineDiff.Diff("x\na\nb\nc\nd\ny", "x2\na\nb\nc\nd\ny2", 1);

            Assert.HasCount(2, hunks);

            Hunk h1 = hunks[0];
            Assert.AreEqual(0, h1.CurrentStartLine, "the hunk opens with the THEIRS insertion");
            Assert.AreEqual(1, h1.NewStartLine);
            Assert.AreEqual(2, h1.CurrentLineCount);
            Assert.AreEqual(2, h1.NewLineCount);
            Assert.AreEqual("x\na\n", h1.CurrentText);
            Assert.AreEqual("x2\na\n", h1.NewText);

            Hunk h2 = hunks[1];
            Assert.AreEqual(5, h2.CurrentStartLine);
            Assert.AreEqual(5, h2.NewStartLine);
            Assert.AreEqual(2, h2.CurrentLineCount);
            Assert.AreEqual(2, h2.NewLineCount);
            Assert.AreEqual("d\ny", h2.CurrentText);
            Assert.AreEqual("d\ny2", h2.NewText);
        }

        [TestMethod]
        public void DefaultContext_SeparatesRunsSixOrMoreLinesApart()
        {
            // Seven separating lines exceed the 3 + 3 default windows → two hunks.
            string o = "x\n1\n2\n3\n4\n5\n6\n7\ny";
            string n = "x2\n1\n2\n3\n4\n5\n6\n7\ny2";

            System.Collections.Generic.List<Hunk> hunks = LineDiff.Diff(o, n);

            Assert.HasCount(2, hunks);
            Assert.AreEqual("x\n1\n2\n3\n", hunks[0].CurrentText);
            Assert.AreEqual("x2\n1\n2\n3\n", hunks[0].NewText);
            Assert.AreEqual("5\n6\n7\ny", hunks[1].CurrentText);
            Assert.AreEqual("5\n6\n7\ny2", hunks[1].NewText);
        }

        // --- byte-exact text per side ----------------------------------------------------

        [TestMethod]
        public void HunkText_PreservesEachSidesOriginalTerminators()
        {
            System.Collections.Generic.List<Hunk> hunks = LineDiff.Diff("a\r\nx\r\nb", "a\ny\nb");

            Assert.HasCount(1, hunks);
            Hunk h = hunks[0];
            Assert.AreEqual(1, h.CurrentStartLine);
            Assert.AreEqual(1, h.NewStartLine);
            Assert.AreEqual(3, h.CurrentLineCount);
            Assert.AreEqual(3, h.NewLineCount);
            Assert.AreEqual("a\r\nx\r\nb", h.CurrentText, "the OURS side keeps its CRLF bytes");
            Assert.AreEqual("a\ny\nb", h.NewText, "the THEIRS side keeps its LF bytes");
        }

        [TestMethod]
        public void InsertionAtStart_CurrentStartLineZero()
        {
            System.Collections.Generic.List<Hunk> hunks = LineDiff.Diff("b", "a\nb");

            Assert.HasCount(1, hunks);
            Hunk h = hunks[0];
            Assert.AreEqual(0, h.CurrentStartLine, "no OURS line at the hunk's start");
            Assert.AreEqual(1, h.NewStartLine);
            Assert.AreEqual(1, h.CurrentLineCount);
            Assert.AreEqual(2, h.NewLineCount);
            Assert.AreEqual("b", h.CurrentText);
            Assert.AreEqual("a\nb", h.NewText);
        }

        [TestMethod]
        public void DeletionAtStart_NewStartLineZero()
        {
            System.Collections.Generic.List<Hunk> hunks = LineDiff.Diff("a\nb", "b");

            Assert.HasCount(1, hunks);
            Hunk h = hunks[0];
            Assert.AreEqual(1, h.CurrentStartLine);
            Assert.AreEqual(0, h.NewStartLine, "no THEIRS line at the hunk's start");
            Assert.AreEqual(2, h.CurrentLineCount);
            Assert.AreEqual(1, h.NewLineCount);
            Assert.AreEqual("a\nb", h.CurrentText);
            Assert.AreEqual("b", h.NewText);
        }

        // --- degenerate / safety ---------------------------------------------------------

        [TestMethod]
        public void NegativeContext_Throws()
        {
            Assert.Throws<ArgumentOutOfRangeException>(() => LineDiff.Diff("a", "b", -1));
        }

        [TestMethod]
        public void LargeInput_DegradesToSingleWholeBodyHunk()
        {
            // 2001 x 2001 line cells = 4,004,001 > MaxDpCells → degraded mode.
            string o = string.Join("\n", Enumerable.Range(0, 2001).Select(i => "o" + i));
            string n = string.Join("\n", Enumerable.Range(0, 2001).Select(i => "n" + i));

            System.Collections.Generic.List<Hunk> hunks = LineDiff.Diff(o, n);

            Assert.HasCount(1, hunks);
            Hunk h = hunks[0];
            Assert.IsTrue(h.IsChange);
            Assert.AreEqual(1, h.CurrentStartLine);
            Assert.AreEqual(1, h.NewStartLine);
            Assert.AreEqual(2001, h.CurrentLineCount);
            Assert.AreEqual(2001, h.NewLineCount);
            Assert.AreEqual(o, h.CurrentText, "degraded mode returns the whole body verbatim");
            Assert.AreEqual(n, h.NewText);
        }

        // --- R2-4: MapLines (whole-file scroll-sync line correspondence) -----------------

        [TestMethod]
        public void MapLines_IdenticalTexts_IdentityMap()
        {
            CollectionAssert.AreEqual(new[] { 0, 1, 2 }, LineDiff.MapLines("a\nb\nc", "a\nb\nc"));
            CollectionAssert.AreEqual(new[] { 0, 1 }, LineDiff.MapLines("x\ny", "x\r\ny"));
            CollectionAssert.AreEqual(new[] { 0 }, LineDiff.MapLines("", ""));
        }

        [TestMethod]
        public void MapLines_InsertionOnOtherSide_EqualLinesMapPastIt()
        {
            // B gained a line between a and b: a → 0, b → 2.
            CollectionAssert.AreEqual(new[] { 0, 2 }, LineDiff.MapLines("a\nb", "a\nx\nb"));
            // The insertion at the top shifts everything: a → 1, b → 2.
            CollectionAssert.AreEqual(new[] { 1, 2 }, LineDiff.MapLines("a\nb", "x\na\nb"));
            // The insertion at the end does not shift: a → 0, b → 1.
            CollectionAssert.AreEqual(new[] { 0, 1 }, LineDiff.MapLines("a\nb", "a\nb\nx"));
        }

        [TestMethod]
        public void MapLines_DeletionOnThisSide_ClampsToNearestCounterpart()
        {
            // x has no counterpart in B: it clamps to the nearest mapped line.
            int[] map = LineDiff.MapLines("a\nx\nb", "a\nb");
            Assert.AreEqual(0, map[0], "a → 0");
            Assert.AreEqual(1, map[2], "b → 1");
            Assert.IsTrue(map[1] >= 0 && map[1] <= 1, "the deleted line clamps into B's range");
            Assert.IsTrue(map[0] <= map[1] && map[1] <= map[2], "the map stays monotonic");

            // A deletion before the first equal pair clamps to the first counterpart.
            int[] head = LineDiff.MapLines("x\na\nb", "a\nb");
            Assert.AreEqual(0, head[0], "the head deletion clamps to the first counterpart");
            Assert.AreEqual(0, head[1]);
            Assert.AreEqual(1, head[2]);
        }

        [TestMethod]
        public void MapLines_NoCommonLines_ClampsIntoRange()
        {
            int[] map = LineDiff.MapLines("p\nq", "x\ny");
            Assert.AreEqual(2, map.Length);
            for (int i = 0; i < map.Length; i++)
            {
                Assert.IsTrue(map[i] >= 0 && map[i] <= 1, "every entry clamps into B's line count");
            }
        }

        [TestMethod]
        public void MapLines_MixedChanges_StayMonotonicAndClamped()
        {
            string a = "k1\na\nx1\nb\nc\nx2\nd";
            string b = "k1\nb\ny1\nc\nd\ny2";

            int[] map = LineDiff.MapLines(a, b);

            Assert.AreEqual(b.Split('\n').Length, 6);
            for (int i = 0; i < map.Length; i++)
            {
                Assert.IsTrue(map[i] >= 0 && map[i] <= 5, "every entry clamps into B's line count");
                if (i > 0)
                {
                    Assert.IsTrue(map[i] >= map[i - 1], "the map stays monotonic");
                }
            }

            Assert.AreEqual(0, map[0], "k1 → k1");
            Assert.AreEqual(1, map[3], "b → b");
            Assert.AreEqual(3, map[4], "c → c");
            Assert.AreEqual(4, map[6], "d → d");
        }

        [TestMethod]
        public void MapLines_BothDirections_AgreeOnEqualLines()
        {
            string a = "a\nx\nb\nc";
            string b = "a\nb\nc\ny";

            int[] aToB = LineDiff.MapLines(a, b);
            int[] bToA = LineDiff.MapLines(b, a);

            // a = a,x,b,c (indices 0..3); b = a,b,c,y (indices 0..3).
            // a's x is an insertion (maps by carry-forward); b's y likewise.
            Assert.AreEqual(0, aToB[0], "a's a → b's a");
            Assert.AreEqual(1, aToB[2], "a's b → b's b");
            Assert.AreEqual(2, aToB[3], "a's c → b's c");
            Assert.AreEqual(0, bToA[0], "b's a → a's a");
            Assert.AreEqual(2, bToA[1], "b's b → a's b (index 2 in a)");
            Assert.AreEqual(3, bToA[2], "b's c → a's c (index 3 in a)");
        }

        [TestMethod]
        public void MapLines_NullAndEmptyTexts_ClampToSingleLine()
        {
            int[] fromNull = LineDiff.MapLines(null, "x\ny");
            Assert.AreEqual(1, fromNull.Length);
            Assert.IsTrue(fromNull[0] >= 0 && fromNull[0] <= 1);

            int[] intoNull = LineDiff.MapLines("a\nb", null);
            Assert.AreEqual(2, intoNull.Length);
            for (int i = 0; i < intoNull.Length; i++)
            {
                Assert.AreEqual(0, intoNull[i], "the empty side has one line — everything clamps to it");
            }
        }

        [TestMethod]
        public void MapLines_PastDpCap_DegradesToProportionalMap()
        {
            // 2001 x 4002 line cells = 8,008,002 > MaxDpCells → proportional mode
            // (i · (M-1) / (N-1)), so line i of A maps to ~2i in B.
            string a = string.Join("\n", Enumerable.Range(0, 2001).Select(i => "a" + i));
            string b = string.Join("\n", Enumerable.Range(0, 4002).Select(i => "b" + i));

            int[] map = LineDiff.MapLines(a, b);

            Assert.AreEqual(2001, map.Length);
            Assert.AreEqual(0, map[0]);
            Assert.AreEqual(4001, map[2000], "the last line maps to B's last line");
            Assert.AreEqual(2000, map[1000], "the midpoint maps proportionally");
        }
    }
}
