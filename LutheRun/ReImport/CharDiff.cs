using System;
using System.Collections.Generic;

namespace LutheRun.ReImport
{
    /// <summary>
    /// Character-level diff within a modified line pair (ui-improvement R2-2): given the
    /// reference line (old) and the pane line (new), reports the changed regions — the NEW
    /// side only via <see cref="ChangedRegions"/> (the panes' convenience), or BOTH sides via
    /// <see cref="ChangedRegionsPaired"/> (R2-2 rework: the pane side's additions and its
    /// removals, from one shared LCS backtrack) — exactly what the re-import diff panes need
    /// to render a modified line as plain Runs with just the changed characters tinted (e.g.
    /// "Hello world!" → "Hello ladies world!" highlights only "ladies "; "Hello world!" →
    /// "Hello folks!" highlights only "folks"). Pure and deterministic — no I/O, no new
    /// dependencies (the same constraint as <see cref="LineDiff"/>): a classic LCS dynamic
    /// program over characters with the same backtrack tie-break (on a DP tie the old side is
    /// skipped first, the rule <see cref="LineDiff"/> and <see cref="ChunkAligner"/> share).
    /// <para>
    /// Changed fragments separated by ≤ <c>MaxMergeGap</c> unchanged characters merge into
    /// one region, so a reworded word ("world" → "folks", whose shared letters split the
    /// change into "f" + "ks") highlights as a single "folks". Distant changes stay separate
    /// regions. Null texts are treated as empty; a DP grid larger than <c>MaxDpCells</c>
    /// (pathologically long lines) degrades to one whole-line region — the pre-R2-2
    /// whole-line coloring, so long lines never block or crash the diff window.
    /// </para>
    /// </summary>
    public static class CharDiff
    {
        /// <summary>
        /// Safety cap on the DP grid (N·M character cells). Past it the lines are too long for
        /// a fine diff and one whole-new-line region is returned instead (degraded mode).
        /// </summary>
        const long MaxDpCells = 4_000_000;

        /// <summary>
        /// Unchanged characters between two changed fragments at or below this distance merge
        /// into a single region (see class remarks). Larger gaps keep the regions separate so
        /// unrelated edits on one line stay individually visible.
        /// </summary>
        const int MaxMergeGap = 3;

        /// <summary>A changed region within ONE text of the pair: character offset + length (into that text).</summary>
        public sealed class CharRange
        {
            /// <summary>Offset of the first changed character (0-based, into the text the range belongs to).</summary>
            public int Start;

            /// <summary>Number of characters in the region.</summary>
            public int Length;

            internal CharRange(int start, int length)
            {
                Start = start;
                Length = length;
            }
        }

        /// <summary>
        /// Character-level diff of <paramref name="oldText"/> (the reference line) against
        /// <paramref name="newText"/> (the pane line). Returns the changed regions of
        /// <paramref name="newText"/> in document order — the positions NOT covered by a
        /// longest common subsequence, with nearby fragments merged (≤ <c>MaxMergeGap</c>
        /// unchanged characters apart) into one region each. Equal texts → empty list; an
        /// empty new text → empty list; a non-empty new text with an empty old text → one
        /// whole-line region. Null texts are treated as empty.
        /// </summary>
        public static List<CharRange> ChangedRegions(string oldText, string newText)
        {
            return ChangedRegionsPaired(oldText, newText).newRanges;
        }

        /// <summary>
        /// R2-2 rework: the same diff as <see cref="ChangedRegions"/>, but BOTH sides at
        /// once — <c>oldRanges</c> covers <paramref name="oldText"/> (the reference line's
        /// changed/removed characters) and <c>newRanges</c> covers <paramref name="newText"/>
        /// (the pane line's changed/added characters), computed from ONE shared LCS backtrack
        /// so the two range sets always describe the same change. This is what lets a Modified
        /// line tint the pane side's additions (green when the pane is newer, red when older)
        /// while the paired reference line's removals stay derivable on either side.
        /// <para>
        /// Per-side semantics mirror <see cref="ChangedRegions"/>: equal texts → both empty;
        /// an empty side → that side's list is empty (the other side, when non-empty, is one
        /// whole-line region); DP-grid cap → one whole-line region per non-empty side (the
        /// pre-R2-2 whole-line coloring, so display never blocks or crashes). Null texts are
        /// treated as empty.
        /// </para>
        /// </summary>
        public static (List<CharRange> oldRanges, List<CharRange> newRanges) ChangedRegionsPaired(string oldText, string newText)
        {
            string o = oldText ?? "";
            string n = newText ?? "";

            if (o == n)
            {
                return (new List<CharRange>(), new List<CharRange>());
            }

            if ((long)o.Length * (long)n.Length > MaxDpCells)
            {
                // Degraded mode: too big for a fine diff → one whole-line region per
                // non-empty side (the pre-R2-2 whole-line coloring), so display never
                // blocks or crashes.
                return (
                    o.Length == 0 ? new List<CharRange>() : new List<CharRange> { new CharRange(0, o.Length) },
                    n.Length == 0 ? new List<CharRange>() : new List<CharRange> { new CharRange(0, n.Length) });
            }

            var masks = ChangedMasks(o, n);
            return (MergeRegions(masks.oldChanged), MergeRegions(masks.newChanged));
        }

        /// <summary>
        /// LCS over characters; returns the changed mask of BOTH sides where <c>true</c> =
        /// the character is not part of the common subsequence (i.e. changed on that side).
        /// Deterministic: on a DP tie the old side is skipped first (the same backtrack rule
        /// as <see cref="LineDiff"/>), so the new-side mask is bit-for-bit the one the
        /// pre-R2-2 <c>ChangedMask</c> produced.
        /// </summary>
        static (bool[] oldChanged, bool[] newChanged) ChangedMasks(string o, string n)
        {
            int N = o.Length;
            int M = n.Length;
            int[,] dp = new int[N + 1, M + 1];
            for (int i = 1; i <= N; i++)
            {
                for (int j = 1; j <= M; j++)
                {
                    dp[i, j] = o[i - 1] == n[j - 1]
                        ? dp[i - 1, j - 1] + 1
                        : (dp[i - 1, j] >= dp[i, j - 1] ? dp[i - 1, j] : dp[i, j - 1]);
                }
            }

            var oldChanged = new bool[N];
            var newChanged = new bool[M];
            int ti = N, tj = M;
            while (ti > 0 && tj > 0)
            {
                if (o[ti - 1] == n[tj - 1])
                {
                    ti--;
                    tj--;
                }
                else if (dp[ti - 1, tj] >= dp[ti, tj - 1])
                {
                    oldChanged[ti - 1] = true; // old char dropped; the new char may still match an earlier old char
                    ti--;
                }
                else
                {
                    newChanged[tj - 1] = true;
                    tj--;
                }
            }

            while (ti > 0)
            {
                oldChanged[ti - 1] = true; // old chars with no counterpart in the new text
                ti--;
            }

            while (tj > 0)
            {
                newChanged[tj - 1] = true;
                tj--;
            }

            return (oldChanged, newChanged);
        }

        /// <summary>
        /// Groups a changed mask into regions: maximal changed runs, with unchanged gaps of ≤
        /// <c>MaxMergeGap</c> characters absorbed into the region when a changed fragment
        /// follows (a trailing unchanged gap is never absorbed — it is unchanged text, not a
        /// change).
        /// </summary>
        static List<CharRange> MergeRegions(bool[] changed)
        {
            var regions = new List<CharRange>();
            int m = changed.Length;
            int i = 0;
            while (i < m)
            {
                if (!changed[i])
                {
                    i++;
                    continue;
                }

                int start = i;
                int end = i; // first index past the region built so far
                while (end < m)
                {
                    if (changed[end])
                    {
                        end++;
                        continue;
                    }

                    int gap = 0;
                    while (end + gap < m && !changed[end + gap] && gap <= MaxMergeGap)
                    {
                        gap++;
                    }

                    if (gap <= MaxMergeGap && end + gap < m)
                    {
                        end += gap; // absorb the small gap; the next char is changed
                    }
                    else
                    {
                        break; // gap too wide (or nothing changed after it) → close the region
                    }
                }

                regions.Add(new CharRange(start, end - start));
                i = end;
            }

            return regions;
        }
    }
}
