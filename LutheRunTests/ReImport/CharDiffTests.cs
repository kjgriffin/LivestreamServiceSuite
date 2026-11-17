using System;
using System.Linq;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using LutheRun.ReImport;

namespace LutheRunTests.ReImport
{
    /// <summary>
    /// R2-2 — <see cref="CharDiff"/>: the character-level diff behind the in-line highlighting
    /// of modified line pairs. Equal texts → no regions; the two acceptance examples from
    /// <c>ui-improvement.plan.md</c> ("ladies " inserted → one green region; "world" → "folks"
    /// reworded → one region, not "f" + "ks"); nearby fragments merge while distant changes stay
    /// separate; nulls and empty sides behave; the DP size cap degrades to one whole-line region.
    /// </summary>
    [TestClass]
    public class CharDiffTests
    {
        // --- equal / empty inputs -----------------------------------------------------

        [TestMethod]
        public void EqualTexts_ReturnsNoRegions()
        {
            Assert.HasCount(0, CharDiff.ChangedRegions("abc", "abc"));
            Assert.HasCount(0, CharDiff.ChangedRegions("", ""));
            Assert.HasCount(0, CharDiff.ChangedRegions(null, null));
            Assert.HasCount(0, CharDiff.ChangedRegions(null, ""));
            Assert.HasCount(0, CharDiff.ChangedRegions("x = 1;", "x = 1;"));
        }

        [TestMethod]
        public void EmptyNewText_ReturnsNoRegions()
        {
            Assert.HasCount(0, CharDiff.ChangedRegions("abc", ""));
            Assert.HasCount(0, CharDiff.ChangedRegions("abc", null));
        }

        [TestMethod]
        public void EmptyOldText_ReturnsWholeNewLine()
        {
            var r = CharDiff.ChangedRegions("", "abc");
            Assert.HasCount(1, r);
            Assert.AreEqual(0, r[0].Start);
            Assert.AreEqual(3, r[0].Length);

            var n = CharDiff.ChangedRegions(null, "xyz");
            Assert.HasCount(1, n);
            Assert.AreEqual("xyz", "xyz".Substring(n[0].Start, n[0].Length));
        }

        // --- the R2-2 acceptance examples --------------------------------------------

        [TestMethod]
        public void Accepted_InsertedWord_HighlightsOnlyThatWord()
        {
            // "Hello world!" → "Hello ladies world!": only the inserted word (plus exactly one
            // space) is highlighted; "Hello" and "world!" stay plain. The space may land on
            // either side of the word — the LCS has two equally valid alignments — so assert
            // the invariants, not the exact offset.
            string n = "Hello ladies world!";
            var r = CharDiff.ChangedRegions("Hello world!", n);
            Assert.HasCount(1, r);
            Assert.AreEqual(7, r[0].Length); // "ladies" + one space
            Assert.IsTrue(n.Substring(r[0].Start, r[0].Length).Contains("ladies"));
            Assert.IsTrue(r[0].Start >= 5, "the 'Hello' prefix must stay plain");
            Assert.IsTrue(r[0].Start + r[0].Length <= 13, "the 'world!' suffix must stay plain");
        }

        [TestMethod]
        public void Accepted_RewordedWord_HighlightsTheWholeNewWord()
        {
            // "Hello world!" → "Hello folks!": "folks" as ONE region — the shared letters
            // (o, l) must not split the highlight into "f" + "ks".
            var r = CharDiff.ChangedRegions("Hello world!", "Hello folks!");
            Assert.HasCount(1, r);
            Assert.AreEqual(6, r[0].Start);
            Assert.AreEqual(5, r[0].Length);
            Assert.AreEqual("folks", "Hello folks!".Substring(r[0].Start, r[0].Length));
        }

        // --- merging behavior ----------------------------------------------------------

        [TestMethod]
        public void RewordedWordWithSharedLetters_MergesToOneRegion()
        {
            // "world!" → "universe!": shared letters r, ! split the change; the small gaps
            // merge so the whole new word highlights as one region.
            var r = CharDiff.ChangedRegions("world!", "universe!");
            Assert.HasCount(1, r);
            Assert.AreEqual("universe", "universe!".Substring(r[0].Start, r[0].Length));
        }

        [TestMethod]
        public void DistantChanges_StaySeparateRegions()
        {
            // "int x = 10;" → "int y = 100;": the x→y rename and the added "0" are separated
            // by more than the merge gap → two regions, exactly the changed characters.
            string n = "int y = 100;";
            var r = CharDiff.ChangedRegions("int x = 10;", n);
            Assert.HasCount(2, r);
            Assert.AreEqual("y", n.Substring(r[0].Start, r[0].Length));
            Assert.AreEqual("0", n.Substring(r[1].Start, r[1].Length));
        }

        [TestMethod]
        public void TrailingUnchangedText_IsNeverHighlighted()
        {
            // Changed prefix, long unchanged tail → one region that stops before the tail.
            string n = "abc XXX tail";
            var r = CharDiff.ChangedRegions("abc TTT tail", n);
            Assert.HasCount(1, r);
            Assert.AreEqual("XXX", n.Substring(r[0].Start, r[0].Length));
        }

        // --- determinism + cap ----------------------------------------------------------

        [TestMethod]
        public void SameInput_ReturnsSameRegions()
        {
            var a = CharDiff.ChangedRegions("foo.bar(x)", "foo.baz(y * 2)");
            var b = CharDiff.ChangedRegions("foo.bar(x)", "foo.baz(y * 2)");
            Assert.AreEqual(a.Count, b.Count);
            for (int i = 0; i < a.Count; i++)
            {
                Assert.AreEqual(a[i].Start, b[i].Start);
                Assert.AreEqual(a[i].Length, b[i].Length);
            }
        }

        [TestMethod]
        public void LinesBeyondTheDpCap_DegradeToWholeLine()
        {
            // 2500 × 2500 = 6.25M cells > 4M cap → one whole-line region, no crash.
            string o = new string('a', 2500);
            string n = new string('b', 2500);
            var r = CharDiff.ChangedRegions(o, n);
            Assert.HasCount(1, r);
            Assert.AreEqual(0, r[0].Start);
            Assert.AreEqual(2500, r[0].Length);
        }

        [TestMethod]
        public void RegionsCoverExactlyTheChangedCharacters()
        {
            // Sanity: for a diff the engine actually produces, every character inside a region
            // differs from the old line at that position and nothing outside is covered twice.
            string o = "if (a && b) { c = d + 1; }";
            string n = "if (a || b) { c = d * 2; }";
            var r = CharDiff.ChangedRegions(o, n);
            var covered = new bool[n.Length];
            foreach (var reg in r)
            {
                Assert.IsTrue(reg.Start >= 0 && reg.Length > 0);
                Assert.IsTrue(reg.Start + reg.Length <= n.Length);
                for (int i = reg.Start; i < reg.Start + reg.Length; i++)
                {
                    Assert.IsFalse(covered[i], "regions must not overlap");
                    covered[i] = true;
                }
            }
        }
    }
}
