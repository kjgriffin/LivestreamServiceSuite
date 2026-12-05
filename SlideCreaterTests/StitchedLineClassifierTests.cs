using System;
using System.Collections.Generic;
using System.Linq;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using SixLabors.ImageSharp;

using Xenon.Compiler;
using Xenon.Compiler.AST;

namespace SlideCreaterTests
{
    /// <summary>
    /// fix-import-image-sizes-v2.plan.md RW-7c — the pluggable line classifier (RW-4d):
    /// RelativeHeightLineClassifier (new default, resolution-invariant), AbsoluteThresholdLineClassifier
    /// (v1 behavior-pinned), and the Compile-time selection precedence.
    /// </summary>
    [TestClass]
    public class StitchedLineClassifierTests
    {
        // --- helpers ---------------------------------------------------------------------

        static Size S(int w, int h) => new Size(w, h);

        static List<StitchedLineKind> Classify(IStitchedLineClassifier c, params (int W, int H)[] sizes)
        {
            var list = new List<SixLabors.ImageSharp.Size>();
            foreach (var t in sizes)
            {
                list.Add(S(t.W, t.H));
            }
            return c.Classify(list).ToList();
        }

        /// <summary>Drive XenonASTStitchedHymn.Compile over a minimal synthetic source — the same tokenization path
        /// the real compiler uses (StripComments → StripPreProc → Tokenize), then consume the command keyword.</summary>
        static XenonASTStitchedHymn Compile(string argsAndBody)
        {
            string src = "#stitchedimage" + argsAndBody;
            var logger = new XenonErrorLogger();
            var lexer = new Lexer(logger);
            List<(string blocktext, int blockstart)> blocks = lexer.StripComments(src);
            blocks = lexer.StripPreProc(blocks, new HashSet<string>());
            lexer.Tokenize(blocks);
            lexer.ClearInspectionState();
            lexer.GobbleandLog("#");
            lexer.GobbleandLog("stitchedimage");
            return (XenonASTStitchedHymn)new XenonASTStitchedHymn().Compile(lexer, logger, null);
        }

        // --- RelativeHeightLineClassifier -------------------------------------------------

        [TestMethod]
        public void ClearBimodality_FourWordsThreeMusics()
        {
            var c = new RelativeHeightLineClassifier();
            // interleaved on purpose — classification must map back to input order
            var kinds = Classify(c, (480, 13), (480, 50), (480, 13), (480, 50), (480, 13), (480, 50), (480, 13));
            CollectionAssert.AreEqual(
                new[] { StitchedLineKind.Word, StitchedLineKind.Music, StitchedLineKind.Word, StitchedLineKind.Music, StitchedLineKind.Word, StitchedLineKind.Music, StitchedLineKind.Word },
                kinds);
        }

        [TestMethod]
        public void MultiCluster_SplitAtLargestMargin()
        {
            var c = new RelativeHeightLineClassifier();
            // plan fixture: 4×13h + 3×50h + 2×90h — margins are 50/13 ≈ 3.85 (k=4) and 90/50 = 1.8 (< ratio);
            // the boundary with the largest margin that reaches minSplitRatio wins → four Words, five Musics.
            var kinds = Classify(c,
                (480, 13), (480, 13), (480, 13), (480, 13),
                (480, 50), (480, 50), (480, 50),
                (480, 90), (480, 90));
            CollectionAssert.AreEqual(
                new[] { StitchedLineKind.Word, StitchedLineKind.Word, StitchedLineKind.Word, StitchedLineKind.Word,
                        StitchedLineKind.Music, StitchedLineKind.Music, StitchedLineKind.Music,
                        StitchedLineKind.Music, StitchedLineKind.Music },
                kinds);

            // and when two boundaries both reach the ratio, the LARGER margin wins (not the first):
            var c2 = new RelativeHeightLineClassifier();
            var k2 = Classify(c2, (480, 8), (480, 24), (480, 120)); // margins: 3.0 then 5.0 → split at k=2 — the first two sorted lines are words
            CollectionAssert.AreEqual(
                new[] { StitchedLineKind.Word, StitchedLineKind.Word, StitchedLineKind.Music },
                k2);
        }

        [TestMethod]
        public void TieOnMargin_SmallestKWins()
        {
            var c = new RelativeHeightLineClassifier(); // default minSplitRatio 2.0 — both margins are exactly 2.0
            var kinds = Classify(c, (480, 10), (480, 20), (480, 40));
            CollectionAssert.AreEqual(
                new[] { StitchedLineKind.Word, StitchedLineKind.Music, StitchedLineKind.Music },
                kinds); // smallest k wins the tie — deterministic
        }

        [TestMethod]
        public void NoBimodality_AllUnconfident_NeverThrows()
        {
            var c = new RelativeHeightLineClassifier();
            // all-equal heights → every margin is 1.0 < 2.0 → nothing collates, everything unconfident
            var kinds = Classify(c, (480, 30), (480, 30), (480, 30), (480, 30), (480, 30));
            CollectionAssert.AreEqual(Enumerable.Repeat(StitchedLineKind.Unconfident, 5).ToArray(), kinds.ToArray());

            // and near-equal heights that never reach the ratio:
            var k2 = Classify(c, (480, 30), (480, 31), (480, 32));
            CollectionAssert.AreEqual(Enumerable.Repeat(StitchedLineKind.Unconfident, 3).ToArray(), k2.ToArray());
        }

        [TestMethod]
        public void NLessThanTwo_DelegatesToAbsoluteThresholds()
        {
            // single-line elements have no siblings to compare — v1's absolute thresholds apply exactly.
            var c = new RelativeHeightLineClassifier();
            Assert.AreEqual(StitchedLineKind.Word, Classify(c, (480, 13))[0]);   // < 45 → Word
            Assert.AreEqual(StitchedLineKind.Unconfident, Classify(c, (480, 50))[0]); // in the gap → Unconfident
            Assert.AreEqual(StitchedLineKind.Music, Classify(c, (480, 100))[0]);   // > 95 → Music

            var empty = c.Classify(new List<SixLabors.ImageSharp.Size>());
            Assert.AreEqual(0, empty.Count);

            // the fallback carries the node's configured thresholds:
            var custom = new RelativeHeightLineClassifier(
                new AbsoluteThresholdLineClassifier { MinMusicHeight = 200, MaxWordHeight = 10 }, 2.0);
            Assert.AreEqual(StitchedLineKind.Word, Classify(custom, (480, 5))[0]);    // < 10 → Word under custom thresholds
            Assert.AreEqual(StitchedLineKind.Unconfident, Classify(custom, (480, 50))[0]);
        }

        [TestMethod]
        public void ZeroWidthInput_Guarded()
        {
            var c = new RelativeHeightLineClassifier();
            // zero-width input must never throw or produce NaN — it classifies by height ratio as if width were 1.
            var kinds = Classify(c, (0, 13), (0, 50));
            CollectionAssert.AreEqual(
                new[] { StitchedLineKind.Word, StitchedLineKind.Music },
                kinds);

            // degenerate all-zero sizes: no finite margin computable → all Unconfident, still never throws.
            var k2 = Classify(c, (0, 0), (0, 0), (480, 50));
            CollectionAssert.AreEqual(Enumerable.Repeat(StitchedLineKind.Unconfident, 3).ToArray(), k2.ToArray());
        }

        [TestMethod]
        public void LargeInput_PerformanceSanity()
        {
            var c = new RelativeHeightLineClassifier();
            int n = 10_000;
            var sizes = new List<SixLabors.ImageSharp.Size>(n);
            for (int i = 0; i < n; i++)
            {
                sizes.Add(i % 2 == 0 ? S(480, 13) : S(480, 50)); // interleaved bimodality at scale
            }

            var sw = System.Diagnostics.Stopwatch.StartNew();
            var kinds = c.Classify(sizes);
            sw.Stop();

            Assert.AreEqual(n, kinds.Count);
            int words = 0;
            for (int i = 0; i < n; i++)
            {
                if (kinds[i] == StitchedLineKind.Word) words++;
            }
            Assert.AreEqual(n / 2, words);
            Assert.IsTrue(sw.ElapsedMilliseconds < 10_000, $"10k lines took {sw.ElapsedMilliseconds}ms — classifier is not O(n log n)");
        }

        // --- AbsoluteThresholdLineClassifier -----------------------------------------------

        [TestMethod]
        public void PinsV1_ExactBoundaries()
        {
            var c = new AbsoluteThresholdLineClassifier(); // defaults 95/45, behavior-pinned to v1
            Assert.AreEqual(StitchedLineKind.Word, Classify(c, (480, 44))[0]);      // < 45 → Word
            Assert.AreEqual(StitchedLineKind.Unconfident, Classify(c, (480, 45))[0]); // == 45 → Unconfident (not <)
            Assert.AreEqual(StitchedLineKind.Unconfident, Classify(c, (480, 46))[0]);
            Assert.AreEqual(StitchedLineKind.Unconfident, Classify(c, (480, 94))[0]); // == 95 boundary: not >
            Assert.AreEqual(StitchedLineKind.Unconfident, Classify(c, (480, 95))[0]);
            Assert.AreEqual(StitchedLineKind.Music, Classify(c, (480, 96))[0]);     // > 95 → Music
        }

        [TestMethod]
        public void CustomThresholds()
        {
            var c = new AbsoluteThresholdLineClassifier { MinMusicHeight = 100, MaxWordHeight = 20 };
            Assert.AreEqual(StitchedLineKind.Unconfident, Classify(c, (480, 100))[0]); // == 100 → not >
            Assert.AreEqual(StitchedLineKind.Music, Classify(c, (480, 101))[0]);
            Assert.AreEqual(StitchedLineKind.Unconfident, Classify(c, (480, 20))[0]);  // == 20 → not <
            Assert.AreEqual(StitchedLineKind.Word, Classify(c, (480, 19))[0]);
        }

        // --- selection precedence (through Compile) -------------------------------------

        [TestMethod]
        public void NoParams_DefaultsToRelativeClassifier()
        {
            var node = Compile("(\"T\", \"Hymn\", \"123\", \"c\") {\r\nline.png;\r\n}\r\n");
            Assert.IsInstanceOfType<RelativeHeightLineClassifier>(node.Classifier);
        }

        [TestMethod]
        public void LegacyNumericParam_ImpliesAbsoluteClassifier()
        {
            var node = Compile("(\"T\", \"Hymn\", \"123\", \"c\") (minMusicHeight=95) {\r\nline.png;\r\n}\r\n");
            var abs = Assert.IsInstanceOfType<AbsoluteThresholdLineClassifier>(node.Classifier);
            Assert.AreEqual(95, abs.MinMusicHeight);
            Assert.AreEqual(45, abs.MaxWordHeight); // untouched default

            var node2 = Compile("(\"T\", \"Hymn\", \"123\", \"c\") (maxWordHeight=40) {\r\nline.png;\r\n}\r\n");
            var abs2 = Assert.IsInstanceOfType<AbsoluteThresholdLineClassifier>(node2.Classifier);
            Assert.AreEqual(95, abs2.MinMusicHeight); // untouched default
            Assert.AreEqual(40, abs2.MaxWordHeight);
        }

        [TestMethod]
        public void ExplicitRelative_OverridesLegacyParamImplication()
        {
            var node = Compile("(\"T\", \"Hymn\", \"123\", \"c\") (minMusicHeight=95,lineClassifier=relative) {\r\nline.png;\r\n}\r\n");
            Assert.IsInstanceOfType<RelativeHeightLineClassifier>(node.Classifier);
        }

        [TestMethod]
        public void ExplicitAbsolute_WithoutLegacyParams()
        {
            var node = Compile("(\"T\", \"Hymn\", \"123\", \"c\") (lineClassifier=absolute) {\r\nline.png;\r\n}\r\n");
            var abs = Assert.IsInstanceOfType<AbsoluteThresholdLineClassifier>(node.Classifier);
            Assert.AreEqual(95, abs.MinMusicHeight); // defaults
            Assert.AreEqual(45, abs.MaxWordHeight);
        }

        [TestMethod]
        public void MalformedMinSplitRatio_IgnoredSafely()
        {
            var node = Compile("(\"T\", \"Hymn\", \"123\", \"c\") (minSplitRatio=abc) {\r\nline.png;\r\n}\r\n");
            var rel = Assert.IsInstanceOfType<RelativeHeightLineClassifier>(node.Classifier);
            Assert.AreEqual(2.0, rel.MinSplitRatio); // default kept — malformed value ignored

            var node2 = Compile("(\"T\", \"Hymn\", \"123\", \"c\") (minSplitRatio=) {\r\nline.png;\r\n}\r\n");
            var rel2 = Assert.IsInstanceOfType<RelativeHeightLineClassifier>(node2.Classifier);
            Assert.AreEqual(2.0, rel2.MinSplitRatio); // empty value ignored too
        }

        [TestMethod]
        public void ValidMinSplitRatio_IsHonored()
        {
            var node = Compile("(\"T\", \"Hymn\", \"123\", \"c\") (minSplitRatio=3.5) {\r\nline.png;\r\n}\r\n");
            var rel = Assert.IsInstanceOfType<RelativeHeightLineClassifier>(node.Classifier);
            Assert.AreEqual(3.5, rel.MinSplitRatio);
        }
    }
}
