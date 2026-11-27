using System.Collections.Generic;
using System.Text;

using LutheRun.ReImport;

namespace SlideCreater
{
    /// <summary>
    /// The version a (sub-)hunk's lines are taken from in the merge product (round 5, D1):
    /// BASE (the stored snapshot), CURRENT (the user's working text) or NEW (the new pipeline
    /// output). A pick applies to the WHOLE hunk — every row in its span takes its line from
    /// the picked version; line-level granularity comes from splitting, not per-line picks.
    /// </summary>
    public enum HunkPick
    {
        Base,
        Current,
        New,
    }

    /// <summary>
    /// Where one line of the merge product came from (round 5) — the provenance kinds the
    /// composer and the merge display share (one computation feeds both):
    /// </summary>
    public enum MergeLineKind
    {
        /// <summary>Neutral — outside every hunk, or a non-decidable class's line.</summary>
        Ctx,

        /// <summary>Taken from the BASE cell of the row (explicit pick).</summary>
        FromBase,

        /// <summary>Taken from the CURRENT cell of the row (explicit pick).</summary>
        FromCurrent,

        /// <summary>Taken from the NEW cell of the row (explicit pick, or an unpicked GENERATED_UPDATED hunk's D4 default).</summary>
        FromNew,

        /// <summary>User-edited in the merge display — wins over every pick.</summary>
        User,

        /// <summary>A CONFLICT hunk with no explicit pick yet: on apply the classification default (CURRENT) stands in; the display shows the reference side's text.</summary>
        Unresolved,

        /// <summary>Not present in the result — the picked/default version has no line at this row (D2). The text is the ghost shown struck-through in the display.</summary>
        Dropped,
    }

    /// <summary>One line of the composed merge product: its aligned-row index, provenance kind, text and origin side.</summary>
    public sealed class MergeLine
    {
        /// <summary>The 0-based aligned row this line was derived from (one MergeLine per row; a multi-line user edit keeps both newlines in <see cref="Text"/>).</summary>
        public int Row;

        /// <summary>Where the line came from.</summary>
        public MergeLineKind Kind;

        /// <summary>The text that goes into the product (for <see cref="MergeLineKind.Dropped"/>, the ghost text for display only — it is excluded from the composed string).</summary>
        public string Text = "";

        /// <summary>The side the line was taken from (null for ctx / user / unresolved lines).</summary>
        public HunkPick? Origin;
    }

    /// <summary>
    /// The round-5 merge-product composer (plan D10) — pure and UI-side, so it is unit-testable
    /// headlessly: walks an element's three-way row model (<see cref="ElementDiff.ThreeWayLines"/>)
    /// in order and derives, per aligned row, the line that goes into the merged text plus its
    /// provenance. The pane (Phase D) and the composer share this one computation; only the
    /// UNRESOLVED lines' display text differs by mode (<see cref="ComposeMergeProvenance"/>'s
    /// <c>refSide</c>).
    /// <para>
    /// Rules per row: a user edit wins over everything (decidable classes); inside a hunk the
    /// explicit pick's cell is taken — or, with no pick yet, the classification default (D4/D6:
    /// CONFLICT → CURRENT, GENERATED_UPDATED → NEW, which is shown decided rather than
    /// unresolved); outside every hunk the unchanged line comes from CURRENT when present, else
    /// BASE, else NEW. Cells carry their original terminator (the row model's reconstruction
    /// invariant, engine spec §4.8), so a product composed entirely of one side's cells is that
    /// side's text byte-exact. Never throws for null/empty inputs.
    /// </para>
    /// </summary>
    public static class MergeProductComposer
    {
        /// <summary>The pick-map key for one (sub-)hunk: its 0-based row span — reference-invariant, so picks survive re-grouping.</summary>
        public static string HunkSpanKey(ThreeWayHunk h)
        {
            return h.FirstRow + "-" + h.LastRow;
        }

        /// <summary>True for the classes with per-hunk picks and line edits (CONFLICT / GENERATED_UPDATED).</summary>
        public static bool IsDecidable(ChunkClassification cls)
        {
            return cls == ChunkClassification.CONFLICT || cls == ChunkClassification.GENERATED_UPDATED;
        }

        /// <summary>
        /// The classification default a hunk resolves to when it carries no explicit pick (D4):
        /// GENERATED_UPDATED defaults to NEW; CONFLICT starts unresolved and its lines keep
        /// CURRENT on apply. Other classes are not decidable — the value is unused for them.
        /// </summary>
        public static HunkPick DefaultPick(ChunkClassification cls)
        {
            return cls == ChunkClassification.GENERATED_UPDATED ? HunkPick.New : HunkPick.Current;
        }

        /// <summary>
        /// The merged element text per D10 over the element's DEFAULT hunk grouping
        /// (<see cref="ElementDiff.ThreeWayHunks"/>).
        /// </summary>
        public static string ComposeMergeProduct(ElementDiff entry, Dictionary<string, HunkPick> picks, Dictionary<int, string> edits)
        {
            return ComposeMergeProduct(entry, entry == null ? null : entry.ThreeWayHunks, picks, edits);
        }

        /// <summary>
        /// The merged element text per D10 over an explicit effective hunk list (the user's
        /// manual splits / context re-grouping — the window passes its <c>EffectiveHunks</c>).
        /// Concatenates every non-dropped line of <see cref="ComposeMergeProvenance"/> in row order.
        /// </summary>
        public static string ComposeMergeProduct(ElementDiff entry, List<ThreeWayHunk> hunks, Dictionary<string, HunkPick> picks, Dictionary<int, string> edits)
        {
            var sb = new StringBuilder();
            foreach (MergeLine line in ComposeMergeProvenance(entry, hunks, picks, edits))
            {
                if (line.Kind == MergeLineKind.Dropped)
                {
                    continue; // D2: the explicit consequence of the pick — not in the product
                }

                sb.Append(line.Text);
            }

            return sb.ToString();
        }

        /// <summary>
        /// The shared per-line computation (plan Phase A): one <see cref="MergeLine"/> per aligned
        /// row of <paramref name="entry"/>, in row order, over the given effective hunk list.
        /// <para>
        /// <paramref name="refSide"/> switches UNRESOLVED lines into display mode: their text is
        /// the reference side's cell (the merge pane shows what you are looking at) instead of
        /// the classification default the apply will use — composition passes null.
        /// </para>
        /// </summary>
        public static List<MergeLine> ComposeMergeProvenance(
            ElementDiff entry,
            List<ThreeWayHunk> hunks,
            Dictionary<string, HunkPick> picks,
            Dictionary<int, string> edits,
            HunkPick? refSide = null)
        {
            var out_ = new List<MergeLine>();
            if (entry == null)
            {
                return out_;
            }

            List<ThreeWayLineRow> rows = entry.ThreeWayLines ?? new List<ThreeWayLineRow>();
            List<ThreeWayHunk> hs = hunks ?? new List<ThreeWayHunk>();
            ChunkClassification cls = entry.Classification;
            bool decidable = IsDecidable(cls);

            for (int r = 0; r < rows.Count; r++)
            {
                ThreeWayLineRow row = rows[r];

                // User edits win over everything (decidable classes only) — even outside hunks.
                if (decidable && edits != null && edits.TryGetValue(r, out string edit))
                {
                    out_.Add(new MergeLine { Row = r, Kind = MergeLineKind.User, Text = edit ?? "", Origin = null });
                    continue;
                }

                ThreeWayHunk h = HunkAt(hs, r);
                if (h == null || !decidable)
                {
                    // Outside every hunk (or a non-decidable class): the unchanged line — CURRENT's
                    // cell when present (the product is a modification of the project text), else
                    // BASE, else NEW. Equal rows are content-identical across sides; only their
                    // terminators can differ, and the current one stands.
                    out_.Add(new MergeLine { Row = r, Kind = MergeLineKind.Ctx, Text = row.Current ?? FirstPresent(row), Origin = null });
                    continue;
                }

                if (picks != null && picks.TryGetValue(HunkSpanKey(h), out HunkPick pick))
                {
                    // Explicit pick: the picked side's cell — or dropped when that side has no line here (D2).
                    string cell = Cell(row, pick);
                    if (cell == null)
                    {
                        out_.Add(new MergeLine { Row = r, Kind = MergeLineKind.Dropped, Text = FirstPresent(row), Origin = pick });
                    }
                    else
                    {
                        out_.Add(new MergeLine { Row = r, Kind = KindFor(pick), Text = cell, Origin = pick });
                    }

                    continue;
                }

                if (cls == ChunkClassification.GENERATED_UPDATED)
                {
                    // D4: an unpicked GENERATED_UPDATED hunk is implicitly NEW — shown decided, not unresolved.
                    string cell = row.New;
                    if (cell == null)
                    {
                        out_.Add(new MergeLine { Row = r, Kind = MergeLineKind.Dropped, Text = FirstPresent(row), Origin = HunkPick.New });
                    }
                    else
                    {
                        out_.Add(new MergeLine { Row = r, Kind = MergeLineKind.FromNew, Text = cell, Origin = HunkPick.New });
                    }

                    continue;
                }

                // CONFLICT with no explicit pick — unresolved.
                if (refSide != null)
                {
                    // Display mode: show the reference side's text (the pane's red ⚡ lines).
                    string refCell = Cell(row, refSide.Value);
                    out_.Add(new MergeLine { Row = r, Kind = MergeLineKind.Unresolved, Text = refCell ?? FirstPresent(row), Origin = null });
                }
                else
                {
                    // Apply mode (D6): the classification default stands in — CURRENT.
                    string cell = row.Current;
                    if (cell == null)
                    {
                        out_.Add(new MergeLine { Row = r, Kind = MergeLineKind.Dropped, Text = FirstPresent(row), Origin = HunkPick.Current });
                    }
                    else
                    {
                        out_.Add(new MergeLine { Row = r, Kind = MergeLineKind.Unresolved, Text = cell, Origin = null });
                    }
                }
            }

            return out_;
        }

        // --- private core ---------------------------------------------------------------

        /// <summary>The effective hunk containing row <paramref name="r"/>, or null (hunks are disjoint and ordered).</summary>
        static ThreeWayHunk HunkAt(List<ThreeWayHunk> hunks, int r)
        {
            for (int i = 0; i < hunks.Count; i++)
            {
                if (r >= hunks[i].FirstRow && r <= hunks[i].LastRow)
                {
                    return hunks[i];
                }
            }

            return null;
        }

        /// <summary>The row's cell on the given side (null = absent there).</summary>
        static string Cell(ThreeWayLineRow row, HunkPick side)
        {
            switch (side)
            {
                case HunkPick.Base:
                    return row.Base;

                case HunkPick.Current:
                    return row.Current;

                default:
                    return row.New;
            }
        }

        /// <summary>The first present cell of a row (BASE, then CURRENT, then NEW) — the ghost text for dropped lines and the fallback when a side is absent. Public: the merge display (Phase D) needs it for its per-class ghost/override rules.</summary>
        public static string FirstPresent(ThreeWayLineRow row)
        {
            if (row.Base != null)
            {
                return row.Base;
            }

            if (row.Current != null)
            {
                return row.Current;
            }

            return row.New ?? "";
        }

        static MergeLineKind KindFor(HunkPick side)
        {
            switch (side)
            {
                case HunkPick.Base:
                    return MergeLineKind.FromBase;

                case HunkPick.Current:
                    return MergeLineKind.FromCurrent;

                default:
                    return MergeLineKind.FromNew;
            }
        }
    }
}
