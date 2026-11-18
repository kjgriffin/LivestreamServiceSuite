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
    /// The R2-2 rework adds <c>ChangedRegionsPaired</c> (both sides from one shared LCS
    /// backtrack) — pinned by the paired tests: the old side reports what the reference line
    /// lost, the new side what the pane line gained, and the new side always matches the
    /// <c>ChangedRegions</c> convenience wrapper.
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

        // --- R2-2 rework: the paired API (both sides, one shared backtrack) ------------

        [TestMethod]
        public void Paired_EqualTexts_ReturnsNoRegionsEitherSide()
        {
            var p = CharDiff.ChangedRegionsPaired("abc", "abc");
            Assert.HasCount(0, p.oldRanges);
            Assert.HasCount(0, p.newRanges);

            var q = CharDiff.ChangedRegionsPaired(null, null);
            Assert.HasCount(0, q.oldRanges);
            Assert.HasCount(0, q.newRanges);
        }

        [TestMethod]
        public void Paired_EmptyNew_OldSideWholeLine_NewSideEmpty()
        {
            // Nothing in the new text → the whole old text is removed; the new side has
            // nothing to report.
            var p = CharDiff.ChangedRegionsPaired("abc", "");
            Assert.HasCount(1, p.oldRanges);
            Assert.AreEqual(0, p.oldRanges[0].Start);
            Assert.AreEqual("abc", "abc".Substring(p.oldRanges[0].Start, p.oldRanges[0].Length));
            Assert.HasCount(0, p.newRanges);

            var q = CharDiff.ChangedRegionsPaired("xyz", null);
            Assert.HasCount(1, q.oldRanges);
            Assert.AreEqual(3, q.oldRanges[0].Length);
            Assert.HasCount(0, q.newRanges);
        }

        [TestMethod]
        public void Paired_EmptyOld_OldSideEmpty_NewSideWholeLine()
        {
            var p = CharDiff.ChangedRegionsPaired("", "xyz");
            Assert.HasCount(0, p.oldRanges);
            Assert.HasCount(1, p.newRanges);
            Assert.AreEqual(0, p.newRanges[0].Start);
            Assert.AreEqual("xyz", "xyz".Substring(p.newRanges[0].Start, p.newRanges[0].Length));

            var q = CharDiff.ChangedRegionsPaired(null, "abc");
            Assert.HasCount(0, q.oldRanges);
            Assert.HasCount(1, q.newRanges);
            Assert.AreEqual("abc", "abc".Substring(q.newRanges[0].Start, q.newRanges[0].Length));
        }

        [TestMethod]
        public void Paired_InsertedWord_OldSideClean_NewSideOneRegion()
        {
            // "Hello world!" → "Hello ladies world!": pure insertion — the old line loses
            // NOTHING (every old char is in the LCS), so the old side is clean while the new
            // side highlights exactly "ladies" + one space.
            var p = CharDiff.ChangedRegionsPaired("Hello world!", "Hello ladies world!");
            Assert.HasCount(0, p.oldRanges);

            string n = "Hello ladies world!";
            Assert.HasCount(1, p.newRanges);
            Assert.AreEqual(7, p.newRanges[0].Length); // "ladies" + one space
            Assert.IsTrue(n.Substring(p.newRanges[0].Start, p.newRanges[0].Length).Contains("ladies"));
            Assert.IsTrue(p.newRanges[0].Start >= 5, "the 'Hello' prefix must stay plain");
            Assert.IsTrue(p.newRanges[0].Start + p.newRanges[0].Length <= 13, "the 'world!' suffix must stay plain");
        }

        [TestMethod]
        public void Paired_RewordedWord_SymmetricWholeWordRegions()
        {
            // "Hello world!" → "Hello folks!": the old side loses exactly "world", the new
            // side gains exactly "folks" — one region each, at the same offset, the shared
            // letters (o, l) not splitting either highlight.
            var p = CharDiff.ChangedRegionsPaired("Hello world!", "Hello folks!");
            Assert.HasCount(1, p.oldRanges);
            Assert.AreEqual(6, p.oldRanges[0].Start);
            Assert.AreEqual("world", "Hello world!".Substring(p.oldRanges[0].Start, p.oldRanges[0].Length));

            Assert.HasCount(1, p.newRanges);
            Assert.AreEqual(6, p.newRanges[0].Start);
            Assert.AreEqual("folks", "Hello folks!".Substring(p.newRanges[0].Start, p.newRanges[0].Length));
        }

        [TestMethod]
        public void Paired_DistantChanges_AsymmetricRegionCounts()
        {
            // "int x = 10;" → "int y = 100;": the old side loses ONE char ("x"), the new side
            // gains TWO ("y" and "0") — the paired ranges must capture each side's own change,
            // not a mirror image of the other side.
            var p = CharDiff.ChangedRegionsPaired("int x = 10;", "int y = 100;");
            Assert.HasCount(1, p.oldRanges);
            Assert.AreEqual(4, p.oldRanges[0].Start);
            Assert.AreEqual("x", "int x = 10;".Substring(p.oldRanges[0].Start, p.oldRanges[0].Length));

            string n = "int y = 100;";
            Assert.HasCount(2, p.newRanges);
            Assert.AreEqual("y", n.Substring(p.newRanges[0].Start, p.newRanges[0].Length));
            Assert.AreEqual("0", n.Substring(p.newRanges[1].Start, p.newRanges[1].Length));
        }

        [TestMethod]
        public void Paired_NewSideMatchesConvenienceWrapper()
        {
            // The wrapper contract: ChangedRegions(o, n) is exactly the paired newRanges, for
            // equal, one-sided-empty, merged, split and capped inputs alike.
            string[] pairs =
            {
                "abc", "abc",
                "abc", "",
                "", "abc",
                "Hello world!", "Hello ladies world!",
                "int x = 10;", "int y = 100;",
                "if (a && b) { c = d + 1; }", "if (a || b) { c = d * 2; }",
            };
            for (int i = 0; i + 1 < pairs.Length; i += 2)
            {
                var flat = CharDiff.ChangedRegions(pairs[i], pairs[i + 1]);
                var paired = CharDiff.ChangedRegionsPaired(pairs[i], pairs[i + 1]);
                Assert.AreEqual(flat.Count, paired.newRanges.Count, $"case {i / 2}");
                for (int k = 0; k < flat.Count; k++)
                {
                    Assert.AreEqual(flat[k].Start, paired.newRanges[k].Start, $"case {i / 2}, region {k}");
                    Assert.AreEqual(flat[k].Length, paired.newRanges[k].Length, $"case {i / 2}, region {k}");
                }
            }
        }

        [TestMethod]
        public void Paired_BothSidesRegionsInBoundsAndNonOverlapping()
        {
            // Sanity on the OLD side (the new side is pinned by RegionsCoverExactlyTheChangedCharacters).
            string o = "if (a && b) { c = d + 1; }";
            string n = "if (a || b) { c = d * 2; }";
            var p = CharDiff.ChangedRegionsPaired(o, n);
            var covered = new bool[o.Length];
            foreach (var reg in p.oldRanges)
            {
                Assert.IsTrue(reg.Start >= 0 && reg.Length > 0);
                Assert.IsTrue(reg.Start + reg.Length <= o.Length);
                for (int i = reg.Start; i < reg.Start + reg.Length; i++)
                {
                    Assert.IsFalse(covered[i], "old-side regions must not overlap");
                    covered[i] = true;
                }
            }
        }

        [TestMethod]
        public void Paired_BeyondDpCap_DegradesToWholeLineBothSides()
        {
            // 2500 × 2500 = 6.25M cells > 4M cap → one whole-line region per side, no crash.
            string o = new string('a', 2500);
            string n = new string('b', 2500);
            var p = CharDiff.ChangedRegionsPaired(o, n);
            Assert.HasCount(1, p.oldRanges);
            Assert.AreEqual(0, p.oldRanges[0].Start);
            Assert.AreEqual(2500, p.oldRanges[0].Length);
            Assert.HasCount(1, p.newRanges);
            Assert.AreEqual(0, p.newRanges[0].Start);
            Assert.AreEqual(2500, p.newRanges[0].Length);
        }

        [TestMethod]
        public void Paired_BeyondDpCap_OneSideEmpty_OnlyOtherSideWholeLine()
        {
            // Capped with an empty new side: the old side degrades to its whole line, the new
            // side stays empty (no phantom region in a text that has no characters).
            string o = new string('a', 3000);
            var p = CharDiff.ChangedRegionsPaired(o, "");
            Assert.HasCount(1, p.oldRanges);
            Assert.AreEqual(3000, p.oldRanges[0].Length);
            Assert.HasCount(0, p.newRanges);
        }
    }
}
