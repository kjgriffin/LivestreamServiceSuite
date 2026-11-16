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
    }
}
