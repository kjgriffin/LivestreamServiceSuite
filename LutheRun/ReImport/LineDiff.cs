using System;
using System.Collections.Generic;

namespace LutheRun.ReImport
{
    /// <summary>
    /// Line-level diff utility (plan §D5: "a Myers-style line diff … produces hunks for display
    /// and for hunk-level adopt/keep decisions on <c>CONFLICT</c> / <c>GENERATED_UPDATED</c>").
    /// Pure and deterministic — no I/O, no new dependencies (plan: "implement a small diff
    /// utility in LutheRun — no new NuGet dependency"): a classic LCS dynamic program over lines
    /// (the same technique <see cref="ChunkAligner"/> uses over chunks), grouped into change
    /// hunks with a small context window (git-diff style).
    /// <para>
    /// Line splitting treats CRLF, LF, and CR each as one line terminator, and line equality
    /// ignores the terminator — so a CRLF/LF-only rewrite of the same lines diffs as equal.
    /// The <see cref="Hunk.CurrentText"/> / <see cref="Hunk.NewText"/> text keeps each side's
    /// original line endings (byte-exact slices of the input), so hunk-level adopt/keep in the
    /// merge runner (W4.1) does not change the file's line endings.
    /// </para>
    /// </summary>
    public static class LineDiff
    {
        /// <summary>Context lines kept around each change (git-diff style).</summary>
        public const int DefaultContext = 3;

        /// <summary>
        /// Safety cap on the DP grid (N·M line cells). Past it the chunk bodies are too large for
        /// a fine diff and a single whole-body change hunk is returned instead (degraded mode).
        /// </summary>
        const long MaxDpCells = 4_000_000;

        /// <summary>One line of text plus its original terminator ("" for the last line).</summary>
        struct LineRec
        {
            public string Text;
            public string Term;
        }

        /// <summary>Diffs two texts line by line with the default context window.</summary>
        public static List<Hunk> Diff(string oldText, string newText)
        {
            return Diff(oldText, newText, DefaultContext);
        }

        /// <summary>
        /// Line-level diff of <paramref name="oldText"/> (OURS side) and <paramref name="newText"/>
        /// (THEIRS side) within one chunk. Returns a sequence of change hunks
        /// (<see cref="Hunk.IsChange"/> = true) in document order, each carrying at most
        /// <paramref name="contextLines"/> context lines on either side inline (git-diff style);
        /// two changes closer than the context window merge into one hunk. Equal texts → empty
        /// list. Null texts are treated as empty; only a negative context throws.
        /// </summary>
        public static List<Hunk> Diff(string oldText, string newText, int contextLines)
        {
            if (contextLines < 0)
                throw new ArgumentOutOfRangeException(nameof(contextLines));

            List<LineRec> o = SplitLines(oldText);
            List<LineRec> n = SplitLines(newText);

            if (SameLines(o, n))
            {
                return new List<Hunk>();
            }

            if ((long)o.Count * (long)n.Count > MaxDpCells)
            {
                return new List<Hunk> { WholeBodyHunk(o, n, oldText, newText) };
            }

            return BuildHunks(o, n, contextLines);
        }

        static bool SameLines(List<LineRec> o, List<LineRec> n)
        {
            if (o.Count != n.Count)
            {
                return false;
            }

            for (int i = 0; i < o.Count; i++)
            {
                if (!string.Equals(o[i].Text, n[i].Text, StringComparison.Ordinal))
                {
                    return false;
                }
            }

            return true;
        }

        /// <summary>
        /// Splits text into lines, each carrying its original terminator ("" for the last line).
        /// CRLF, LF, and CR each count as one terminator; concatenating Text+Term reproduces the
        /// input exactly. Null/empty text → one empty line.
        /// </summary>
        static List<LineRec> SplitLines(string text)
        {
            string s = text ?? "";
            var lines = new List<LineRec>();
            int start = 0;
            for (int i = 0; i < s.Length; i++)
            {
                char c = s[i];
                if (c != '\n' && c != '\r')
                {
                    continue;
                }

                string term;
                int next;
                if (c == '\r' && i + 1 < s.Length && s[i + 1] == '\n')
                {
                    term = "\r\n";
                    next = i + 2;
                }
                else if (c == '\n')
                {
                    term = "\n";
                    next = i + 1;
                }
                else
                {
                    term = "\r";
                    next = i + 1;
                }

                lines.Add(new LineRec { Text = s.Substring(start, i - start), Term = term });
                i = next - 1;
                start = next;
            }

            lines.Add(new LineRec { Text = s.Substring(start), Term = "" });
            return lines;
        }

        enum OpKind
        {
            Equal,
            Delete,
            Insert,
        }

        struct Op
        {
            public OpKind Kind;
            // The old/current-side line (valid for Equal and Delete).
            public LineRec ORec;
            // The new/theirs-side line (valid for Equal and Insert).
            public LineRec NRec;
        }

        static Hunk WholeBodyHunk(List<LineRec> o, List<LineRec> n, string oldText, string newText)
        {
            return new Hunk
            {
                IsChange = true,
                CurrentStartLine = o.Count == 0 ? 0 : 1,
                CurrentLineCount = o.Count,
                NewStartLine = n.Count == 0 ? 0 : 1,
                NewLineCount = n.Count,
                CurrentText = oldText ?? "",
                NewText = newText ?? "",
            };
        }

        /// <summary>
        /// LCS dynamic program over the two line sequences (terminator-insensitive); the traceback
        /// emits EQUAL / DELETE (OURS line) / INSERT (THEIRS line) ops. Deterministic: on a DP tie
        /// the OURS side is skipped first (the same backtrack rule as <see cref="ChunkAligner"/>).
        /// </summary>
        static List<Op> EditOps(List<LineRec> o, List<LineRec> n)
        {
            int N = o.Count, M = n.Count;
            int[,] dp = new int[N + 1, M + 1];
            for (int i = 1; i <= N; i++)
            {
                for (int j = 1; j <= M; j++)
                {
                    dp[i, j] = string.Equals(o[i - 1].Text, n[j - 1].Text, StringComparison.Ordinal)
                        ? dp[i - 1, j - 1] + 1
                        : (dp[i - 1, j] >= dp[i, j - 1] ? dp[i - 1, j] : dp[i, j - 1]);
                }
            }

            var ops = new List<Op>(N + M);
            int ti = N, tj = M;
            while (ti > 0 && tj > 0)
            {
                if (string.Equals(o[ti - 1].Text, n[tj - 1].Text, StringComparison.Ordinal))
                {
                    // Carry BOTH sides' records so each side's hunk text keeps its own terminator.
                    ops.Add(new Op { Kind = OpKind.Equal, ORec = o[ti - 1], NRec = n[tj - 1] });
                    ti--;
                    tj--;
                }
                else if (dp[ti - 1, tj] >= dp[ti, tj - 1])
                {
                    ops.Add(new Op { Kind = OpKind.Delete, ORec = o[ti - 1] });
                    ti--;
                }
                else
                {
                    ops.Add(new Op { Kind = OpKind.Insert, NRec = n[tj - 1] });
                    tj--;
                }
            }
            while (ti > 0)
            {
                ops.Add(new Op { Kind = OpKind.Delete, ORec = o[ti - 1] });
                ti--;
            }
            while (tj > 0)
            {
                ops.Add(new Op { Kind = OpKind.Insert, NRec = n[tj - 1] });
                tj--;
            }
            ops.Reverse();
            return ops;
        }

        /// <summary>
        /// Groups the edit ops into change hunks: every maximal change run (a run of non-Equal
        /// ops) becomes one hunk, padded inline with up to <paramref name="context"/> context
        /// lines on each side (git-diff style); context runs wider than the two windows are
        /// dropped, so distant changes stay separate hunks and close changes merge. Hunk text
        /// keeps the original line endings.
        /// </summary>
        static List<Hunk> BuildHunks(List<LineRec> o, List<LineRec> n, int context)
        {
            List<Op> ops;
            if (o.Count == 0)
            {
                ops = new List<Op>(n.Count);
                foreach (LineRec rec in n)
                {
                    ops.Add(new Op { Kind = OpKind.Insert, NRec = rec });
                }
            }
            else if (n.Count == 0)
            {
                ops = new List<Op>(o.Count);
                foreach (LineRec rec in o)
                {
                    ops.Add(new Op { Kind = OpKind.Delete, ORec = rec });
                }
            }
            else
            {
                ops = EditOps(o, n);
            }

            int len = ops.Count;

            // Mark the Equal ops that fall within contextLines of any change RUN (a maximal run of
            // non-Equal ops). Context on both sides of the run is kept, so close runs merge into
            // one hunk (their separating context stays) and distant runs stay separate hunks.
            bool[] keepEqual = new bool[len];
            int run = 0;
            while (run < len)
            {
                if (ops[run].Kind == OpKind.Equal)
                {
                    run++;
                    continue;
                }

                int rs = run;
                while (rs > 0 && ops[rs - 1].Kind != OpKind.Equal)
                {
                    rs--;
                }

                int re = run;
                while (re < len && ops[re].Kind != OpKind.Equal)
                {
                    re++;
                }

                for (int q = Math.Max(0, rs - context); q < Math.Min(len, re + context); q++)
                {
                    keepEqual[q] = true;
                }

                run = re;
            }

            // 1-based line number each op occupies on each side (0 for the absent side).
            int[] oldNo = new int[len];
            int[] newNo = new int[len];
            int on = 0, nn = 0;
            for (int i = 0; i < len; i++)
            {
                if (ops[i].Kind != OpKind.Insert)
                {
                    oldNo[i] = ++on;
                }

                if (ops[i].Kind != OpKind.Delete)
                {
                    newNo[i] = ++nn;
                }
            }

            var hunks = new List<Hunk>();
            int k = 0;
            while (k < len)
            {
                if (ops[k].Kind == OpKind.Equal && !keepEqual[k])
                {
                    k++;
                    continue;
                }

                int s = k;
                while (k < len && (ops[k].Kind != OpKind.Equal || keepEqual[k]))
                {
                    k++;
                }
                int e = k;

                bool anyChange = false;
                int curCount = 0, newCount = 0;
                for (int m = s; m < e; m++)
                {
                    Op op = ops[m];
                    if (op.Kind == OpKind.Equal)
                    {
                        curCount++;
                        newCount++;
                    }
                    else if (op.Kind == OpKind.Delete)
                    {
                        anyChange = true;
                        curCount++;
                    }
                    else
                    {
                        anyChange = true;
                        newCount++;
                    }
                }

                // Rejoin with the original terminators: a hunk's text is a byte-exact slice of
                // that side's input (except the terminator of the hunk's final line, which is the
                // line's own — i.e. exactly the bytes between the hunk's first and last lines).
                hunks.Add(new Hunk
                {
                    IsChange = anyChange,
                    CurrentStartLine = ops[s].Kind == OpKind.Insert ? 0 : oldNo[s],
                    CurrentLineCount = curCount,
                    NewStartLine = ops[s].Kind == OpKind.Delete ? 0 : newNo[s],
                    NewLineCount = newCount,
                    CurrentText = JoinWithTerminators(ops, s, e, includeInserts: false),
                    NewText = JoinWithTerminators(ops, s, e, includeInserts: true),
                });
            }

            return hunks;
        }

        static string JoinWithTerminators(List<Op> ops, int s, int e, bool includeInserts)
        {
            var sb = new System.Text.StringBuilder();
            for (int m = s; m < e; m++)
            {
                Op op = ops[m];
                // Each side emits only its own lines, with its own terminator. For Equal ops the
                // record is carried on both sides (ORec / NRec) so the old side keeps its own
                // line endings and the new side keeps its own — no cross-contamination.
                if (includeInserts && op.Kind != OpKind.Delete)
                {
                    sb.Append(op.NRec.Text).Append(op.NRec.Term);
                }
                else if (!includeInserts && op.Kind != OpKind.Insert)
                {
                    sb.Append(op.ORec.Text).Append(op.ORec.Term);
                }
            }

            return sb.ToString();
        }
    }
}
