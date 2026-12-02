using System.Collections.Generic;
using System.Linq;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using LutheRun.ReImport;

namespace LutheRunTests.ReImport
{
    /// <summary>
    /// W3.1 — <see cref="ChunkAligner"/>: BASE × THEIRS identity alignment (plan §D2) —
    /// exact fingerprint match → same-type + text-similarity ≥ 0.7 fuzzy match (flagged
    /// <c>identityGuess</c>) → ADDED / REMOVED candidates. Pairs are order-preserving (LCS),
    /// in THEIRS document order.
    /// </summary>
    [TestClass]
    public class ChunkAlignerTests
    {
        // --- helpers ---------------------------------------------------------------

        static ImportChunk El(string id, string src, string type, string body)
        {
            return new ImportChunk
            {
                Id = id,
                SourceFingerprint = src,
                Type = type,
                XenonCode = body,
                Marked = true,
            };
        }

        static ImportChunk Sys(string id, string body)
        {
            return new ImportChunk { Id = id, XenonCode = body, Marked = true };
        }

        static ImportChunk Unmarked(string body)
        {
            return new ImportChunk { XenonCode = body, Marked = false };
        }

        // 16-hex (64-bit) fingerprint prefixes — collision-safe distinct values.
        const string SrcA = "a1b2c3d4e5f60718";
        const string SrcB = "b2c3d4e5f6071829";
        const string SrcC = "c3d4e5f60718293a";
        const string SrcN = "d4e5f60718293a4b";

        const string TypeHymn = "LSBElementHymn";

        // --- exact matches ---------------------------------------------------------

        [TestMethod]
        public void Align_IdenticalSequences_AllExactPairs_NoAddOrRemove()
        {
            List<ImportChunk> baseList = new List<ImportChunk>
            {
                El("el-a1b2", SrcA, TypeHymn, "#var(\"caption\", \"O Lord\")"),
                El("el-b2c3", SrcB, TypeHymn, "#var(\"caption\", \"Abide With Me\")"),
                El("el-c3d4", SrcC, "LSBElementSermon", "#var(\"title\", \"Grace\")"),
            };

            // Same fingerprints, bodies changed (e.g. a generator update) — still exact pairs.
            List<ImportChunk> theirs = new List<ImportChunk>
            {
                El("el-a1b2", SrcA, TypeHymn, "#var(\"caption\", \"O Lord\")\r\n#var(\"new\", \"x\")"),
                El("el-b2c3", SrcB, TypeHymn, "#var(\"caption\", \"Abide With Me\")\r\n#var(\"new\", \"y\")"),
                El("el-c3d4", SrcC, "LSBElementSermon", "#var(\"title\", \"Grace\")"),
            };

            AlignmentResult result = ChunkAligner.Align(baseList, theirs);

            Assert.HasCount(3, result.Pairs);
            Assert.HasCount(0, result.Added);
            Assert.HasCount(0, result.Removed);
            Assert.IsTrue(result.Pairs.All(p => p.ExactMatch), "every pair must be an exact fingerprint match");
            Assert.IsTrue(result.Pairs.All(p => !p.Base.IdentityGuess && !p.Theirs.IdentityGuess));

            // THEIRS document order is the adopt order.
            Assert.AreEqual("el-a1b2", result.Pairs[0].Theirs.Id);
            Assert.AreEqual("el-b2c3", result.Pairs[1].Theirs.Id);
            Assert.AreEqual("el-c3d4", result.Pairs[2].Theirs.Id);
        }

        [TestMethod]
        public void Align_MixedFingerprintShapes_FullVsPrefix_ExactMatch()
        {
            // The snapshot index carries the full 40-hex fingerprint; the unit record carries the
            // 16-hex src prefix. Both shapes must recognize each other as exact (plan §D2 step 1).
            string full = SrcA + "deadbeefdeadbeefdeadbeef"; // 40 hex
            ImportChunk baseChunk = El("el-a1b2", "", TypeHymn, "#var(\"caption\", \"O Lord\")");
            baseChunk.Fingerprint = full;

            ImportChunk theirsChunk = El("el-a1b2", SrcA, TypeHymn, "#var(\"caption\", \"O Lord\")");

            AlignmentResult result = ChunkAligner.Align(new List<ImportChunk> { baseChunk }, new List<ImportChunk> { theirsChunk });

            Assert.HasCount(1, result.Pairs);
            Assert.IsTrue(result.Pairs[0].ExactMatch, "full-40-hex vs 16-hex-prefix must be an exact match");
            Assert.HasCount(0, result.Added);
            Assert.HasCount(0, result.Removed);
        }

        // --- fuzzy matches (plan §D2 step 2) ----------------------------------------

        [TestMethod]
        public void Align_CaptionDrift_SameTypeHighSimilarity_IsGuessedPair()
        {
            // The R1 scenario (plan §7): the caption drifted in the source HTML, so the
            // fingerprint changed — but the chunk is the same element (same type, ~0.79 similar).
            ImportChunk baseChunk = El("el-a1b2", SrcA, TypeHymn, "#var(\"caption\", \"O Lord\")");
            ImportChunk theirs = El("el-a1b2", SrcN, TypeHymn, "#var(\"caption\", \"O Lord, our God\")");

            AlignmentResult result = ChunkAligner.Align(new List<ImportChunk> { baseChunk }, new List<ImportChunk> { theirs });

            Assert.HasCount(1, result.Pairs);
            AlignedChunkPair pair = result.Pairs[0];
            Assert.IsFalse(pair.ExactMatch, "different fingerprints must not be an exact match");
            Assert.IsTrue(pair.Base.IdentityGuess && pair.Theirs.IdentityGuess,
                "a fuzzy pair must flag identityGuess on both chunks (plan §7 R1)");
            Assert.IsGreaterThanOrEqualTo(ChunkAligner.FuzzySimilarityThreshold, pair.TextSimilarity);
            Assert.HasCount(0, result.Added);
            Assert.HasCount(0, result.Removed);
        }

        [TestMethod]
        public void Align_SameType_LowSimilarity_NotPaired()
        {
            // Same type, but genuinely different elements (distinct captions): below the
            // 0.7 similarity floor → ADDED + REMOVED candidates, not a guess.
            ImportChunk baseChunk = El("el-a1b2", SrcA, TypeHymn, "#var(\"caption\", \"O Lord\")");
            ImportChunk theirs = El("el-a1b2", SrcN, TypeHymn,
                "#var(\"caption\", \"The Lord Is My Shepherd And I Shall Want For Nothing At All Today\")");

            AlignmentResult result = ChunkAligner.Align(new List<ImportChunk> { baseChunk }, new List<ImportChunk> { theirs });

            Assert.HasCount(0, result.Pairs);
            Assert.HasCount(1, result.Added);
            Assert.HasCount(1, result.Removed);
            Assert.IsFalse(result.Removed[0].IdentityGuess, "an unpaired chunk must not carry a guess flag");
        }

        [TestMethod]
        public void Align_FuzzyThresholdRespected_CustomThreshold()
        {
            // The drift pair from the test above is ~0.79 similar: fuzzy at 0.7, not fuzzy at 0.95.
            ImportChunk baseChunk = El("el-a1b2", SrcA, TypeHymn, "#var(\"caption\", \"O Lord\")");
            ImportChunk theirs = El("el-a1b2", SrcN, TypeHymn, "#var(\"caption\", \"O Lord, our God\")");
            List<ImportChunk> b = new List<ImportChunk> { baseChunk };
            List<ImportChunk> t = new List<ImportChunk> { theirs };

            AlignmentResult low = ChunkAligner.Align(b, t, 0.5);
            Assert.HasCount(1, low.Pairs);
            Assert.IsFalse(low.Pairs[0].ExactMatch);

            AlignmentResult high = ChunkAligner.Align(b, t, 0.95);
            Assert.HasCount(0, high.Pairs);
            Assert.HasCount(1, high.Added);
            Assert.HasCount(1, high.Removed);
        }

        [TestMethod]
        public void Align_MalformedChunks_NeverFuzzyMatch_ButExactStillPairs()
        {
            // Flagged chunks are never auto-merged (plan §6.1 / §7 R2) — the merge runner
            // enforces that. For alignment: a similarity match is a GUESS, so a malformed chunk
            // must not fuzzy-match; an exact fingerprint match is a fact, so it still pairs.
            ImportChunk baseChunk = El("el-a1b2", SrcA, TypeHymn, "#var(\"caption\", \"O Lord\")");
            ImportChunk theirs = El("el-a1b2", SrcN, TypeHymn, "#var(\"caption\", \"O Lord, our God\")");
            theirs.Malformed = true;

            AlignmentResult fuzzyBlocked = ChunkAligner.Align(new List<ImportChunk> { baseChunk }, new List<ImportChunk> { theirs });
            Assert.HasCount(0, fuzzyBlocked.Pairs, "a malformed chunk must not fuzzy-match (similarity is a guess)");
            Assert.HasCount(1, fuzzyBlocked.Added);
            Assert.HasCount(1, fuzzyBlocked.Removed);

            ImportChunk baseExact = El("el-a1b2", SrcA, TypeHymn, "#var(\"caption\", \"O Lord\")");
            ImportChunk theirsExact = El("el-a1b2", SrcA, TypeHymn, "#var(\"caption\", \"O Lord\")");
            theirsExact.Malformed = true;

            AlignmentResult exactStillPairs = ChunkAligner.Align(new List<ImportChunk> { baseExact }, new List<ImportChunk> { theirsExact });
            Assert.HasCount(1, exactStillPairs.Pairs, "an exact fingerprint match is a fact — malformed only blocks the auto-merge");
            Assert.IsTrue(exactStillPairs.Pairs[0].ExactMatch);
        }

        // --- ADDED / REMOVED candidates (plan §D2 step 3) ---------------------------

        [TestMethod]
        public void Align_TheirsInsertsElement_MiddleAdded_OthersExact()
        {
            ImportChunk b1 = El("el-a1b2", SrcA, TypeHymn, "#var(\"caption\", \"O Lord\")");
            ImportChunk b2 = El("el-b2c3", SrcB, TypeHymn, "#var(\"caption\", \"Abide With Me\")");

            ImportChunk t1 = El("el-a1b2", SrcA, TypeHymn, "#var(\"caption\", \"O Lord\")");
            ImportChunk tn = El("el-d4e5", SrcN, "LSBElementReading", "#var(\"title\", \"Psalm 23\")");
            ImportChunk t2 = El("el-b2c3", SrcB, TypeHymn, "#var(\"caption\", \"Abide With Me\")");

            AlignmentResult result = ChunkAligner.Align(new List<ImportChunk> { b1, b2 }, new List<ImportChunk> { t1, tn, t2 });

            Assert.HasCount(2, result.Pairs);
            Assert.IsTrue(result.Pairs.All(p => p.ExactMatch));
            Assert.HasCount(1, result.Added);
            Assert.AreEqual("el-d4e5", result.Added[0].Id);
            Assert.HasCount(0, result.Removed);

            // Adopt order follows THEIRS: the inserted element sits between the two pairs.
            Assert.AreEqual("el-a1b2", result.Pairs[0].Theirs.Id);
            Assert.AreEqual("el-b2c3", result.Pairs[1].Theirs.Id);
        }

        [TestMethod]
        public void Align_BaseExtraElement_Removed()
        {
            ImportChunk b1 = El("el-a1b2", SrcA, TypeHymn, "#var(\"caption\", \"O Lord\")");
            ImportChunk b2 = El("el-b2c3", SrcB, TypeHymn, "#var(\"caption\", \"Abide With Me\")");
            ImportChunk b3 = El("el-c3d4", SrcC, TypeHymn, "#var(\"caption\", \"Amazing Grace\")");

            ImportChunk t1 = El("el-a1b2", SrcA, TypeHymn, "#var(\"caption\", \"O Lord\")");
            ImportChunk t3 = El("el-c3d4", SrcC, TypeHymn, "#var(\"caption\", \"Amazing Grace\")");

            AlignmentResult result = ChunkAligner.Align(new List<ImportChunk> { b1, b2, b3 }, new List<ImportChunk> { t1, t3 });

            Assert.HasCount(2, result.Pairs);
            Assert.IsTrue(result.Pairs.All(p => p.ExactMatch));
            Assert.HasCount(1, result.Removed);
            Assert.AreEqual("el-b2c3", result.Removed[0].Id);
            Assert.HasCount(0, result.Added);
        }

        [TestMethod]
        public void Align_ElementsReorder_DegradesToOnePairPlusAddRemove()
        {
            // LCS is crossing-free (the plan's §D2 choice): a pure swap cannot pair both
            // elements — it degrades to one pair + one ADDED + one REMOVED, and the user
            // re-associates via the "match manually" escape hatch (plan §7 R1).
            ImportChunk b1 = El("el-a1b2", SrcA, TypeHymn, "#var(\"caption\", \"O Lord\")");
            ImportChunk b2 = El("el-b2c3", SrcB, TypeHymn, "#var(\"caption\", \"Abide With Me\")");
            ImportChunk t1 = El("el-a1b2", SrcA, TypeHymn, "#var(\"caption\", \"O Lord\")");
            ImportChunk t2 = El("el-b2c3", SrcB, TypeHymn, "#var(\"caption\", \"Abide With Me\")");

            AlignmentResult result = ChunkAligner.Align(new List<ImportChunk> { b1, b2 }, new List<ImportChunk> { t2, t1 });

            Assert.HasCount(1, result.Pairs);
            // The paired fingerprints must agree (no cross-identity).
            Assert.AreEqual(result.Pairs[0].Base.SourceFingerprint, result.Pairs[0].Theirs.SourceFingerprint);
            Assert.HasCount(1, result.Added);
            Assert.HasCount(1, result.Removed);
        }

        // --- system regions (pair by id) --------------------------------------------

        [TestMethod]
        public void Align_RegionsPairedById_EvenWhenTextChanges()
        {
            List<ImportChunk> baseList = new List<ImportChunk>
            {
                Sys("sys:header", "#var(\"title\", \"Old Title\")"),
                El("el-a1b2", SrcA, TypeHymn, "#var(\"caption\", \"O Lord\")"),
                Sys("sys:close", "#var(\"bye\", \"old\")"),
            };
            List<ImportChunk> theirs = new List<ImportChunk>
            {
                Sys("sys:header", "#var(\"title\", \"New Title\")"),
                El("el-a1b2", SrcA, TypeHymn, "#var(\"caption\", \"O Lord\")"),
                Sys("sys:close", "#var(\"bye\", \"new\")"),
            };

            AlignmentResult result = ChunkAligner.Align(baseList, theirs);

            Assert.HasCount(3, result.Pairs);
            Assert.IsTrue(result.Pairs.All(p => p.ExactMatch), "region identity is the id — every region pair is exact");
            Assert.HasCount(0, result.Added);
            Assert.HasCount(0, result.Removed);

            Assert.AreEqual("sys:header", result.Pairs[0].Theirs.Id);
            Assert.AreEqual("el-a1b2", result.Pairs[1].Theirs.Id);
            Assert.AreEqual("sys:close", result.Pairs[2].Theirs.Id);
        }

        [TestMethod]
        public void Align_RegionKindsChange_AddedAndRemoved()
        {
            ImportChunk baseOpen = Sys("sys:open", "#var(\"open\", \"old\")");
            ImportChunk theirsSeasonal = Sys("sys:seasonal", "#var(\"seasonal\", \"new\")");

            AlignmentResult result = ChunkAligner.Align(new List<ImportChunk> { baseOpen }, new List<ImportChunk> { theirsSeasonal });

            Assert.HasCount(0, result.Pairs);
            Assert.HasCount(1, result.Added);
            Assert.AreEqual("sys:seasonal", result.Added[0].Id);
            Assert.HasCount(1, result.Removed);
            Assert.AreEqual("sys:open", result.Removed[0].Id);
        }

        // --- input edge cases --------------------------------------------------------

        [TestMethod]
        public void Align_EmptySides_AllAddedOrRemoved()
        {
            ImportChunk a = El("el-a1b2", SrcA, TypeHymn, "#var(\"caption\", \"O Lord\")");
            ImportChunk b = El("el-b2c3", SrcB, TypeHymn, "#var(\"caption\", \"Abide With Me\")");

            AlignmentResult baseEmpty = ChunkAligner.Align(null, new List<ImportChunk> { a, b });
            Assert.HasCount(0, baseEmpty.Pairs);
            Assert.HasCount(2, baseEmpty.Added);
            Assert.HasCount(0, baseEmpty.Removed);

            AlignmentResult theirsEmpty = ChunkAligner.Align(new List<ImportChunk> { a }, null);
            Assert.HasCount(0, theirsEmpty.Pairs);
            Assert.HasCount(1, theirsEmpty.Removed);
            Assert.HasCount(0, theirsEmpty.Added);

            AlignmentResult bothEmpty = ChunkAligner.Align(null, null);
            Assert.HasCount(0, bothEmpty.Pairs);
            Assert.HasCount(0, bothEmpty.Added);
            Assert.HasCount(0, bothEmpty.Removed);
        }

        [TestMethod]
        public void Align_UnmarkedChunks_AreNotAligned()
        {
            // Unmarked (user-owned) text is the merge runner's to preserve verbatim (plan §7 R2)
            // — it must not appear in pairs, ADDED or REMOVED.
            ImportChunk u1 = Unmarked("/// my own code");
            ImportChunk u2 = Unmarked("/// my own other code");

            AlignmentResult result = ChunkAligner.Align(new List<ImportChunk> { u1 }, new List<ImportChunk> { u2 });

            Assert.HasCount(0, result.Pairs);
            Assert.HasCount(0, result.Added);
            Assert.HasCount(0, result.Removed);

            // A marked element still aligns when an unmarked chunk is interleaved on one side.
            ImportChunk a = El("el-a1b2", SrcA, TypeHymn, "#var(\"caption\", \"O Lord\")");
            ImportChunk aPrime = El("el-a1b2", SrcA, TypeHymn, "#var(\"caption\", \"O Lord\")");
            ImportChunk u3 = Unmarked("/// user block in the middle of the file");

            AlignmentResult mixed = ChunkAligner.Align(new List<ImportChunk> { a, u3 }, new List<ImportChunk> { aPrime });
            Assert.HasCount(1, mixed.Pairs);
            Assert.IsTrue(mixed.Pairs[0].ExactMatch);
            Assert.HasCount(0, mixed.Added);
            Assert.HasCount(0, mixed.Removed);
        }

        // --- TextSimilarity (the §D2 step 2 metric) ----------------------------------

        [TestMethod]
        public void Similarity_EmptyAndEqualBodies()
        {
            Assert.AreEqual(1.0, ChunkAligner.TextSimilarity("", ""));
            Assert.AreEqual(1.0, ChunkAligner.TextSimilarity(null, null));
            Assert.AreEqual(0.0, ChunkAligner.TextSimilarity("", "#var(\"x\", \"y\")"));
            Assert.AreEqual(0.0, ChunkAligner.TextSimilarity("#var(\"x\", \"y\")", ""));
            Assert.AreEqual(1.0, ChunkAligner.TextSimilarity("#var(\"x\", \"y\")", "#var(\"x\", \"y\")"));
            Assert.AreEqual(1.0, ChunkAligner.TextSimilarity("a", "a"));
            Assert.AreEqual(0.0, ChunkAligner.TextSimilarity("a", "b"));
        }

        [TestMethod]
        public void Similarity_SmallEdit_StaysHigh_DistinctTexts_StayLow()
        {
            // The R1 scenario (plan §7): a small caption drift must stay above the 0.7 floor.
            double drift = ChunkAligner.TextSimilarity(
                "#var(\"caption\", \"O Lord\")",
                "#var(\"caption\", \"O Lord, our God\")");
            Assert.IsGreaterThanOrEqualTo(ChunkAligner.FuzzySimilarityThreshold, drift);

            // Genuinely different elements must stay below it.
            double distinct = ChunkAligner.TextSimilarity(
                "#var(\"caption\", \"O Lord\")",
                "#var(\"caption\", \"The Lord Is My Shepherd And I Shall Want For Nothing At All Today\")");
            Assert.IsLessThan(ChunkAligner.FuzzySimilarityThreshold, distinct);
        }
    }
}
