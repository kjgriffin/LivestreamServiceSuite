using System;
using System.Collections.Generic;

namespace Xenon.Compiler.AST
{
    /// <summary>
    /// The classification of one line of a stitched image block (fix-import-image-sizes-v2.plan.md RW-4d).
    /// "Word" is the text line — the three outcomes match v1's music/word/unconfident split.
    /// </summary>
    public enum StitchedLineKind { Music, Word, Unconfident }

    /// <summary>
    /// Classifies each line of a stitched image block (fix-import-image-sizes-v2.plan.md RW-4d).
    /// Implementations must be pure and deterministic — the compiler consumes them in Generate.
    /// </summary>
    internal interface IStitchedLineClassifier
    {
        /// <param name="sizes">Per-line sizes in input order (native on-disk dimensions).</param>
        IReadOnlyList<StitchedLineKind> Classify(IReadOnlyList<SixLabors.ImageSharp.Size> sizes);
    }

    /// <summary>
    /// NEW DEFAULT (fix-import-image-sizes-v2.plan.md RW-4d.1) — resolution-invariant relative-height
    /// bimodality split. Lines are compared by aspect ratio r = height / width, which is exactly the
    /// "post-normalization relative size": normalizing every line to any common width W gives effective
    /// heights h·W/w whose pairwise ordering is identical to the h/w ordering — so the comparison is
    /// invariant to the resolution at which each asset was procured (screen/retina/print) and needs no
    /// metadata. The split point is the boundary in sorted-r order with the largest margin
    /// (r[k+1]/r[k]) that reaches <see cref="MinSplitRatio"/>; ties on margin take the smallest k
    /// (deterministic). If no split reaches the ratio, every line is Unconfident — the exact fallback
    /// path v1 takes when nothing collates. n &lt; 2 delegates to an absolute-threshold classifier with
    /// the node's configured thresholds (preserves v1's single-line behavior exactly). Never throws.
    /// </summary>
    internal sealed class RelativeHeightLineClassifier : IStitchedLineClassifier
    {
        /// <summary>The minimum boundary ratio required to accept a split. Default 2.0; tunable via minSplitRatio=.</summary>
        public double MinSplitRatio { get; set; } = 2.0;

        private readonly AbsoluteThresholdLineClassifier _singleLineFallback;

        /// <summary>Default relative-height split with v1's default thresholds (95/45) for the n&lt;2 fallback.</summary>
        public RelativeHeightLineClassifier()
            : this(new AbsoluteThresholdLineClassifier(), 2.0)
        {
        }

        public RelativeHeightLineClassifier(AbsoluteThresholdLineClassifier singleLineFallback)
            : this(singleLineFallback, 2.0)
        {
        }

        public RelativeHeightLineClassifier(AbsoluteThresholdLineClassifier singleLineFallback, double minSplitRatio)
        {
            _singleLineFallback = singleLineFallback ?? new AbsoluteThresholdLineClassifier();
            MinSplitRatio = minSplitRatio;
        }

        public IReadOnlyList<StitchedLineKind> Classify(IReadOnlyList<SixLabors.ImageSharp.Size> sizes)
        {
            int n = sizes?.Count ?? 0;
            var kinds = new StitchedLineKind[n];
            if (n < 2)
            {
                // Single-line elements have no siblings to compare — preserve v1's single-line behavior exactly.
                return _singleLineFallback.Classify(sizes);
            }

            // r[i] = height / width, guarded so zero-width input can never throw or produce NaN.
            var entries = new (double R, int Index)[n];
            for (int i = 0; i < n; i++)
            {
                double w = sizes[i].Width > 0 ? (double)sizes[i].Width : 1;
                entries[i] = ((double)sizes[i].Height / w, i);
            }

            // Sort by (r, originalIndex) ascending — stable/deterministic on ties.
            var sorted = new List<(double R, int Index)>(n);
            for (int i = 0; i < n; i++)
            {
                sorted.Add(entries[i]);
            }
            sorted.Sort((a, b) => a.R == b.R ? a.Index.CompareTo(b.Index) : a.R.CompareTo(b.R));

            // Scan candidate split points k ∈ [1, n−1]: text = the first k entries in sort order,
            // music = the rest. Score each by its boundary ratio margin_k = r[k] / r[k-1]; keep the
            // largest margin that reaches MinSplitRatio (ties on margin -> smallest k).
            int bestK = -1;
            double bestMargin = 0;
            for (int k = 1; k < n; k++)
            {
                double prevR = sorted[k - 1].R;
                if (prevR <= 0)
                {
                    continue; // no finite margin computable at this boundary
                }
                double margin = sorted[k].R / prevR;
                if (margin >= MinSplitRatio && margin > bestMargin)
                {
                    bestMargin = margin;
                    bestK = k;
                }
            }

            if (bestK < 0)
            {
                // No split reaches the ratio — all heights similar: every line Unconfident.
                for (int i = 0; i < n; i++)
                {
                    kinds[i] = StitchedLineKind.Unconfident;
                }
                return kinds;
            }

            var wordIndices = new HashSet<int>(bestK);
            for (int j = 0; j < bestK; j++)
            {
                wordIndices.Add(sorted[j].Index);
            }
            for (int i = 0; i < n; i++)
            {
                kinds[i] = wordIndices.Contains(i) ? StitchedLineKind.Word : StitchedLineKind.Music;
            }
            return kinds;
        }
    }

    /// <summary>
    /// LEGACY (fix-import-image-sizes-v2.plan.md RW-4d.2) — v1's absolute thresholds, behavior-pinned:
    /// height &gt; MinMusicHeight → Music; height &lt; MaxWordHeight → Word; else Unconfident. Kept so
    /// hand-edited sources that set minMusicHeight=/maxWordHeight= render byte-identically to today.
    /// </summary>
    internal sealed class AbsoluteThresholdLineClassifier : IStitchedLineClassifier
    {
        public int MinMusicHeight { get; set; } = 95;

        public int MaxWordHeight { get; set; } = 45;

        public IReadOnlyList<StitchedLineKind> Classify(IReadOnlyList<SixLabors.ImageSharp.Size> sizes)
        {
            var kinds = new StitchedLineKind[sizes?.Count ?? 0];
            for (int i = 0; i < kinds.Length; i++)
            {
                int h = sizes[i].Height;
                if (h > MinMusicHeight)
                {
                    kinds[i] = StitchedLineKind.Music;
                }
                else if (h < MaxWordHeight)
                {
                    kinds[i] = StitchedLineKind.Word;
                }
                else
                {
                    kinds[i] = StitchedLineKind.Unconfident;
                }
            }
            return kinds;
        }
    }
}
