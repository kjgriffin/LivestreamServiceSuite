using System;
using System.Collections.Generic;

namespace LutheRun.ReImport
{
    /// <summary>
    /// One aligned BASE/THEIRS chunk pair — the same logical element (or system region) resolved
    /// by <see cref="ChunkAligner"/> (plan §D2). Pairs are order-preserving: for any two pairs,
    /// the relative order of their BASE chunks equals the relative order of their THEIRS chunks
    /// (no crossing pairs), so the adopt order (plan §5.2) is well defined.
    /// </summary>
    public class AlignedChunkPair
    {
        /// <summary>The BASE-side chunk (from the stored snapshot text — the text as generated at last import).</summary>
        public ImportChunk Base { get; set; }

        /// <summary>The THEIRS-side chunk (from the new pipeline run).</summary>
        public ImportChunk Theirs { get; set; }

        /// <summary>
        /// True when identity resolved by exact fingerprint match (plan §D2 step 1). False when it
        /// resolved by the same-type + text-similarity fallback (step 2) — the <c>identityGuess</c>
        /// signal the UI badges so the user can un-associate a wrong guess (plan §7 R1).
        /// </summary>
        public bool ExactMatch { get; set; }

        /// <summary>
        /// Normalized (0..1) text similarity of the two chunk bodies — the "why did this change?"
        /// context for the detail pane (plan §D5, G4). 1.0 for two empty bodies.
        /// </summary>
        public double TextSimilarity { get; set; }
    }

    /// <summary>
    /// The result of a BASE × THEIRS alignment (plan §D2). <see cref="Pairs"/> is in THEIRS
    /// document order (the adopt order). <see cref="Added"/> are the THEIRS-only chunks (ADDED
    /// candidates for the differ); <see cref="Removed"/> the BASE-only ones (REMOVED candidates).
    /// Unmarked (user-owned) chunks never appear here — they are preserved verbatim by the merge
    /// runner via the parser spans (plan §7 R2).
    /// </summary>
    public class AlignmentResult
    {
        /// <summary>Aligned pairs, in THEIRS document order.</summary>
        public List<AlignedChunkPair> Pairs { get; set; } = new List<AlignedChunkPair>();

        /// <summary>THEIRS chunks with no BASE counterpart, in THEIRS document order.</summary>
        public List<ImportChunk> Added { get; set; } = new List<ImportChunk>();

        /// <summary>BASE chunks with no THEIRS counterpart, in BASE document order.</summary>
        public List<ImportChunk> Removed { get; set; } = new List<ImportChunk>();
    }

    /// <summary>
    /// Aligns the BASE (last-import) and THEIRS (new-run) chunk sequences into identity pairs
    /// (plan §D2, W3.1):
    /// <list type="number">
    /// <item><b>Exact fingerprint match</b> — the sha1 fingerprint is equal (the unit record carries its
    /// first 16 hex as the <c>src</c> key, 64 bits — collision-safe; the snapshot index carries all 40)
    /// → same element, <see cref="AlignedChunkPair.ExactMatch"/> = true.</item>
    /// <item><b>Mismatch fallback</b> — same non-empty <see cref="ImportChunk.Type"/> and chunk-text
    /// similarity ≥ <see cref="FuzzySimilarityThreshold"/> (0.7) → same element, flagged as a guess
    /// (<see cref="AlignedChunkPair.ExactMatch"/> = false; the UI's <c>identityGuess</c> badge,
    /// plan §7 R1). Malformed chunks never fuzzy-match (plan §6.1/§7 R2: they are never auto-merged).</item>
    /// <item><b>Unmatched on either side</b> → ADDED (THEIRS-only) / REMOVED (BASE-only) candidates
    /// for the three-way differ (plan §D2 step 3, §D5).</item>
    /// </list>
    /// Pairing is one weighted longest-common-subsequence pass, so an exact match always beats a
    /// fuzzy one and no pair ever crosses another — the adopt order stays well defined. A pure
    /// re-ordering of two elements degrades to one pair + one ADDED + one REMOVED candidate; the
    /// user re-associates those via the "match manually" escape hatch (plan §7 R1). System
    /// regions (<c>sys:*</c> ids) pair by id — their identity is the id, not a fingerprint.
    /// <para>
    /// Pure: no I/O, no DOM access, never throws on empty chunk lists (only on a threshold outside
    /// 0..1). Pass the tracked chunk lists — BASE from the snapshot index, NEW from the run's
    /// emission chunks — in document order; user-owned text never reaches the aligner and stays the
    /// merge runner's to preserve verbatim (plan §7 R2).
    /// </para>
    /// </summary>
    public static class ChunkAligner
    {
        /// <summary>Plan §D2: normalized similarity ≥ 0.7 on chunk text (same type) → same element, flagged <c>identityGuess</c>.</summary>
        public const double FuzzySimilarityThreshold = 0.7;

        // LCS scores: exact fingerprint match (2) always beats a fuzzy match (1), which beats no
        // match (0) — the weights encode the §D2 preference order in a single alignment pass.
        const int ScoreExact = 2;
        const int ScoreFuzzy = 1;

        /// <summary>
        /// Aligns two parsed chunk sequences (both in document order, marked chunks — see the type
        /// summary). Fuzzy matches require text similarity ≥ <see cref="FuzzySimilarityThreshold"/>.
        /// </summary>
        public static AlignmentResult Align(IReadOnlyList<ImportChunk> baseChunks, IReadOnlyList<ImportChunk> theirsChunks)
        {
            return Align(baseChunks, theirsChunks, FuzzySimilarityThreshold);
        }

        /// <summary>
        /// Aligns with an explicit fuzzy-similarity threshold (tests pin the 0.7 boundary and the
        /// differ may surface it; production uses <see cref="FuzzySimilarityThreshold"/>).
        /// </summary>
        public static AlignmentResult Align(IReadOnlyList<ImportChunk> baseChunks, IReadOnlyList<ImportChunk> theirsChunks, double fuzzyThreshold)
        {
            if (fuzzyThreshold < 0.0 || fuzzyThreshold > 1.0)
                throw new ArgumentOutOfRangeException(nameof(fuzzyThreshold));

            IReadOnlyList<ImportChunk> b = baseChunks ?? new List<ImportChunk>();
            IReadOnlyList<ImportChunk> t = theirsChunks ?? new List<ImportChunk>();

            List<ImportChunk> baseMarked = new List<ImportChunk>();
            List<ImportChunk> theirsMarked = new List<ImportChunk>();
            foreach (ImportChunk chunk in b) if (chunk.Marked) baseMarked.Add(chunk);
            foreach (ImportChunk chunk in t) if (chunk.Marked) theirsMarked.Add(chunk);

            List<ImportChunk> baseRegions, baseElements, theirsRegions, theirsElements;
            Partition(baseMarked, out baseRegions, out baseElements);
            Partition(theirsMarked, out theirsRegions, out theirsElements);

            HashSet<ImportChunk> pairedBase = new HashSet<ImportChunk>();
            HashSet<ImportChunk> pairedTheirs = new HashSet<ImportChunk>();

            AlignmentResult result = new AlignmentResult();
            foreach (AlignedChunkPair pair in PairRegions(baseRegions, theirsRegions))
            {
                result.Pairs.Add(pair);
                pairedBase.Add(pair.Base);
                pairedTheirs.Add(pair.Theirs);
            }

            foreach (AlignedChunkPair pair in AlignElements(baseElements, theirsElements, fuzzyThreshold))
            {
                result.Pairs.Add(pair);
                pairedBase.Add(pair.Base);
                pairedTheirs.Add(pair.Theirs);
            }

            // Re-sort pairs into THEIRS document order — the adopt order (plan §5.2).
            Dictionary<ImportChunk, AlignedChunkPair> byTheirs = new Dictionary<ImportChunk, AlignedChunkPair>();
            foreach (AlignedChunkPair pair in result.Pairs) byTheirs[pair.Theirs] = pair;
            List<AlignedChunkPair> inTheirsOrder = new List<AlignedChunkPair>();
            foreach (ImportChunk chunk in t)
                if (byTheirs.TryGetValue(chunk, out AlignedChunkPair pair)) inTheirsOrder.Add(pair);
            result.Pairs = inTheirsOrder;

            foreach (ImportChunk chunk in t) if (chunk.Marked && !pairedTheirs.Contains(chunk)) result.Added.Add(chunk);
            foreach (ImportChunk chunk in b) if (chunk.Marked && !pairedBase.Contains(chunk)) result.Removed.Add(chunk);

            return result;
        }

        /// <summary>Splits marked chunks into system regions (<c>sys:*</c> ids) and elements (everything else).</summary>
        static void Partition(List<ImportChunk> marked, out List<ImportChunk> regions, out List<ImportChunk> elements)
        {
            regions = new List<ImportChunk>();
            elements = new List<ImportChunk>();
            foreach (ImportChunk chunk in marked)
                (chunk.Id.StartsWith("sys:", StringComparison.Ordinal) ? regions : elements).Add(chunk);
        }

        /// <summary>
        /// Pairs <c>sys:*</c> regions by id, order-preserving: the k-th free BASE region with a
        /// given id takes the k-th free THEIRS region with that id — no crossings. Region identity
        /// is the id itself (plan §D1 region ids), so every region pair is an exact match.
        /// </summary>
        static IEnumerable<AlignedChunkPair> PairRegions(List<ImportChunk> baseRegions, List<ImportChunk> theirsRegions)
        {
            Dictionary<string, Queue<ImportChunk>> freeBase = new Dictionary<string, Queue<ImportChunk>>();
            foreach (ImportChunk chunk in baseRegions)
            {
                Queue<ImportChunk> q;
                if (!freeBase.TryGetValue(chunk.Id, out q)) freeBase[chunk.Id] = q = new Queue<ImportChunk>();
                q.Enqueue(chunk);
            }

            foreach (ImportChunk theirs in theirsRegions)
            {
                Queue<ImportChunk> q;
                if (!freeBase.TryGetValue(theirs.Id, out q) || q.Count == 0) continue;
                yield return MakePair(q.Dequeue(), theirs, exact: true);
            }
        }

        /// <summary>
        /// Weighted LCS over the element sequences: score 2 for an exact fingerprint match, 1 for a
        /// fuzzy match (same type + text similarity ≥ threshold), 0 otherwise. The DP maximizes the
        /// total score, so exact pairings always beat fuzzy ones; the backtrack (scored diagonal
        /// first, then skip BASE, then skip THEIRS) is deterministic and crossing-free.
        /// </summary>
        static IEnumerable<AlignedChunkPair> AlignElements(List<ImportChunk> b, List<ImportChunk> t, double threshold)
        {
            int n = b.Count, m = t.Count;
            if (n == 0 || m == 0) yield break;

            int[,] dp = new int[n + 1, m + 1];
            for (int i = 1; i <= n; i++)
                for (int j = 1; j <= m; j++)
                    dp[i, j] = Max3(dp[i - 1, j], dp[i, j - 1], dp[i - 1, j - 1] + Score(b[i - 1], t[j - 1], threshold));

            List<AlignedChunkPair> pairs = new List<AlignedChunkPair>();
            int row = n, col = m;
            while (row > 0 && col > 0)
            {
                int s = Score(b[row - 1], t[col - 1], threshold);
                if (s > 0 && dp[row, col] == dp[row - 1, col - 1] + s)
                {
                    pairs.Add(MakePair(b[row - 1], t[col - 1], exact: s == ScoreExact));
                    row--; col--;
                }
                else if (dp[row - 1, col] >= dp[row, col - 1]) row--;
                else col--;
            }

            pairs.Reverse();
            foreach (AlignedChunkPair pair in pairs) yield return pair;
        }

        static int Max3(int a, int b, int c)
        {
            return a >= b ? (a >= c ? a : c) : (b >= c ? b : c);
        }

        /// <summary>The LCS score of one BASE/THEIRS element pair (2 exact, 1 fuzzy, 0 no match).</summary>
        static int Score(ImportChunk baseChunk, ImportChunk theirsChunk, double threshold)
        {
            if (IsExactMatch(baseChunk, theirsChunk)) return ScoreExact;
            if (IsFuzzyMatch(baseChunk, theirsChunk, threshold)) return ScoreFuzzy;
            return 0;
        }

        /// <summary>
        /// Plan §D2 step 2: same non-empty type and chunk-text similarity ≥ threshold → same
        /// element (a guess). Malformed chunks are excluded — flagged chunks are never auto-merged
        /// (plan §6.1/§7 R2), so they must not be guess-associated either.
        /// </summary>
        static bool IsFuzzyMatch(ImportChunk baseChunk, ImportChunk theirsChunk, double threshold)
        {
            if (baseChunk.Malformed || theirsChunk.Malformed) return false;
            if (baseChunk.Type.Length == 0 || theirsChunk.Type.Length == 0) return false;
            if (!string.Equals(baseChunk.Type, theirsChunk.Type, StringComparison.Ordinal)) return false;

            int la = baseChunk.XenonCode.Length, lb = theirsChunk.XenonCode.Length;
            if ((la == 0) != (lb == 0)) return false;              // one body empty: Dice = 0
            if (la > 0)
            {
                // Dice ≤ 2r/(1+r) with r = min/max of the n-gram counts — an upper bound that is
                // below the threshold is a cheap, allocation-free rejection.
                double r = (double)Math.Min(la, lb) / Math.Max(la, lb);
                if (2.0 * r / (1.0 + r) < threshold) return false;
            }

            return TextSimilarity(baseChunk.XenonCode, theirsChunk.XenonCode) >= threshold;
        }

        /// <summary>
        /// Plan §D2 step 1: exact fingerprint identity. The unit record carries the first 16 hex of
        /// the sha1 (the <c>src</c> key — 64 bits, collision-safe); the snapshot index carries all 40.
        /// Any combination matches when the shorter value is a prefix of the longer.
        /// </summary>
        static bool IsExactMatch(ImportChunk baseChunk, ImportChunk theirsChunk)
        {
            string bf = baseChunk.Fingerprint, bs = baseChunk.SourceFingerprint;
            string tf = theirsChunk.Fingerprint, ts = theirsChunk.SourceFingerprint;

            if (bf.Length >= 16 && tf.Length >= 16)
                return string.Equals(bf, tf, StringComparison.OrdinalIgnoreCase);
            if (bf.Length >= 16)
                return ts.Length >= 16 && bf.StartsWith(ts, StringComparison.OrdinalIgnoreCase);
            if (tf.Length >= 16)
                return bs.Length >= 16 && tf.StartsWith(bs, StringComparison.OrdinalIgnoreCase);
            return bs.Length >= 16 && string.Equals(bs, ts, StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        /// Builds the pair and records the guess flag on both chunks — the differ (W3.2) and the
        /// UI read <see cref="ImportChunk.IdentityGuess"/> (plan §D2 step 2 / §7 R1).
        /// </summary>
        static AlignedChunkPair MakePair(ImportChunk baseChunk, ImportChunk theirsChunk, bool exact)
        {
            baseChunk.IdentityGuess = !exact;
            theirsChunk.IdentityGuess = !exact;
            return new AlignedChunkPair
            {
                Base = baseChunk,
                Theirs = theirsChunk,
                ExactMatch = exact,
                TextSimilarity = TextSimilarity(baseChunk.XenonCode, theirsChunk.XenonCode),
            };
        }

        /// <summary>
        /// Normalized (0..1) text similarity of two chunk bodies — the "normalized similarity …
        /// on chunk text" of plan §D2 step 2. Defined as the Dice coefficient over the multiset of
        /// character bigrams (unigram fallback for bodies shorter than two chars): 1.0 for two
        /// equal or two empty bodies, 0.0 when exactly one side is empty. Deterministic and
        /// O(len) — no backtracking, so it stays cheap inside the alignment DP.
        /// </summary>
        public static double TextSimilarity(string a, string b)
        {
            if (a == null) a = "";
            if (b == null) b = "";
            if (a.Length == 0) return b.Length == 0 ? 1.0 : 0.0;
            if (b.Length == 0) return 0.0;
            if (a.Length < 2 || b.Length < 2) return DiceUnit(a, b, 1);     // single-char bodies: unit grams
            return DiceUnit(a, b, 2);                                       // bigrams
        }

        /// <summary>
        /// Dice over the multiset of (gramSize)-grams: 2·shared / (|A|+|B|), where shared counts
        /// each shared gram min(countA, countB) times. Both bodies are non-empty (checked by the
        /// caller), so at least one gram exists on each side and the denominator is ≥ 2.
        /// </summary>
        static double DiceUnit(string a, string b, int gramSize)
        {
            Dictionary<int, int> counts = new Dictionary<int, int>();
            for (int i = 0; i + gramSize <= a.Length; i++)
            {
                int key = GramKey(a, i, gramSize);
                int count;
                if (counts.TryGetValue(key, out count)) counts[key] = count + 1;
                else counts[key] = 1;
            }

            int shared = 0;
            for (int j = 0; j + gramSize <= b.Length; j++)
            {
                int key = GramKey(b, j, gramSize);
                int count;
                if (counts.TryGetValue(key, out count) && count > 0)
                {
                    counts[key] = count - 1;
                    shared++;
                }
            }

            int total = (a.Length - gramSize + 1) + (b.Length - gramSize + 1);
            return (double)2 * shared / total;
        }

        /// <summary>Ordinal n-gram key: the single code unit, or (first << 16) | second for bigrams.</summary>
        static int GramKey(string s, int i, int gramSize)
        {
            return gramSize == 1 ? s[i] : (s[i] << 16) | s[i + 1];
        }
    }
}
