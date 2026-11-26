using System;
using System.Collections.Generic;

namespace LutheRun.ReImport
{
    /// <summary>
    /// The status of one row in the three-way (BASE / CURRENT / NEW) line alignment
    /// (reimport-diff-engine-spec §3.1). A row is <see cref="Equal"/> only when all three cells
    /// are present and identical (terminator-insensitive); every other status is a change
    /// relative to ANY of the three references — "changedness" is reference-invariant, which is
    /// what lets <see cref="GroupHunks"/> and the split primitives stay reference-free (the
    /// display's reference selector changes coloring only, never the hunk list, spec §3.4).
    /// </summary>
    public enum ThreeWayStatus
    {
        Equal,
        ModifiedCurrent,
        ModifiedNew,
        ModifiedBoth,
        Conflict,
        AddedCurrent,
        AddedNew,
        AddedBoth,
        RemovedCurrent,
        RemovedNew,
        RemovedBoth,
    }

    /// <summary>
    /// One aligned row of the three-way line model (spec §3.1): one logical line position across
    /// BASE (the stored snapshot), CURRENT (the user's working text) and NEW (the new pipeline
    /// output).
    /// <para>
    /// <c>null</c> means the line is ABSENT on that side — not an empty line. A present cell
    /// carries the line's full text INCLUDING its original terminator (CRLF, LF or CR), so
    /// concatenating one pane's non-null cells in row order reproduces that pane's input text
    /// exactly (the reconstruction invariant, spec §4.8). Strip the trailing terminator for
    /// display; pass the stripped text to <see cref="CharDiff"/> for intra-line ranges.
    /// </summary>
    public sealed class ThreeWayLineRow
    {
        /// <summary>The BASE-side line (null = absent in BASE).</summary>
        public string Base { get; set; }

        /// <summary>The CURRENT-side line (null = absent in CURRENT).</summary>
        public string Current { get; set; }

        /// <summary>The NEW-side line (null = absent in NEW).</summary>
        public string New { get; set; }

        /// <summary>What happened at this row (see <see cref="ThreeWayStatus"/>).</summary>
        public ThreeWayStatus Status { get; set; }
    }

    /// <summary>
    /// A change hunk over the row list (spec §3.3): the inclusive span of merged change runs —
    /// NO context padding; the display renders each hunk's own window
    /// <c>[max(0, FirstRow − ctx), min(n − 1, LastRow + ctx)]</c>. Rows outside all hunk spans
    /// form the collapsed stretches behind the display's "+N" expanders.
    /// </summary>
    public sealed class ThreeWayHunk
    {
        /// <summary>0-based index of the hunk's first row (a changed row — the first run's first changed row).</summary>
        public int FirstRow { get; set; }

        /// <summary>0-based index of the hunk's last row, inclusive (a changed row).</summary>
        public int LastRow { get; set; }

        /// <summary>True when any row in the span has <see cref="ThreeWayStatus.Conflict"/>.</summary>
        public bool HasConflict { get; set; }
    }

    /// <summary>
    /// Three-way (BASE / CURRENT / NEW) line-level diff (reimport-diff-engine-spec §3.1–§3.4) —
    /// the row model the kdiff3-style three-pane viewer renders (W5.3). Pure and deterministic —
    /// no I/O, no new dependencies (house rule): two LCS dynamic programs over lines (the same
    /// DP as <see cref="LineDiff"/>, <see cref="CharDiff"/> and <see cref="ChunkAligner"/>, with
    /// the spec's "old first" tie-break — DELETE-then-INSERT for a replacement, §3.2 step 2)
    /// are zip-walked over the shared base lines into one row per logical line position
    /// (spec §3.2 decision table), plus hunk grouping (§3.3) and the
    /// user-driven split primitives (§3.4).
    /// <para>
    /// Line semantics follow <see cref="LineDiff"/>: CRLF, LF and CR each count as one line
    /// terminator, and line equality ignores the terminator (a line-ending-only rewrite diffs as
    /// Equal). One deliberate difference (spec §3.1): null/empty text is ZERO lines here (element
    /// absence is a real state and must not create phantom empty-line rows), where
    /// <see cref="LineDiff"/> yields one empty line (needed for byte-exact 2-way hunk slices).
    /// <para>
    /// The 2-way contract stays as-is and load-bearing: <see cref="LineDiff.Diff"/> still feeds
    /// <c>ElementDiff.Hunks</c> (hand-merge prefill / splice), and this type never replaces it.
    /// </summary>
    public static class ThreeWayLineDiff
    {
        /// <summary>Default context window for <see cref="GroupHunks"/> (git-diff style, same as <see cref="LineDiff.DefaultContext"/>).</summary>
        public const int DefaultContext = 3;

        /// <summary>
        /// Safety cap on each side's DP grid (base·side line cells). The same 4M value as
        /// <see cref="LineDiff.MaxDpCells"/> and <c>CharDiff</c>'s private cap, but carried here
        /// self-contained (house style: each diff utility owns its own DP and cap — no cross-use).
        /// Past it the pair degrades to positional alignment (spec §3.5).
        /// </summary>
        public const long MaxDpCells = 4_000_000;

        /// <summary>One line of text plus its original terminator ("" for the last line).</summary>
        struct LineRec
        {
            public string Text;
            public string Term;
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
            // The base-side line (valid for Equal and Delete).
            public LineRec ORec;
            // The other-side line (valid for Equal and Insert).
            public LineRec NRec;
        }

        enum BaseEventKind
        {
            Kept,
            Changed,
            Deleted,
        }

        /// <summary>
        /// One base line's fate in one side's edit script (spec §3.2 step 2): <see cref="Kept"/>
        /// (EQUAL), <see cref="Deleted"/> (DELETE with no attached INSERT run) or
        /// <see cref="Changed"/> (DELETE whose immediately-following INSERT run attached to it —
        /// <see cref="Replacements"/> in script order).
        /// </summary>
        sealed class BaseEvent
        {
            public BaseEventKind Kind;
            public LineRec BaseRec;
            public List<LineRec> Replacements; // non-null for Changed
        }

        /// <summary>
        /// One side's grouped edit script (spec §3.2 step 2): exactly one <see cref="BaseEvent"/>
        /// per base line in base order, plus the pure-insertion blocks keyed by insertion
        /// position 0..n (before base line 1 … after base line n; null = none there).
        /// </summary>
        sealed class SideScript
        {
            public List<BaseEvent> Events;
            public List<List<LineRec>> InsertBlocks;
        }

        /// <summary>
        /// Aligns <paramref name="baseText"/> (BASE — the stored snapshot),
        /// <paramref name="currentText"/> (CURRENT — the user's working text) and
        /// <paramref name="newText"/> (NEW — the new pipeline output) into one row per logical
        /// line position (spec §3.2 decision table). Equal texts → all
        /// <see cref="ThreeWayStatus.Equal"/> rows; null/empty texts contribute zero lines;
        /// line-ending-only rewrites diff as Equal. Each LCS pair honors
        /// <see cref="MaxDpCells"/> — past it that pair degrades to positional
        /// alignment (line i ↔ line i) instead of throwing (spec §3.5). Never throws for text
        /// inputs; deterministic (the spec's "old first" tie-break: DELETE-then-INSERT for a
        /// replacement, §3.2 step 2 — the same final alignment <see cref="LineDiff"/> yields).
        /// </summary>
        public static List<ThreeWayLineRow> Diff(string baseText, string currentText, string newText)
        {
            List<LineRec> b = SplitLines(baseText);
            List<LineRec> c = SplitLines(currentText);
            List<LineRec> n = SplitLines(newText);

            SideScript sc = (long)b.Count * (long)c.Count > MaxDpCells
                ? PositionalScript(b, c)
                : GroupEvents(LcsOps(b, c));
            SideScript sn = (long)b.Count * (long)n.Count > MaxDpCells
                ? PositionalScript(b, n)
                : GroupEvents(LcsOps(b, n));

            // Zip-walk the two event lists over base lines 1..n (spec §3.2 step 3): pure-insertion
            // blocks at position p first, then base line p+1's decision-table row(s).
            var rows = new List<ThreeWayLineRow>();
            for (int p = 0; p <= b.Count; p++)
            {
                EmitInsertions(rows, At(sc.InsertBlocks, p), At(sn.InsertBlocks, p));
                if (p < b.Count)
                {
                    EmitBaseLine(rows, sc.Events[p], sn.Events[p]);
                }
            }

            return rows;
        }

        /// <summary>
        /// Groups the rows into change hunks (spec §3.3): every maximal run of non-
        /// <see cref="ThreeWayStatus.Equal"/> rows is a change run; runs whose separating gap holds
        /// fewer than <c>2·contextLines</c> rows merge into one hunk, distant runs stay separate
        /// (the same rule as <see cref="LineDiff"/>). The hunk span is the merged changed rows — NO
        /// context padding (the display renders each hunk's own window). Rows outside all hunk
        /// spans are the collapsed stretches behind the display's "+N" expanders.
        /// </summary>
        public static List<ThreeWayHunk> GroupHunks(List<ThreeWayLineRow> rows, int contextLines = DefaultContext)
        {
            if (rows == null)
            {
                throw new ArgumentNullException(nameof(rows));
            }

            if (contextLines < 0)
            {
                throw new ArgumentOutOfRangeException(nameof(contextLines));
            }

            int n = rows.Count;
            var hunks = new List<ThreeWayHunk>();
            int p = 0;
            while (p < n)
            {
                if (rows[p].Status == ThreeWayStatus.Equal)
                {
                    p++;
                    continue;
                }

                int rs = p;
                while (p < n && rows[p].Status != ThreeWayStatus.Equal)
                {
                    p++;
                }

                int re = p - 1;
                if (hunks.Count > 0 && rs - hunks[hunks.Count - 1].LastRow - 1 < 2 * contextLines)
                {
                    ThreeWayHunk last = hunks[hunks.Count - 1];
                    last.LastRow = re;
                    last.HasConflict = last.HasConflict || HasConflict(rows, rs, re);
                    continue;
                }

                hunks.Add(new ThreeWayHunk
                {
                    FirstRow = rs,
                    LastRow = re,
                    HasConflict = HasConflict(rows, rs, re),
                });
            }

            return hunks;
        }

        /// <summary>
        /// True exactly when <paramref name="splitRow"/> is a valid split boundary for
        /// <paramref name="hunk"/> (spec §3.4): <c>FirstRow &lt; splitRow &lt;= LastRow</c> AND both
        /// halves keep at least one changed (non-Equal) row. <paramref name="splitRow"/> is a
        /// 0-based row index; the display offers one "split before N" button per true boundary
        /// (N = splitRow + 1). For a well-formed hunk (first and last row changed) every in-range
        /// boundary is valid; the false path guards caller-supplied spans. Throws like
        /// <see cref="Split"/> on nulls or an out-of-range splitRow.
        /// </summary>
        public static bool CanSplit(List<ThreeWayLineRow> rows, ThreeWayHunk hunk, int splitRow)
        {
            CheckSplitArgs(rows, hunk, splitRow);
            return ChangedSpan(rows, hunk.FirstRow, splitRow - 1) != null
                && ChangedSpan(rows, splitRow, hunk.LastRow) != null;
        }

        /// <summary>
        /// Splits <paramref name="hunk"/> at <paramref name="splitRow"/> (0-based row index, the
        /// first row of the right half) into two independent sub-hunks (spec §3.4), each trimmed
        /// to its own changed span — the unchanged rows between the two spans leave the hunks and
        /// render as the display's "+N" gap. Splitting is progressive: a sub-hunk can be split
        /// again with the same rule, down to one changed row per hunk (per-line decision
        /// granularity). Changedness is reference-invariant, so no reference parameter is needed.
        /// <para>
        /// Throws <see cref="ArgumentOutOfRangeException"/> for a splitRow outside
        /// <c>(FirstRow, LastRow]</c> or a split that leaves no changed row on one side (a guard —
        /// the UI only offers <see cref="CanSplit"/>-true boundaries), and
        /// <see cref="ArgumentNullException"/> for nulls (house style).
        /// </summary>
        public static (ThreeWayHunk Left, ThreeWayHunk Right) Split(List<ThreeWayLineRow> rows, ThreeWayHunk hunk, int splitRow)
        {
            CheckSplitArgs(rows, hunk, splitRow);

            var left = ChangedSpan(rows, hunk.FirstRow, splitRow - 1);
            var right = ChangedSpan(rows, splitRow, hunk.LastRow);
            if (left == null || right == null)
            {
                throw new ArgumentOutOfRangeException(nameof(splitRow));
            }

            return (MakeHunk(rows, left.Value.s, left.Value.e), MakeHunk(rows, right.Value.s, right.Value.e));
        }

        // --- private core -----------------------------------------------------------------

        /// <summary>
        /// Splits text into lines, each carrying its original terminator ("" for the last line);
        /// CRLF, LF and CR each count as one terminator, so concatenating Text+Term reproduces the
        /// input exactly. Unlike <see cref="LineDiff"/>, null/empty text yields ZERO lines (spec
        /// §3.1: element absence is a real state and must not create phantom empty-line rows).
        /// </summary>
        static List<LineRec> SplitLines(string text)
        {
            var lines = new List<LineRec>();
            string s = text ?? "";
            int start = 0;
            for (int i = 0; i < s.Length; i++)
            {
                char ch = s[i];
                if (ch != '\n' && ch != '\r')
                {
                    continue;
                }

                string term;
                int next;
                if (ch == '\r' && i + 1 < s.Length && s[i + 1] == '\n')
                {
                    term = "\r\n";
                    next = i + 2;
                }
                else if (ch == '\n')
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

            if (start < s.Length)
            {
                lines.Add(new LineRec { Text = s.Substring(start), Term = "" });
            }

            return lines;
        }

        /// <summary>
        /// LCS dynamic program over the two line sequences (terminator-insensitive); the traceback
        /// emits EQUAL / DELETE (base line) / INSERT (other line) ops in forward order.
        /// Deterministic: on a DP tie the traceback skips the OTHER side, so in forward order the
        /// base DELETE comes before the INSERT run (spec §3.2 step 2: the "old first" tie-break
        /// emits DELETE-then-INSERT for a replacement, and an INSERT run attaches to the
        /// immediately preceding DELETE). A fully replaced block therefore emits all DELETEs then
        /// all INSERTs — the same final alignment <see cref="LineDiff"/> produces through its
        /// "insert run attaches to the last DELETE" hunk builder.
        /// </summary>
        static List<Op> LcsOps(List<LineRec> baseLines, List<LineRec> other)
        {
            int N = baseLines.Count, M = other.Count;
            int[,] dp = new int[N + 1, M + 1];
            for (int i = 1; i <= N; i++)
            {
                for (int j = 1; j <= M; j++)
                {
                    dp[i, j] = string.Equals(baseLines[i - 1].Text, other[j - 1].Text, StringComparison.Ordinal)
                        ? dp[i - 1, j - 1] + 1
                        : (dp[i - 1, j] >= dp[i, j - 1] ? dp[i - 1, j] : dp[i, j - 1]);
                }
            }

            var ops = new List<Op>(N + M);
            int ti = N, tj = M;
            while (ti > 0 && tj > 0)
            {
                if (string.Equals(baseLines[ti - 1].Text, other[tj - 1].Text, StringComparison.Ordinal))
                {
                    // Carry BOTH sides' records so each pane's cell keeps its own terminator.
                    ops.Add(new Op { Kind = OpKind.Equal, ORec = baseLines[ti - 1], NRec = other[tj - 1] });
                    ti--;
                    tj--;
                }
                else if (dp[ti - 1, tj] > dp[ti, tj - 1])
                {
                    // Strict (not >=): on a tie the traceback takes the INSERT here, so the
                    // forward order is DELETE-then-INSERT and GroupEvents can attach the INSERT
                    // run to this base line's DELETE (spec §3.2 step 2).
                    ops.Add(new Op { Kind = OpKind.Delete, ORec = baseLines[ti - 1] });
                    ti--;
                }
                else
                {
                    ops.Add(new Op { Kind = OpKind.Insert, NRec = other[tj - 1] });
                    tj--;
                }
            }

            while (ti > 0)
            {
                ops.Add(new Op { Kind = OpKind.Delete, ORec = baseLines[ti - 1] });
                ti--;
            }

            while (tj > 0)
            {
                ops.Add(new Op { Kind = OpKind.Insert, NRec = other[tj - 1] });
                tj--;
            }

            ops.Reverse();
            return ops;
        }

        /// <summary>
        /// Groups one side's edit script into base events (spec §3.2 step 2): each base line is
        /// kept / deleted / changed (replaced by its INSERT run). An INSERT run attaches to the
        /// immediately preceding DELETE if one exists — the "base first" tie-break emits
        /// DELETE-then-INSERT for a replacement — otherwise it is a pure insertion at that
        /// position. Every base line appears exactly once, in base order, so the two sides' event
        /// lists are zip-walkable over the shared base index sequence.
        /// </summary>
        static SideScript GroupEvents(List<Op> ops)
        {
            var script = new SideScript
            {
                Events = new List<BaseEvent>(),
                InsertBlocks = new List<List<LineRec>>(),
            };
            List<LineRec> pending = null;
            foreach (Op op in ops)
            {
                if (op.Kind == OpKind.Insert)
                {
                    if (pending == null)
                    {
                        pending = new List<LineRec>();
                    }

                    pending.Add(op.NRec);
                    continue;
                }

                if (pending != null)
                {
                    AttachOrBlock(script, pending);
                    pending = null;
                }

                script.Events.Add(new BaseEvent
                {
                    Kind = op.Kind == OpKind.Equal ? BaseEventKind.Kept : BaseEventKind.Deleted,
                    BaseRec = op.ORec,
                });
            }

            if (pending != null)
            {
                AttachOrBlock(script, pending);
            }

            return script;
        }

        static void AttachOrBlock(SideScript script, List<LineRec> pending)
        {
            int position = script.Events.Count;
            if (position > 0 && script.Events[position - 1].Kind == BaseEventKind.Deleted)
            {
                BaseEvent ev = script.Events[position - 1];
                ev.Kind = BaseEventKind.Changed;
                ev.Replacements = pending;
                return;
            }

            AddBlock(script, position, pending);
        }

        static void AddBlock(SideScript script, int position, List<LineRec> block)
        {
            while (script.InsertBlocks.Count <= position)
            {
                script.InsertBlocks.Add(null);
            }

            script.InsertBlocks[position] = block;
        }

        static List<LineRec> At(List<List<LineRec>> blocks, int position)
        {
            return position < blocks.Count ? blocks[position] : null;
        }

        /// <summary>
        /// Degraded pair (spec §3.5): past <see cref="MaxDpCells"/> the side aligns
        /// positionally (line i ↔ line i) — equal lines kept, differing lines changed (replaced
        /// by the other side's line i), surplus base lines deleted, surplus other-side lines a
        /// trailing pure insertion. Statuses then derive from plain text equality.
        /// </summary>
        static SideScript PositionalScript(List<LineRec> baseLines, List<LineRec> other)
        {
            var script = new SideScript
            {
                Events = new List<BaseEvent>(baseLines.Count),
                InsertBlocks = new List<List<LineRec>>(),
            };
            int n = baseLines.Count, m = other.Count;
            for (int i = 0; i < n; i++)
            {
                if (i >= m)
                {
                    script.Events.Add(new BaseEvent { Kind = BaseEventKind.Deleted, BaseRec = baseLines[i] });
                }
                else if (string.Equals(baseLines[i].Text, other[i].Text, StringComparison.Ordinal))
                {
                    script.Events.Add(new BaseEvent { Kind = BaseEventKind.Kept, BaseRec = baseLines[i] });
                }
                else
                {
                    script.Events.Add(new BaseEvent
                    {
                        Kind = BaseEventKind.Changed,
                        BaseRec = baseLines[i],
                        Replacements = new List<LineRec> { other[i] },
                    });
                }
            }

            if (m > n)
            {
                var extra = new List<LineRec>(m - n);
                for (int i = n; i < m; i++)
                {
                    extra.Add(other[i]);
                }

                AddBlock(script, n, extra);
            }

            return script;
        }

        // --- decision table (spec §3.2 step 3) ---------------------------------------------

        static void EmitRow(List<ThreeWayLineRow> rows, LineRec? b, LineRec? c, LineRec? n, ThreeWayStatus status)
        {
            rows.Add(new ThreeWayLineRow
            {
                Base = b == null ? null : Join(b.Value),
                Current = c == null ? null : Join(c.Value),
                New = n == null ? null : Join(n.Value),
                Status = status,
            });
        }

        static string Join(LineRec rec)
        {
            return rec.Text + rec.Term;
        }

        /// <summary>
        /// Pure-insertion blocks at the same position (spec §3.2): one side only → Added* per
        /// line; both, identical sequences → AddedBoth; both, differing → Conflict per position
        /// (missing side null).
        /// </summary>
        static void EmitInsertions(List<ThreeWayLineRow> rows, List<LineRec> c, List<LineRec> n)
        {
            if (c == null && n == null)
            {
                return;
            }

            if (c == null)
            {
                foreach (LineRec line in n)
                {
                    EmitRow(rows, null, null, line, ThreeWayStatus.AddedNew);
                }

                return;
            }

            if (n == null)
            {
                foreach (LineRec line in c)
                {
                    EmitRow(rows, null, line, null, ThreeWayStatus.AddedCurrent);
                }

                return;
            }

            ThreeWayStatus st = SameSequence(c, n) ? ThreeWayStatus.AddedBoth : ThreeWayStatus.Conflict;
            int max = Math.Max(c.Count, n.Count);
            for (int i = 0; i < max; i++)
            {
                EmitRow(rows, null, i < c.Count ? c[i] : null, i < n.Count ? n[i] : null, st);
            }
        }

        /// <summary>
        /// One base line's decision-table row(s) (spec §3.2 step 3). The first replacement line
        /// of a kept/changed pair carries the base cell (Modified*); its extras are Added* rows.
        /// A deleted/changed pair is Conflict on the first row, Added* on the extras. Both-changed
        /// is ModifiedBoth when the replacement sequences are identical (the classifier already
        /// treats O == T ≠ B as GENERATED_UPDATED — not a conflict), Conflict otherwise.
        /// </summary>
        static void EmitBaseLine(List<ThreeWayLineRow> rows, BaseEvent ec, BaseEvent en)
        {
            LineRec b = ec.BaseRec;

            if (ec.Kind != BaseEventKind.Changed && en.Kind != BaseEventKind.Changed)
            {
                if (ec.Kind == BaseEventKind.Kept && en.Kind == BaseEventKind.Kept)
                {
                    EmitRow(rows, b, b, b, ThreeWayStatus.Equal);
                }
                else if (ec.Kind == BaseEventKind.Deleted && en.Kind == BaseEventKind.Kept)
                {
                    EmitRow(rows, b, null, b, ThreeWayStatus.RemovedCurrent);
                }
                else if (ec.Kind == BaseEventKind.Kept && en.Kind == BaseEventKind.Deleted)
                {
                    EmitRow(rows, b, b, null, ThreeWayStatus.RemovedNew);
                }
                else
                {
                    EmitRow(rows, b, null, null, ThreeWayStatus.RemovedBoth);
                }

                return;
            }

            if (ec.Kind == BaseEventKind.Changed && en.Kind == BaseEventKind.Changed)
            {
                List<LineRec> xs = ec.Replacements;
                List<LineRec> ys = en.Replacements;
                ThreeWayStatus st = SameSequence(xs, ys) ? ThreeWayStatus.ModifiedBoth : ThreeWayStatus.Conflict;
                int max = Math.Max(xs.Count, ys.Count);
                for (int i = 0; i < max; i++)
                {
                    EmitRow(rows, b, i < xs.Count ? xs[i] : null, i < ys.Count ? ys[i] : null, st);
                }

                return;
            }

            if (ec.Kind == BaseEventKind.Changed)
            {
                // New side kept (ModifiedCurrent) or deleted (Conflict).
                List<LineRec> xs = ec.Replacements;
                EmitRow(rows, b, xs[0], en.Kind == BaseEventKind.Kept ? b : null,
                    en.Kind == BaseEventKind.Kept ? ThreeWayStatus.ModifiedCurrent : ThreeWayStatus.Conflict);
                for (int i = 1; i < xs.Count; i++)
                {
                    EmitRow(rows, null, xs[i], null, ThreeWayStatus.AddedCurrent);
                }

                return;
            }

            // Current side kept (ModifiedNew) or deleted (Conflict).
            List<LineRec> repl = en.Replacements;
            EmitRow(rows, b, ec.Kind == BaseEventKind.Kept ? b : null, repl[0],
                ec.Kind == BaseEventKind.Kept ? ThreeWayStatus.ModifiedNew : ThreeWayStatus.Conflict);
            for (int i = 1; i < repl.Count; i++)
            {
                EmitRow(rows, null, null, repl[i], ThreeWayStatus.AddedNew);
            }
        }

        static bool SameSequence(List<LineRec> a, List<LineRec> b)
        {
            if (a.Count != b.Count)
            {
                return false;
            }

            for (int i = 0; i < a.Count; i++)
            {
                if (!string.Equals(a[i].Text, b[i].Text, StringComparison.Ordinal))
                {
                    return false;
                }
            }

            return true;
        }

        // --- split primitives (spec §3.4) ---------------------------------------------------

        static void CheckSplitArgs(List<ThreeWayLineRow> rows, ThreeWayHunk hunk, int splitRow)
        {
            if (rows == null)
            {
                throw new ArgumentNullException(nameof(rows));
            }

            if (hunk == null)
            {
                throw new ArgumentNullException(nameof(hunk));
            }

            if (splitRow <= hunk.FirstRow || splitRow > hunk.LastRow)
            {
                throw new ArgumentOutOfRangeException(nameof(splitRow));
            }
        }

        /// <summary>The first/last changed (non-Equal) row within [s, e], or null when the span has none.</summary>
        static (int s, int e)? ChangedSpan(List<ThreeWayLineRow> rows, int s, int e)
        {
            int first = -1;
            int last = -1;
            for (int r = s; r <= e; r++)
            {
                if (rows[r].Status == ThreeWayStatus.Equal)
                {
                    continue;
                }

                if (first < 0)
                {
                    first = r;
                }

                last = r;
            }

            return first < 0 ? null : (first, last);
        }

        static ThreeWayHunk MakeHunk(List<ThreeWayLineRow> rows, int s, int e)
        {
            return new ThreeWayHunk
            {
                FirstRow = s,
                LastRow = e,
                HasConflict = HasConflict(rows, s, e),
            };
        }

        static bool HasConflict(List<ThreeWayLineRow> rows, int s, int e)
        {
            for (int r = s; r <= e; r++)
            {
                if (rows[r].Status == ThreeWayStatus.Conflict)
                {
                    return true;
                }
            }

            return false;
        }
    }
}
