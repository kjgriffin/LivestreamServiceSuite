using System.Collections.Generic;

namespace LutheRun.ReImport
{
    /// <summary>The fate of one BASE line in CURRENT (element-tracking-v2.plan.md §D3).</summary>
    public enum LineFate
    {
        /// <summary>The line survived at current line k (<see cref="BaseLineFate.CurrentStart"/> == <see cref="BaseLineFate.CurrentEnd"/>).</summary>
        Kept,

        /// <summary>
        /// The line was changed — its replacement is the current run [CurrentStart..CurrentEnd],
        /// shared by every deleted base line of one LCS change block.
        /// </summary>
        Changed,

        /// <summary>The line has no counterpart in CURRENT (0/0).</summary>
        Deleted,
    }

    /// <summary>
    /// The fate of one BASE line — index i of <see cref="LineCorrespondence.Fates"/> is base line
    /// i+1. For Kept: CurrentStart == CurrentEnd == the kept current line. For Changed: the shared
    /// replacement run [CurrentStart..CurrentEnd]. For Deleted: 0/0.
    /// </summary>
    public struct BaseLineFate
    {
        public LineFate Fate;

        /// <summary>First current line of this fate's target (Kept: the kept line k; Changed: first line of the replacement run); 0 for Deleted.</summary>
        public int CurrentStart;

        /// <summary>Last current line of this fate's target (Changed: last line of the replacement run); 0 for Deleted.</summary>
        public int CurrentEnd;
    }

    /// <summary>
    /// A pure insertion run in CURRENT — a maximal change block with no deletions
    /// (element-tracking-v2.plan.md §D3). The flanks are always KEPT base lines when nonzero, and 0
    /// at the file edges.
    /// </summary>
    public struct InsertionRun
    {
        /// <summary>First current line of the run (1-based).</summary>
        public int StartLine;

        /// <summary>Last current line of the run (1-based).</summary>
        public int EndLine;

        /// <summary>The last kept base line before the run (0 at the top edge / when nothing kept precedes it).</summary>
        public int AfterBaseLine;

        /// <summary>The next equal base line after the run (0 at the bottom edge / when none follows).</summary>
        public int BeforeBaseLine;
    }

    /// <summary>
    /// The BASE↔CURRENT line correspondence for one file (element-tracking-v2.plan.md §D3) — built
    /// from <see cref="LineDiff.EditScript"/>: the fate of every base line plus the pure insertion
    /// runs of CURRENT. Deterministic; capped inputs degrade to a proportional position-ratio
    /// correspondence with <see cref="Degraded"/> = true (all fates Kept, no insertion runs) — the
    /// source of §D8's tracking-degraded flag. Never throws.
    /// </summary>
    public class LineCorrespondence
    {
        /// <summary>True when the DP cap was exceeded and positional alignment was used instead (§D8).</summary>
        public bool Degraded;

        /// <summary>The fate of every BASE line — index i is base line i+1 (empty for an empty base text).</summary>
        public List<BaseLineFate> Fates { get; set; } = new List<BaseLineFate>();

        /// <summary>The pure insertion runs of CURRENT, in document order.</summary>
        public List<InsertionRun> InsertionRuns { get; set; } = new List<InsertionRun>();
    }

    /// <summary>
    /// The BASE↔CURRENT line correspondence engine (element-tracking-v2.plan.md §D3). Built from
    /// the existing LCS machinery (<see cref="LineDiff.EditScript"/> — terminator-insensitive
    /// comparison, "old side first" tie-break, 4M-cell cap): for every BASE line its fate in
    /// CURRENT — kept → current line k, changed → replacement run [k..m], or deleted — plus the
    /// pure insertion runs of CURRENT (insertion blocks attached to no preceding deletion), each
    /// with its position relative to the surrounding base lines. Capped inputs degrade and are
    /// flagged (§D8). Pure: no I/O, no UI; never throws.
    /// </summary>
    public static class LineMapping
    {
        /// <summary>
        /// Maps every line of <paramref name="baseText"/> onto <paramref name="currentText"/> and
        /// records CURRENT's pure insertion runs. Null/empty texts use zero-line semantics (an empty
        /// base text has no fates; an empty current text deletes everything). Never throws.
        /// </summary>
        public static LineCorrespondence Map(string baseText, string currentText)
        {
            var corr = new LineCorrespondence();
            int N = LineGeometry.CountLines(baseText);
            int M = LineGeometry.CountLines(currentText);

            List<EditOp> script = LineDiff.EditScript(baseText, currentText);
            if (script == null)
            {
                // Degraded (§D8): proportional position-ratio fates — the same formula as
                // LineDiff.MapLines. All Kept, no insertion runs; the caller flags every unit
                // tracking-degraded and suppresses user-owned detection.
                corr.Degraded = true;
                if (N > 0 && M > 0)
                {
                    int denom = N > 1 ? N - 1 : 1;
                    for (int i = 0; i < N; i++)
                    {
                        int j = (int)((long)i * (M - 1) / denom);
                        corr.Fates.Add(new BaseLineFate { Fate = LineFate.Kept, CurrentStart = j + 1, CurrentEnd = j + 1 });
                    }
                }
                else if (N > 0 && M == 0)
                {
                    // Defensive — unreachable through the cap check: nothing to map onto → all deleted.
                    for (int i = 0; i < N; i++)
                    {
                        corr.Fates.Add(new BaseLineFate { Fate = LineFate.Deleted, CurrentStart = 0, CurrentEnd = 0 });
                    }
                }

                return corr;
            }

            var fates = new List<BaseLineFate>(N);
            for (int i = 0; i < N; i++)
            {
                // Default: deleted. Equal ops and change blocks below overwrite the survivors.
                fates.Add(new BaseLineFate { Fate = LineFate.Deleted, CurrentStart = 0, CurrentEnd = 0 });
            }

            int len = script.Count;
            int k = 0;
            while (k < len)
            {
                EditOp op = script[k];
                if (op.Kind == EditOpKind.Equal)
                {
                    fates[op.OldLine - 1] = new BaseLineFate
                    {
                        Fate = LineFate.Kept,
                        CurrentStart = op.NewLine,
                        CurrentEnd = op.NewLine,
                    };
                    k++;
                    continue;
                }

                // A maximal change block: a run of non-Equal ops (deletions and/or insertions).
                int rs = k;
                while (k < len && script[k].Kind != EditOpKind.Equal)
                {
                    k++;
                }
                int re = k;

                int dCount = 0, iStart = 0, iEnd = 0;
                for (int m = rs; m < re; m++)
                {
                    if (script[m].Kind == EditOpKind.Delete)
                    {
                        dCount++;
                    }
                    else // Insert — contiguous within the block
                    {
                        if (iStart == 0)
                        {
                            iStart = script[m].NewLine;
                        }

                        iEnd = script[m].NewLine;
                    }
                }

                if (dCount > 0 && iStart > 0)
                {
                    // Change: every deleted base line of the block maps to the shared replacement run.
                    for (int m = rs; m < re; m++)
                    {
                        if (script[m].Kind == EditOpKind.Delete)
                        {
                            fates[script[m].OldLine - 1] = new BaseLineFate
                            {
                                Fate = LineFate.Changed,
                                CurrentStart = iStart,
                                CurrentEnd = iEnd,
                            };
                        }
                    }
                }
                else if (dCount == 0 && iStart > 0)
                {
                    // Pure insertion run. The block is maximal, so its flanks are the adjacent Equal
                    // ops' old lines — or 0 at a file edge.
                    corr.InsertionRuns.Add(new InsertionRun
                    {
                        StartLine = iStart,
                        EndLine = iEnd,
                        AfterBaseLine = rs > 0 ? script[rs - 1].OldLine : 0,
                        BeforeBaseLine = re < len ? script[re].OldLine : 0,
                    });
                }
            }

            corr.Fates = fates;
            return corr;
        }
    }
}
