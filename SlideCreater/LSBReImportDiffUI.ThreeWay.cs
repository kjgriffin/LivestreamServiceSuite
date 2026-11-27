using LutheRun.ReImport;

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;

namespace SlideCreater
{
    /// <summary>
    /// W5.3 (round 4, Style B) — the kdiff3-style three-pane (BASE | CURRENT | NEW) row-triple
    /// viewer: every rendered item is one aligned row across all three panes (or a full-width
    /// hunk header / "+N" collapse / grey element-boundary separator), so the panes stay
    /// line-aligned by construction — no cross-pane scroll sync. The reference selector changes
    /// COLORING ONLY, never the hunk list (spec §3.4); the context combo re-runs
    /// <see cref="ThreeWayLineDiff.GroupHunks"/> per render; user-driven splits splice
    /// <see cref="ThreeWayLineDiff.Split"/> results into a per-element manual hunk list keyed by
    /// the (reference, context) snapshot it was created under. Round 5 decision state: per-
    /// (sub-)hunk version picks live in <see cref="ElementUiState.HunkPicks"/> (span-keyed; D3
    /// inheritance on split), and the hunk headers carry the pick controls from Phase C — the
    /// round-4 decision cards are retired. Round 5 Phase B: right-clicking any line opens the
    /// R5-1 split menu ("split hunk before/after this line", enabled per
    /// <see cref="ThreeWayLineDiff.CanSplit"/>; the header's ⎇ buttons stay alongside as the
    /// quick path), and after a split consecutive hunk context windows are clamped to a shared
    /// midpoint boundary so no row renders under two hunks (D11 — the mockup's buildItems5).
    /// Round 5 Phase C: decidable hunk headers (CONFLICT / GENERATED_UPDATED) carry the R5-2 pick
    /// control — a segmented BASE / CUR / NEW control plus a status pill ("✓ from X" / "⚡ unresolved"),
    /// wired through <see cref="SetHunkPick"/> (D14: setting a version clears line edits inside the
    /// span; clearing keeps them), and the decision label reports the live unresolved count (D6).
    /// </summary>
    public partial class LSBReImportDiffUI : Window
    {
        // ── Style B palette (reimport-diff-mockups\round4\diff.css, exact) ─────────

        // Tunable line backgrounds — the "Colors…" picker writes these three; the character
        // marks and edges below stay at their locked values. The brushes are deliberately not
        // frozen: the picker reassigns their Color (the R3-5 pattern). The modified family has
        // two hues (purple default / blue toggle) — the picker tunes whichever is active.
        private static readonly Color LineAddedDefault = Color.FromRgb(0xE7, 0xF6, 0xED);
        private static readonly Color LineModifiedPurpleDefault = Color.FromRgb(0xF4, 0xF0, 0xFB);
        private static readonly Color LineModifiedBlueDefault = Color.FromRgb(0xEE, 0xF4, 0xFD);
        private static readonly Color LineRemovedDefault = Color.FromRgb(0xFD, 0xEC, 0xEC);

        private readonly SolidColorBrush LineAddedBrush = new SolidColorBrush(LineAddedDefault);
        private readonly SolidColorBrush LineModifiedPurpleBrush = new SolidColorBrush(LineModifiedPurpleDefault);
        private readonly SolidColorBrush LineModifiedBlueBrush = new SolidColorBrush(LineModifiedBlueDefault);
        private readonly SolidColorBrush LineRemovedBrush = new SolidColorBrush(LineRemovedDefault);

        /// <summary>The modified-line background for the currently selected hue.</summary>
        private SolidColorBrush ActiveModLineBrush
        {
            get { return _modifiedHueBlue ? LineModifiedBlueBrush : LineModifiedPurpleBrush; }
        }

        // Locked values (diff.css) — not tunable in v1.
        private static readonly Color CtxBg = Color.FromRgb(0xFB, 0xFC, 0xFD);
        private static readonly Color CtxFg = Color.FromRgb(0x37, 0x41, 0x51);
        private static readonly Color GapBg = Color.FromRgb(0xF4, 0xF5, 0xF7);
        private static readonly Color GapFg = Color.FromRgb(0xC3, 0xC9, 0xD1);

        private static readonly Color AddEdge = Color.FromRgb(0x22, 0xC5, 0x5E);
        private static readonly Color AddFg = Color.FromRgb(0x14, 0x53, 0x2D);
        private static readonly Color AddMark = Color.FromRgb(0xD7, 0xF0, 0xDF);
        private static readonly Color AddMarkFg = Color.FromRgb(0x16, 0x65, 0x34);

        private static readonly Color DelEdge = Color.FromRgb(0xEF, 0x44, 0x44);
        private static readonly Color DelMark = Color.FromRgb(0xFB, 0xE0, 0xE0);
        private static readonly Color DelMarkFg = Color.FromRgb(0xB9, 0x1C, 0x1C);

        private static readonly Color ModPurpleEdge = Color.FromRgb(0x7C, 0x3A, 0xED);
        private static readonly Color ModPurpleMark = Color.FromRgb(0xE4, 0xD9, 0xF7);
        private static readonly Color ModPurpleMarkFg = Color.FromRgb(0x5B, 0x21, 0xB6);

        private static readonly Color ModBlueEdge = Color.FromRgb(0x25, 0x63, 0xEB);
        private static readonly Color ModBlueMark = Color.FromRgb(0xD8, 0xE6, 0xFB);
        private static readonly Color ModBlueMarkFg = Color.FromRgb(0x1D, 0x4E, 0xD8);

        private static readonly Color ConflictEdge = Color.FromRgb(0xEF, 0x44, 0x44);
        private static readonly Color SepRule = Color.FromRgb(0xC9, 0xCC, 0xD1);

        // Gutter colors (diff.css .gut variants).
        private static readonly Color GutterDefault = Color.FromRgb(0xB3, 0xB9, 0xC2);
        private static readonly Color GutterGap = Color.FromRgb(0xCD, 0xD2, 0xD9);
        private static readonly Color GutterAdd = Color.FromRgb(0x4F, 0xA0, 0x6A);
        private static readonly Color GutterDel = Color.FromRgb(0xD9, 0x8A, 0x8A);

        // Chrome (toolbar / hunk header / collapse / separator / pane headers).
        private static readonly Color HunkHeaderBg = Color.FromRgb(0x2F, 0x35, 0x40);
        private static readonly Color HunkHeaderText = Color.FromRgb(0xE5, 0xE7, 0xEB);
        private static readonly Color HunkHeaderHighlight = Color.FromRgb(0xFB, 0xBF, 0x24);
        private static readonly Color SplitButtonBg = Color.FromRgb(0x3B, 0x42, 0x52);
        private static readonly Color SplitButtonBorder = Color.FromRgb(0x4B, 0x55, 0x63);

        // Round 5 Phase C (R5-2): the per-hunk version pick control + status pill on the dark hunk header.
        private static readonly Color PickSegBg = Color.FromRgb(0x26, 0x2C, 0x37);
        private static readonly Color PickSegActiveFg = Color.FromRgb(0x1F, 0x29, 0x37); // dark text on the amber active segment
        private static readonly Color PillOkBg = Color.FromRgb(0x14, 0x35, 0x1F);
        private static readonly Color PillOkFg = Color.FromRgb(0x86, 0xEF, 0xAC);
        private static readonly Color PillOkBorder = Color.FromRgb(0x16, 0x65, 0x34);
        private static readonly Color PillBadBg = Color.FromRgb(0x45, 0x1A, 0x1A);
        private static readonly Color PillBadFg = Color.FromRgb(0xFC, 0xA5, 0xA5);
        private static readonly Color PillBadBorder = Color.FromRgb(0x7F, 0x1D, 0x1D);
        private static readonly Color CollapseBg = Color.FromRgb(0xEE, 0xF0, 0xF3);
        private static readonly Color CollapseFg = Color.FromRgb(0x47, 0x55, 0x69);
        private static readonly Color SeparatorBg = Color.FromRgb(0xF1, 0xF2, 0xF4);
        private static readonly Color SeparatorLabel = Color.FromRgb(0x8A, 0x8F, 0x97);
        private static readonly Color PaneHeaderBg = Color.FromRgb(0xF7, 0xF8, 0xFA);
        private static readonly Color PaneHeaderText = Color.FromRgb(0x6B, 0x72, 0x80);
        private static readonly Color GridGapBg = Color.FromRgb(0xE6, 0xE8, 0xEB);

        // ── intra-line char diff (port of the round-4 oracle's charDiff) ────────────

        /// <summary>One run of a character-level diff: unchanged / deleted-from-reference / added-in-pane.</summary>
        private enum CharTokenKind { Same, Del, Add }

        private sealed class CharToken
        {
            public CharTokenKind Kind;
            public string Text;
        }

        /// <summary>
        /// The oracle's capped-LCS character diff (r4.js <c>charDiff</c>): an interleaved
        /// same/del/add token sequence over (<paramref name="refText"/>, <paramref name="paneText"/>).
        /// Past 200k cells the pair degrades to "whole text unchanged" (no marks); on a DP tie
        /// the REFERENCE side is consumed first — the engine's "old first" convention. The pure
        /// engine <see cref="CharDiff.ChangedRegionsPaired"/> can't interleave del runs, so this
        /// port lives here with its own cap (house style: each diff utility owns its own DP).
        /// </summary>
        private static List<CharToken> CharTokens(string refText, string paneText)
        {
            if (refText == paneText)
            {
                return new List<CharToken> { new CharToken { Kind = CharTokenKind.Same, Text = paneText } };
            }

            int n = refText.Length;
            int m = paneText.Length;
            if ((long)n * (long)m > 200_000)
            {
                return new List<CharToken> { new CharToken { Kind = CharTokenKind.Same, Text = paneText } };
            }

            var dp = new int[n + 1, m + 1];
            for (int a = n - 1; a >= 0; a--)
            {
                for (int b = m - 1; b >= 0; b--)
                {
                    dp[a, b] = refText[a] == paneText[b]
                        ? dp[a + 1, b + 1] + 1
                        : Math.Max(dp[a + 1, b], dp[a, b + 1]);
                }
            }

            var tokens = new List<CharToken>();
            void push(CharTokenKind kind, string s)
            {
                CharToken last = tokens.Count > 0 ? tokens[tokens.Count - 1] : null;
                if (last != null && last.Kind == kind)
                {
                    last.Text += s;
                }
                else
                {
                    tokens.Add(new CharToken { Kind = kind, Text = s });
                }
            }

            int i = 0, j = 0;
            while (i < n && j < m)
            {
                if (refText[i] == paneText[j])
                {
                    push(CharTokenKind.Same, refText[i].ToString());
                    i++;
                    j++;
                }
                else if (dp[i + 1, j] >= dp[i, j + 1])
                {
                    push(CharTokenKind.Del, refText[i].ToString()); // in the reference, not in the pane
                    i++;
                }
                else
                {
                    push(CharTokenKind.Add, paneText[j].ToString()); // in the pane, not in the reference
                    j++;
                }
            }

            while (i < n)
            {
                push(CharTokenKind.Del, refText[i].ToString());
                i++;
            }
            while (j < m)
            {
                push(CharTokenKind.Add, paneText[j].ToString());
                j++;
            }

            return tokens;
        }

        // ── per-cell state vs the chosen reference (the oracle's cellState) ───────────

        /// <summary>One pane cell of one row relative to the selected reference.</summary>
        private enum TwCellState { Gap, Del, Add, Ctx, Mod }

        /// <summary>The rendered content of one pane cell: its state + display text (+ char tokens when marks are on).</summary>
        private sealed class CellSpec
        {
            public TwCellState State;
            public string Text;          // stripped of terminator (Del cells ghost the reference text)
            public List<CharToken> Tokens; // null = no intra-line marks for this cell
        }

        /// <summary>The row's cell on one side, or null when that side has no line there.</summary>
        private static string CellOf(ThreeWayLineRow row, int pane)
        {
            switch (pane)
            {
                case 1: return row.Current;
                case 2: return row.New;
                default: return row.Base;
            }
        }

        /// <summary>Strips the trailing terminator (CRLF / LF / CR) for display and char diffs.</summary>
        private static string StripTerm(string line)
        {
            if (line == null)
            {
                return "";
            }

            int end = line.Length;
            if (end > 0 && line[end - 1] == '\n')
            {
                end--;
                if (end > 0 && line[end - 1] == '\r')
                {
                    end--;
                }
            }
            else if (end > 0 && line[end - 1] == '\r')
            {
                end--;
            }

            return line.Substring(0, end);
        }

        /// <summary>
        /// The oracle's pure per-cell state: both sides absent → gap; the pane dropped the
        /// reference's line → del (ghost it); the reference lacks the line → add; the reference
        /// pane itself → ctx; otherwise terminator-insensitive text equality decides ctx/mod.
        /// </summary>
        private CellSpec MakeCellSpec(ThreeWayLineRow row, int pane)
        {
            string pText = CellOf(row, pane);
            string rText = CellOf(row, (int)_referenceSide);

            var spec = new CellSpec();
            if (pText == null && rText == null)
            {
                spec.State = TwCellState.Gap;
                return spec;
            }

            if (pText == null)
            {
                spec.State = TwCellState.Del;
                spec.Text = StripTerm(rText); // ghost the reference text
                return spec;
            }

            string pStripped = StripTerm(pText);
            if (rText == null)
            {
                spec.State = TwCellState.Add;
                spec.Text = pStripped;
                if (_charMarks)
                {
                    // The oracle marks an add cell's whole line (charDiff("", text)).
                    spec.Tokens = new List<CharToken> { new CharToken { Kind = CharTokenKind.Add, Text = pStripped } };
                }
                return spec;
            }

            if (pane == (int)_referenceSide || pStripped == StripTerm(rText))
            {
                spec.State = TwCellState.Ctx;
                spec.Text = pStripped;
                return spec;
            }

            spec.State = TwCellState.Mod;
            spec.Text = pStripped;
            if (_charMarks)
            {
                // The mod char-diff base is the reference row's text (or "" when it has none).
                spec.Tokens = CharTokens(StripTerm(rText), pStripped);
            }
            return spec;
        }

        // ── the three-pane viewer (toolbar lives in BuildPanes' header row) ───────────

        /// <summary>
        /// The kdiff3-style row-triple grid for <paramref name="entry"/>: a pane-header row
        /// (REF badge + line count per side) over one shared ScrollViewer — every item is a
        /// full-width separator / hunk header / "+N" collapse or a three-cell data row, so the
        /// panes are aligned by construction. Rebuilt from scratch on every render (reference,
        /// context, splits, collapses and colors all re-derive the item stream; the per-pane
        /// line-number counters restart at zero each time — the oracle's state-driven re-render).
        /// </summary>
        private FrameworkElement MakeThreeWayViewer(ElementDiff entry)
        {
            List<ThreeWayLineRow> rows = entry.ThreeWayLines ?? new List<ThreeWayLineRow>();
            ElementUiState s = StateFor(entry);

            string[] ctxBefore;
            string[] ctxAfter;
            LocateFileContext(entry, out ctxBefore, out ctxAfter);

            var root = new Grid();
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // pane headers
            root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) }); // body

            // Pane headers: one per side — the REF badge on the selected reference, then the
            // side's line count (that side's chunk text).
            var headGrid = new Grid();
            for (int i = 0; i < 3; i++)
            {
                headGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            }

            string[] sideTexts = { entry.BaseText ?? "", entry.CurrentText ?? "", entry.NewText ?? "" };
            string[] labels = { "BASE", "CURRENT", "NEW" };
            for (int i = 0; i < 3; i++)
            {
                var cell = new Border
                {
                    Background = new SolidColorBrush(PaneHeaderBg),
                    Padding = new Thickness(12, 6, 12, 6),
                };

                var head = new StackPanel { Orientation = Orientation.Horizontal };
                if (i == (int)_referenceSide)
                {
                    head.Children.Add(new Border
                    {
                        Background = new SolidColorBrush(PaneHeaderText),
                        CornerRadius = new CornerRadius(4),
                        Padding = new Thickness(6, 1, 6, 1),
                        Margin = new Thickness(0, 0, 8, 0),
                        VerticalAlignment = VerticalAlignment.Center,
                        Child = new TextBlock
                        {
                            Text = "REF",
                            FontSize = 9,
                            FontWeight = FontWeights.Bold,
                            Foreground = Brushes.White,
                        },
                    });
                }

                head.Children.Add(new TextBlock
                {
                    Text = labels[i],
                    FontSize = 11,
                    FontWeight = FontWeights.Bold,
                    Foreground = new SolidColorBrush(PaneHeaderText),
                    VerticalAlignment = VerticalAlignment.Center,
                });
                head.Children.Add(new TextBlock
                {
                    Text = CountLines(sideTexts[i]) + " lines",
                    FontSize = 11,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = new SolidColorBrush(Color.FromRgb(0x9C, 0xA3, 0xAF)),
                    HorizontalAlignment = HorizontalAlignment.Right,
                    VerticalAlignment = VerticalAlignment.Center,
                });

                cell.Child = head;
                Grid.SetColumn(cell, i);
                headGrid.Children.Add(cell);
            }
            Grid.SetRow(headGrid, 0);
            root.Children.Add(headGrid);

            // Body: one shared ScrollViewer over the item host — the #E6E8EB background shows
            // through the items' half-pixel margins as the 1px gap-grid lines.
            var host = new StackPanel { Background = new SolidColorBrush(GridGapBg) };
            int[] counters = { 0, 0, 0 };
            RenderItems(entry, s, rows, ctxBefore, ctxAfter, host, counters);

            var sv = new ScrollViewer
            {
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                Content = host,
            };
            Grid.SetRow(sv, 1);
            root.Children.Add(sv);
            return root;
        }

        /// <summary>
        /// The file context around the element — one canonical ctxBefore/ctxAfter sequence from
        /// the first whole file in which the element's span is locatable (priority NEW &gt;
        /// CURRENT &gt; BASE): the exact marker range via <see cref="XenonMarkerParser.TryFindSpan"/>
        /// when present, else the chunk's stored line hint on the side it was parsed from. The
        /// sequence renders identically in all three panes (it exists in every file).
        /// </summary>
        private void LocateFileContext(ElementDiff entry, out string[] before, out string[] after)
        {
            before = new string[0];
            after = new string[0];

            if (entry.Chunk == null || _report == null || _report.Result == null)
            {
                return;
            }

            ReferenceSide[] order = { ReferenceSide.New, ReferenceSide.Current, ReferenceSide.Base };
            foreach (ReferenceSide side in order)
            {
                string text = WholeTextFor(side);
                if (text == null)
                {
                    continue;
                }

                int startLine = 1;
                int endLine = 1;
                bool found = false;
                if (!string.IsNullOrEmpty(entry.Chunk.Id) &&
                    XenonMarkerParser.TryFindSpan(text, entry.Chunk.Id, out startLine, out endLine))
                {
                    found = true; // markers found in THIS file — exact span
                }
                else if (entry.Chunk.LineStart > 0 && entry.Chunk.LineEnd >= entry.Chunk.LineStart &&
                         StoredHintAppliesTo(entry, side))
                {
                    startLine = entry.Chunk.LineStart;
                    endLine = entry.Chunk.LineEnd;
                    found = true; // stored hint — only on the side it was parsed from
                }

                if (!found)
                {
                    continue;
                }

                string[] lines = SplitLines(text);
                int n = lines.Length;
                int s0 = Math.Max(1, startLine);
                int e0 = endLine < s0 ? s0 : Math.Min(n, endLine);

                before = new string[s0 - 1];
                Array.Copy(lines, 0, before, 0, s0 - 1);
                after = new string[n - e0];
                Array.Copy(lines, e0, after, 0, n - e0);
                return;
            }
        }

        /// <summary>
        /// The ordered item stream for one element (the oracle's buildItems — always fold):
        /// file context above (hidden top lines first when expanded), the "element begins"
        /// separator, each hunk's own window [max(0, s−ctx), min(n−1, e+ctx)] with its header and
        /// inter-window gap collapses, the tail collapse, the "element ends" separator, then the
        /// file context below (context lines first). Expanded stretches come from
        /// <see cref="ElementUiState.OpenStretches"/>; toggling one re-renders the whole viewer.
        /// </summary>
        private void RenderItems(ElementDiff entry, ElementUiState s, List<ThreeWayLineRow> rows,
            string[] ctxBefore, string[] ctxAfter, StackPanel host, int[] counters)
        {
            int n = rows.Count;
            int ctx = _contextLines;
            List<ThreeWayHunk> spans = EffectiveHunks(entry, s);

            // The oracle's del gutter is the ghosted line's ordinal in the REFERENCE side's own
            // line sequence (row[RK[ref]] + 1) — a static row-model value, independent of which
            // stretches are currently collapsed. refBefore[r] = count of non-null reference cells
            // in rows[0..r-1], so a del at r shows refBefore[r] + 1.
            int refPane = (int)_referenceSide;
            var refBefore = new int[n];
            int acc = 0;
            for (int r = 0; r < n; r++)
            {
                refBefore[r] = acc;
                if (CellOf(rows[r], refPane) != null)
                {
                    acc++;
                }
            }

            if (ctxBefore.Length > ctx)
            {
                string key = "above";
                int count = ctxBefore.Length - ctx;
                if (s.OpenStretches.Contains(key))
                {
                    for (int i = 0; i < count; i++)
                    {
                        AppendFileCtxRow(host, ctxBefore[i], counters);
                    }
                }
                else
                {
                    AppendCollapseRow(host, entry, s, key, count);
                }
                for (int i = count; i < ctxBefore.Length; i++)
                {
                    AppendFileCtxRow(host, ctxBefore[i], counters);
                }
            }
            else
            {
                foreach (string t in ctxBefore)
                {
                    AppendFileCtxRow(host, t, counters);
                }
            }

            string name = entry.Chunk != null ? entry.Chunk.Id : "";
            AppendSeparatorRow(host, "element begins — " + name);

            // D11 (the mockup's buildItems5): each hunk renders its own natural ±ctx window;
            // consecutive windows that overlap — which happens exactly after a split, when two
            // sub-hunks sit closer than 2·ctx apart — are clamped to a shared boundary at the
            // midpoint of the overlap. Every row therefore appears under exactly ONE hunk (no
            // overlapping context), and each sub-hunk keeps its own changed rows plus whatever
            // context fits on its outer side: splitting lines 5–8 before line 7 renders HUNK 1 = …–6,
            // HUNK 2 = 7–…. Windows stay non-empty (the midpoint is always strictly inside the
            // overlap), and a single left-to-right pass keeps every pair disjoint.
            int[] los = new int[spans.Count];
            int[] his = new int[spans.Count];
            for (int i = 0; i < spans.Count; i++)
            {
                ThreeWayHunk sp = spans[i];
                los[i] = Math.Max(0, sp.FirstRow - ctx);
                his[i] = Math.Min(n - 1, sp.LastRow + ctx);
            }

            for (int i = 1; i < spans.Count; i++)
            {
                if (los[i] <= his[i - 1])
                {
                    int mid = (his[i - 1] + los[i]) / 2; // floor — both operands are non-negative
                    his[i - 1] = mid;
                    los[i] = mid + 1;
                }
            }

            int prevHi = -1;
            for (int i = 0; i < spans.Count; i++)
            {
                ThreeWayHunk sp = spans[i];
                int lo = los[i], hi = his[i];

                if (lo > prevHi + 1)
                {
                    string key = "gap" + i;
                    int count = lo - (prevHi + 1);
                    if (s.OpenStretches.Contains(key))
                    {
                        for (int k = prevHi + 1; k < lo; k++)
                        {
                            AppendRowTriple(host, rows[k], k, entry, counters, refBefore);
                        }
                    }
                    else
                    {
                        AppendCollapseRow(host, entry, s, key, count);
                    }
                }

                AppendHunkHeaderRow(host, entry, s, i + 1, sp, lo, hi); // hnum is 1-based display order
                for (int k = lo; k <= hi; k++)
                {
                    AppendRowTriple(host, rows[k], k, entry, counters, refBefore);
                }
                if (hi > prevHi)
                {
                    prevHi = hi;
                }
            }

            if (prevHi + 1 < n)
            {
                string key = "tail";
                int count = n - (prevHi + 1);
                if (s.OpenStretches.Contains(key))
                {
                    for (int k = prevHi + 1; k < n; k++)
                    {
                        AppendRowTriple(host, rows[k], k, entry, counters, refBefore);
                    }
                }
                else
                {
                    AppendCollapseRow(host, entry, s, key, count);
                }
            }

            AppendSeparatorRow(host, "element ends");

            if (ctxAfter.Length > ctx)
            {
                for (int i = 0; i < ctx; i++)
                {
                    AppendFileCtxRow(host, ctxAfter[i], counters);
                }

                string key = "below";
                int count = ctxAfter.Length - ctx;
                if (s.OpenStretches.Contains(key))
                {
                    for (int i = ctx; i < ctxAfter.Length; i++)
                    {
                        AppendFileCtxRow(host, ctxAfter[i], counters);
                    }
                }
                else
                {
                    AppendCollapseRow(host, entry, s, key, count);
                }
            }
            else
            {
                foreach (string t in ctxAfter)
                {
                    AppendFileCtxRow(host, t, counters);
                }
            }
        }

        /// <summary>
        /// One neutral file-context line — the same text in every pane; it exists in all three
        /// files, so it bumps ALL panes' running line-number counters (the oracle's emitItem).
        /// </summary>
        private void AppendFileCtxRow(StackPanel host, string text, int[] counters)
        {
            for (int p = 0; p < 3; p++)
            {
                counters[p]++;
            }

            var grid = new Grid { Margin = new Thickness(0, 0.5, 0, 0.5) };
            for (int c = 0; c < 3; c++)
            {
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            }

            for (int p = 0; p < 3; p++)
            {
                var cell = new Border
                {
                    Background = new SolidColorBrush(CtxBg),
                    Margin = new Thickness(0.5),
                };
                var sp = new StackPanel { Orientation = Orientation.Horizontal };
                sp.Children.Add(MakeGutter(counters[p], GutterDefault));
                sp.Children.Add(new TextBlock
                {
                    Text = text,
                    FontFamily = new System.Windows.Media.FontFamily("Consolas"),
                    FontSize = 11,
                    Foreground = new SolidColorBrush(CtxFg),
                    TextWrapping = TextWrapping.Wrap,
                });
                cell.Child = sp;
                Grid.SetColumn(cell, p);
                grid.Children.Add(cell);
            }

            host.Children.Add(grid);
        }

        /// <summary>
        /// The neutral grey element-boundary rule (replaces the retired amber span tint): a thin
        /// #C9CCD1 line with an uppercase label cut out of it — "element begins — {name}" /
        /// "element ends".
        /// </summary>
        private void AppendSeparatorRow(StackPanel host, string label)
        {
            var bar = new Border
            {
                Background = new SolidColorBrush(SeparatorBg),
                Height = 15,
                Margin = new Thickness(0, 0.5, 0, 0.5),
            };

            var grid = new Grid();
            grid.Children.Add(new Rectangle
            {
                Height = 1.5,
                Fill = new SolidColorBrush(SepRule),
                VerticalAlignment = VerticalAlignment.Center,
            });
            grid.Children.Add(new TextBlock
            {
                Text = label.ToUpperInvariant(),
                FontSize = 9.5,
                FontWeight = FontWeights.Bold,
                Foreground = new SolidColorBrush(SeparatorLabel),
                Background = new SolidColorBrush(SeparatorBg),
                Padding = new Thickness(6, 0, 6, 0),
                HorizontalAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(12, 0, 0, 0),
            });

            bar.Child = grid;
            host.Children.Add(bar);
        }

        /// <summary>
        /// One clickable "+N" expander for a hidden context stretch (the oracle's collapse row).
        /// Toggling its key in <see cref="ElementUiState.OpenStretches"/> re-renders the whole
        /// viewer — the counters are recomputed from scratch, so the gutters stay exact.
        /// </summary>
        private void AppendCollapseRow(StackPanel host, ElementDiff entry, ElementUiState s, string key, int count)
        {
            var bar = new Border
            {
                Background = new SolidColorBrush(CollapseBg),
                Padding = new Thickness(14, 4, 14, 4),
                Margin = new Thickness(0, 0.5, 0, 0.5),
                Cursor = Cursors.Hand,
                ToolTip = "Click to reveal " + count + (count > 1 ? " hidden lines" : " hidden line"),
            };

            var sp = new StackPanel { Orientation = Orientation.Horizontal };
            sp.Children.Add(new Border
            {
                Background = Brushes.White,
                BorderBrush = new SolidColorBrush(Color.FromRgb(0xCB, 0xD5, 0xE1)),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(5),
                Padding = new Thickness(4, 1, 4, 1),
                VerticalAlignment = VerticalAlignment.Center,
                Child = new TextBlock
                {
                    Text = "+" + count,
                    FontSize = 10,
                    FontWeight = FontWeights.Bold,
                    Foreground = new SolidColorBrush(Color.FromRgb(0x33, 0x41, 0x55)),
                },
            });

            sp.Children.Add(new Rectangle
            {
                Height = 1,
                Stroke = new SolidColorBrush(SepRule),
                StrokeThickness = 1,
                StrokeDashArray = new DoubleCollection { 6, 5 },
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(9, 0, 9, 0),
            });

            sp.Children.Add(new TextBlock
            {
                Text = count + (count > 1 ? " hidden lines" : " hidden line") + " — click to reveal",
                FontSize = 11,
                FontWeight = FontWeights.SemiBold,
                Foreground = new SolidColorBrush(CollapseFg),
                VerticalAlignment = VerticalAlignment.Center,
            });

            bar.Child = sp;
            bar.MouseLeftButtonDown += delegate (object o, MouseButtonEventArgs e)
            {
                if (!s.OpenStretches.Add(key))
                {
                    s.OpenStretches.Remove(key); // already open — collapse it again
                }
                RerenderViewer(_currentEntry);
            };

            host.Children.Add(bar);
        }

        /// <summary>
        /// The Bitbucket-style hunk header bar: "HUNK {n} · shown {lo+1}–{hi+1} · changed
        /// {compact}" plus one "⎇ split before N" button per valid boundary (the engine's
        /// <see cref="ThreeWayLineDiff.CanSplit"/> — reference-invariant, spec §3.4) and a
        /// "reset splits" button while the manual list matches this (reference, context) snapshot.
        /// </summary>
        private void AppendHunkHeaderRow(StackPanel host, ElementDiff entry, ElementUiState s,
            int hnum, ThreeWayHunk sp, int lo, int hi)
        {
            List<ThreeWayLineRow> rows = entry.ThreeWayLines ?? new List<ThreeWayLineRow>();

            var bar = new Border
            {
                Background = new SolidColorBrush(HunkHeaderBg),
                Padding = new Thickness(14, 3, 14, 3),
                Margin = new Thickness(0, 0.5, 0, 0.5),
            };

            var wrap = new WrapPanel { Orientation = Orientation.Horizontal };

            var title = new TextBlock
            {
                FontSize = 11,
                FontWeight = FontWeights.SemiBold,
                Foreground = new SolidColorBrush(HunkHeaderText),
                VerticalAlignment = VerticalAlignment.Center,
            };
            title.Inlines.Add(new Run("HUNK "));
            title.Inlines.Add(new Run(hnum.ToString(CultureInfo.InvariantCulture))
            {
                Foreground = new SolidColorBrush(HunkHeaderHighlight),
                FontWeight = FontWeights.Bold,
            });
            title.Inlines.Add(new Run(" · shown " + (lo + 1) + "–" + (hi + 1)
                                      + " · changed " + CompactRows(ChangedRows(rows, sp))));
            wrap.Children.Add(title);

            // Split buttons — one per boundary where both halves keep a changed row.
            var points = new List<int>();
            for (int i = sp.FirstRow + 1; i <= sp.LastRow; i++)
            {
                if (ThreeWayLineDiff.CanSplit(rows, sp, i))
                {
                    points.Add(i);
                }
            }

            if (points.Count > 0)
            {
                wrap.Children.Add(new TextBlock
                {
                    Text = "⎇ split before ",
                    FontSize = 11,
                    Foreground = new SolidColorBrush(Color.FromRgb(0x9C, 0xA3, 0xAF)),
                    VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(8, 0, 4, 0),
                });

                foreach (int i in points)
                {
                    int splitRow = i; // capture for the closure
                    var btn = new Button
                    {
                        Content = (i + 1).ToString(CultureInfo.InvariantCulture),
                        FontSize = 10,
                        FontWeight = FontWeights.Bold,
                        Foreground = new SolidColorBrush(HunkHeaderText),
                        Background = new SolidColorBrush(SplitButtonBg),
                        BorderBrush = new SolidColorBrush(SplitButtonBorder),
                        BorderThickness = new Thickness(1),
                        Padding = new Thickness(7, 0, 7, 0),
                        Margin = new Thickness(0, 0, 4, 0),
                        VerticalAlignment = VerticalAlignment.Center,
                        ToolTip = "Split this hunk into two: lines " + (sp.FirstRow + 1) + "–" + i
                                 + " and " + (i + 1) + "–" + (sp.LastRow + 1)
                                 + " (each sub-hunk gets its own version pick)",
                    };
                    btn.Click += delegate { ApplySplit(entry, s, hnum - 1, splitRow); };
                    wrap.Children.Add(btn);
                }
            }

            // Reset — only while the manual list matches this snapshot.
            if (s.ManualHunks != null && s.ManualRef == _referenceSide && s.ManualCtx == _contextLines)
            {
                var reset = new Button
                {
                    Content = "reset splits",
                    FontSize = 10,
                    FontWeight = FontWeights.Bold,
                    Foreground = new SolidColorBrush(HunkHeaderHighlight),
                    Background = new SolidColorBrush(SplitButtonBg),
                    BorderBrush = new SolidColorBrush(Color.FromRgb(0x8A, 0x6D, 0x1A)),
                    BorderThickness = new Thickness(1),
                    Padding = new Thickness(7, 0, 7, 0),
                    Margin = new Thickness(points.Count > 0 ? 4 : 8, 0, 0, 0),
                    VerticalAlignment = VerticalAlignment.Center,
                    ToolTip = "Restore the default hunk grouping for this element",
                };
                reset.Click += delegate { ResetSplits(entry, s); };
                wrap.Children.Add(reset);
            }

            // R5-2 (Phase C): the per-hunk version pick — a segmented BASE / CUR / NEW control plus a
            // status pill, decidable classes only (CONFLICT / GENERATED_UPDATED; other classes keep an
            // informational header). Clicking a segment sets that hunk's explicit pick; clicking the
            // ACTIVE segment clears it back to the classification default (D4: CONFLICT unresolved,
            // GENERATED_UPDATED implicit NEW). The pill shows the effective pick — green "✓ from X" or
            // red "⚡ unresolved".
            if (MergeProductComposer.IsDecidable(entry.Classification))
            {
                HunkPick? pick = EffectivePick(entry, s, sp);

                var seg = new Border
                {
                    Background = new SolidColorBrush(PickSegBg),
                    BorderBrush = new SolidColorBrush(SplitButtonBorder),
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(6),
                    Margin = new Thickness(10, 0, 6, 0),
                    VerticalAlignment = VerticalAlignment.Center,
                };

                var segPanel = new StackPanel { Orientation = Orientation.Horizontal };
                foreach (HunkPick side in new[] { HunkPick.Base, HunkPick.Current, HunkPick.New })
                {
                    bool active = pick == side;
                    var btn = new Button
                    {
                        Content = PickSegmentLabel(side),
                        FontSize = 10,
                        FontWeight = FontWeights.Bold,
                        Foreground = new SolidColorBrush(active ? PickSegActiveFg : HunkHeaderText),
                        Background = active ? new SolidColorBrush(HunkHeaderHighlight) : Brushes.Transparent,
                        BorderThickness = new Thickness(0),
                        Padding = new Thickness(7, 2, 7, 2),
                        ToolTip = active
                            ? "This hunk is taken from " + PickVersionName(side) + " — click to clear the decision"
                            : "Take this whole hunk from " + PickVersionName(side),
                    };

                    HunkPick captured = side;
                    btn.Click += delegate { SetHunkPick(entry, s, sp, active ? null : captured); };
                    segPanel.Children.Add(btn);
                }

                seg.Child = segPanel;
                wrap.Children.Add(seg);

                bool resolved = pick.HasValue;
                var pill = new Border
                {
                    Background = new SolidColorBrush(resolved ? PillOkBg : PillBadBg),
                    BorderBrush = new SolidColorBrush(resolved ? PillOkBorder : PillBadBorder),
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(9),
                    Padding = new Thickness(9, 2, 9, 3),
                    Margin = new Thickness(0, 0, 4, 0),
                    VerticalAlignment = VerticalAlignment.Center,
                };
                pill.Child = new TextBlock
                {
                    Text = resolved ? "✓ from " + PickVersionName(pick.Value) : "⚡ unresolved",
                    FontSize = 10,
                    FontWeight = FontWeights.Bold,
                    Foreground = new SolidColorBrush(resolved ? PillOkFg : PillBadFg),
                };
                wrap.Children.Add(pill);
            }

            bar.Child = wrap;
            host.Children.Add(bar);
        }

        /// <summary>
        /// Splits the hunk at <paramref name="splitRow"/> (0-based first row of the right half)
        /// via the engine's <see cref="ThreeWayLineDiff.Split"/> and splices the two trimmed
        /// sub-hunks into the element's manual list, stamped with this (reference, context)
        /// snapshot. The unchanged rows between the halves leave the hunk and render as a "+N"
        /// gap. D3: an explicit parent pick is inherited by BOTH sub-hunks (so one half can then
        /// be flipped to another version); a hunk at its classification default starts undecided
        /// after the split, as before. Line edits are untouched by splitting (D14).
        /// </summary>
        private void ApplySplit(ElementDiff entry, ElementUiState s, int hunkIdx, int splitRow)
        {
            List<ThreeWayLineRow> rows = entry.ThreeWayLines ?? new List<ThreeWayLineRow>();
            List<ThreeWayHunk> list = EffectiveHunks(entry, s);
            if (hunkIdx < 0 || hunkIdx >= list.Count)
            {
                return;
            }

            ThreeWayHunk h = list[hunkIdx];
            var split = ThreeWayLineDiff.Split(rows, h, splitRow);

            var next = new List<ThreeWayHunk>(list.Count + 1);
            for (int i = 0; i < list.Count; i++)
            {
                if (i == hunkIdx)
                {
                    next.Add(split.Left);
                    next.Add(split.Right);
                }
                else
                {
                    next.Add(list[i]);
                }
            }

            s.ManualHunks = next;
            s.ManualRef = _referenceSide;
            s.ManualCtx = _contextLines;

            // D3: inherit the parent's explicit pick into both sub-hunks (fresh ones stay at default).
            if (s.HunkPicks != null && s.HunkPicks.TryGetValue(MergeProductComposer.HunkSpanKey(h), out HunkPick pk))
            {
                string leftKey = MergeProductComposer.HunkSpanKey(split.Left);
                string rightKey = MergeProductComposer.HunkSpanKey(split.Right);
                if (!s.HunkPicks.ContainsKey(leftKey))
                {
                    s.HunkPicks[leftKey] = pk;
                }

                if (!s.HunkPicks.ContainsKey(rightKey))
                {
                    s.HunkPicks[rightKey] = pk;
                }
            }

            RerenderViewer(_currentEntry);
        }

        /// <summary>
        /// R5-1: the right-click menu for one source row — "Split hunk before line N" /
        /// "Split hunk after line N", where N is the canonical aligned-row number (rowIndex + 1,
        /// exactly what the hunk headers and ⎇ buttons show). Each item is enabled per the
        /// engine's <see cref="ThreeWayLineDiff.CanSplit"/> — both halves must keep at least one
        /// changed row; a disabled item carries an explanatory tooltip. A row outside every
        /// effective hunk (context padding, gap/tail stretches) shows one disabled "Not inside a
        /// change hunk" item instead. The header's ⎇ split buttons stay alongside as the quick
        /// path (Q5); this is the precision path — point at the line, pick before/after it.
        /// </summary>
        private void ShowRowSplitMenu(ElementDiff entry, int rowIndex)
        {
            ElementUiState s = StateFor(entry);
            List<ThreeWayLineRow> rows = entry.ThreeWayLines ?? new List<ThreeWayLineRow>();
            List<ThreeWayHunk> spans = EffectiveHunks(entry, s);

            // The effective hunk whose CHANGED span contains the row (context-padded window rows
            // outside the span are not splittable). Hunks are disjoint and ordered.
            int hunkIdx = -1;
            for (int i = 0; i < spans.Count; i++)
            {
                if (rowIndex >= spans[i].FirstRow && rowIndex <= spans[i].LastRow)
                {
                    hunkIdx = i;
                    break;
                }
            }

            var menu = new ContextMenu();
            if (hunkIdx < 0)
            {
                AddSplitMenuItem(menu, "Not inside a change hunk", false, "Only lines inside a hunk can be split", null);
                OpenAtMouse(menu);
                return;
            }

            ThreeWayHunk sp = spans[hunkIdx];
            int lineNum = rowIndex + 1; // the canonical aligned-row number (R5-4) — what headers/⎇ buttons show

            // "Before this line" splits at splitRow = rowIndex (left half [FirstRow..r−1], right
            // [r..LastRow]); "after this line" at splitRow = rowIndex + 1. CanSplit itself throws
            // for out-of-range boundaries, so the span-edge guards come first — they are exactly
            // the engine's FirstRow < splitRow <= LastRow rule.
            bool beforeOk = rowIndex > sp.FirstRow && ThreeWayLineDiff.CanSplit(rows, sp, rowIndex);
            bool afterOk = rowIndex < sp.LastRow && ThreeWayLineDiff.CanSplit(rows, sp, rowIndex + 1);

            AddSplitMenuItem(menu, "Split hunk before line " + lineNum, beforeOk,
                "Both halves must keep at least one changed line",
                beforeOk ? delegate { ApplySplit(entry, s, hunkIdx, rowIndex); } : null);
            AddSplitMenuItem(menu, "Split hunk after line " + lineNum, afterOk,
                "Both halves must keep at least one changed line",
                afterOk ? delegate { ApplySplit(entry, s, hunkIdx, rowIndex + 1); } : null);

            OpenAtMouse(menu);
        }

        /// <summary>One split-menu item: enabled items act on click; disabled ones carry the explanatory tooltip (R5-1).</summary>
        private static void AddSplitMenuItem(ContextMenu menu, string header, bool enabled, string disabledHint, Action action)
        {
            var item = new MenuItem
            {
                Header = header,
                IsEnabled = enabled,
            };

            if (!enabled)
            {
                item.ToolTip = disabledHint;
            }
            else if (action != null)
            {
                item.Click += delegate { action(); };
            }

            menu.Items.Add(item);
        }

        /// <summary>Opens the menu at the current mouse position (the right-click that built it).</summary>
        private static void OpenAtMouse(ContextMenu menu)
        {
            menu.Placement = System.Windows.Controls.Primitives.PlacementMode.MousePoint;
            menu.IsOpen = true;
        }

        /// <summary>
        /// R5-2/D4: the version a hunk currently RESOLVES to — its explicit pick from
        /// <see cref="ElementUiState.HunkPicks"/> when present, otherwise the classification default:
        /// GENERATED_UPDATED hunks are implicitly NEW (shown decided in green); CONFLICT hunks start
        /// unresolved (null). The header's segmented control highlights and the status pill report this.
        /// </summary>
        private static HunkPick? EffectivePick(ElementDiff entry, ElementUiState s, ThreeWayHunk hunk)
        {
            string key = MergeProductComposer.HunkSpanKey(hunk);
            if (s.HunkPicks != null && s.HunkPicks.TryGetValue(key, out HunkPick pk))
            {
                return pk;
            }

            return entry.Classification == ChunkClassification.GENERATED_UPDATED ? (HunkPick?)HunkPick.New : null;
        }

        /// <summary>
        /// R5-2: the single pick handler — writes the span-keyed pick into
        /// <see cref="ElementUiState.HunkPicks"/> (or clears it back to the classification default) and
        /// re-renders the viewer + decision label in place. D14: setting a concrete version also deletes
        /// every merge-display line edit inside the hunk's span (the lines re-derive from the new pick);
        /// clearing to unresolved leaves edits alone, as does splitting.
        /// </summary>
        private void SetHunkPick(ElementDiff entry, ElementUiState s, ThreeWayHunk hunk, HunkPick? pick)
        {
            string key = MergeProductComposer.HunkSpanKey(hunk);

            if (pick.HasValue)
            {
                if (s.HunkPicks == null)
                {
                    s.HunkPicks = new Dictionary<string, HunkPick>();
                }

                s.HunkPicks[key] = pick.Value;
                ClearEditsInSpan(s, hunk); // D14: the lines re-derive from the new pick
            }
            else if (s.HunkPicks != null)
            {
                s.HunkPicks.Remove(key); // clearing keeps line edits (D14)
            }

            UpdateDecisionLabel(entry, s);
            RerenderViewer(_currentEntry);
        }

        /// <summary>D14: deletes every merge-display line edit whose row falls inside the hunk's span.</summary>
        private static void ClearEditsInSpan(ElementUiState s, ThreeWayHunk hunk)
        {
            var doomed = new List<int>();
            foreach (int r in s.HunkLineEdits.Keys)
            {
                if (r >= hunk.FirstRow && r <= hunk.LastRow)
                {
                    doomed.Add(r);
                }
            }

            for (int i = 0; i < doomed.Count; i++)
            {
                s.HunkLineEdits.Remove(doomed[i]);
            }
        }

        /// <summary>
        /// D6: the number of CHANGED rows inside effective hunks that have no effective pick — the live
        /// "unresolved lines" count the decision label reports at all times.
        /// </summary>
        private int UnresolvedLineCount(ElementDiff entry, ElementUiState s)
        {
            List<ThreeWayLineRow> rows = entry.ThreeWayLines ?? new List<ThreeWayLineRow>();
            int n = 0;
            foreach (ThreeWayHunk h in EffectiveHunks(entry, s))
            {
                if (!EffectivePick(entry, s, h).HasValue)
                {
                    n += ChangedRows(rows, h).Count;
                }
            }

            return n;
        }

        /// <summary>The short segment label for a pick (R5-2): BASE / CUR / NEW.</summary>
        private static string PickSegmentLabel(HunkPick side)
        {
            return side == HunkPick.Base ? "BASE" : side == HunkPick.Current ? "CUR" : "NEW";
        }

        /// <summary>The full version name used in tooltips and the status pill (BASE / CURRENT / NEW).</summary>
        private static string PickVersionName(HunkPick side)
        {
            return side == HunkPick.Base ? "BASE" : side == HunkPick.Current ? "CURRENT" : "NEW";
        }

        /// <summary>
        /// Restores the default hunk grouping: clears the manual list and its snapshot key, and
        /// the per-hunk picks (the oracle's resetSplits clears adopted/rejected) — the expanded
        /// "+N" stretches survive.
        /// </summary>
        private void ResetSplits(ElementDiff entry, ElementUiState s)
        {
            s.ManualHunks = null;
            s.ManualRef = null;
            s.ManualCtx = null;
            s.HunkPicks = null;
            RerenderViewer(_currentEntry);
        }

        /// <summary>The hunk's changed rows as 1-based numbers (reference-invariant: non-Equal status).</summary>
        private static List<int> ChangedRows(List<ThreeWayLineRow> rows, ThreeWayHunk h)
        {
            var out_ = new List<int>();
            for (int r = h.FirstRow; r <= h.LastRow; r++)
            {
                if (rows[r].Status != ThreeWayStatus.Equal)
                {
                    out_.Add(r + 1);
                }
            }
            return out_;
        }

        /// <summary>Compact "7–8, 10" style list of ascending row numbers (en-dash, comma-space).</summary>
        private static string CompactRows(List<int> nums)
        {
            if (nums.Count == 0)
            {
                return "—";
            }

            var parts = new List<string>();
            int i = 0;
            while (i < nums.Count)
            {
                int j = i;
                while (j + 1 < nums.Count && nums[j + 1] == nums[j] + 1)
                {
                    j++;
                }

                parts.Add(j > i
                    ? nums[i].ToString(CultureInfo.InvariantCulture) + "–" + nums[j].ToString(CultureInfo.InvariantCulture)
                    : nums[i].ToString(CultureInfo.InvariantCulture));
                i = j + 1;
            }

            return string.Join(", ", parts);
        }

        /// <summary>
        /// One aligned row across all three panes. Gutter semantics (the oracle's emitItem):
        /// gap cells show "·" and bump nothing; add/ctx/mod bump their own pane's running
        /// counter and show the post-bump value (rendered-line ordinals — collapsed stretches
        /// are skipped, so the numbers re-derive on every render); a del cell bumps nothing
        /// and shows the ghosted line's ordinal in the REFERENCE side's own sequence
        /// (<c>refBefore[rowIndex] + 1</c>) — static from the row model, independent of which
        /// stretches are open. File-context rows bump ALL three panes (they exist in every file).
        /// </summary>
        private void AppendRowTriple(StackPanel host, ThreeWayLineRow row, int rowIndex, ElementDiff entry,
            int[] counters, int[] refBefore)
        {
            var cells = new CellSpec[3];
            for (int p = 0; p < 3; p++)
            {
                cells[p] = MakeCellSpec(row, p);
            }

            var grid = new Grid { Margin = new Thickness(0, 0.5, 0, 0.5) };
            for (int c = 0; c < 3; c++)
            {
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            }

            // All three gutters are computed BEFORE any counter is bumped: add/ctx/mod show the
            // post-bump value (counters[p] + 1), and a del cell shows refBefore[rowIndex] + 1 —
            // the ghosted line's ordinal in the reference side's sequence.
            int[] gutters = new int[3];
            Color[] gutterColors = new Color[3];
            for (int p = 0; p < 3; p++)
            {
                CellSpec c = cells[p];
                switch (c.State)
                {
                    case TwCellState.Del:
                        gutters[p] = refBefore[rowIndex] + 1; // the reference line it ghosts
                        gutterColors[p] = GutterDel;
                        break;

                    case TwCellState.Gap:
                        gutters[p] = -1; // renders "·"
                        gutterColors[p] = GutterGap;
                        break;

                    case TwCellState.Add:
                        gutters[p] = counters[p] + 1; // post-bump value, computed pre-bump
                        gutterColors[p] = GutterAdd;
                        break;

                    case TwCellState.Mod:
                        gutters[p] = counters[p] + 1;
                        gutterColors[p] = _modifiedHueBlue ? ModBlueMarkFg : ModPurpleMarkFg;
                        break;

                    default: // Ctx
                        gutters[p] = counters[p] + 1;
                        gutterColors[p] = GutterDefault;
                        break;
                }
            }

            for (int p = 0; p < 3; p++)
            {
                CellSpec c = cells[p];
                if (c.State != TwCellState.Gap && c.State != TwCellState.Del)
                {
                    counters[p]++; // add / ctx / mod bump their own pane
                }
            }

            bool conflictRow = entry.Classification == ChunkClassification.CONFLICT;
            for (int p = 0; p < 3; p++)
            {
                FrameworkElement cell = MakeCell(cells[p], gutters[p], conflictRow && cells[p].State == TwCellState.Mod);
                Grid.SetColumn(cell, p);
                grid.Children.Add(cell);
            }

            // R5-1: right-click a line → split its hunk before/after that line (the header's ⎇
            // buttons stay alongside as the quick path — Q5). The containing hunk is resolved at
            // click time against the CURRENT effective hunks, so a stale render can never offer
            // a dead split (every state change re-renders before the next click).
            grid.MouseRightButtonUp += delegate(object o, MouseButtonEventArgs e) { ShowRowSplitMenu(entry, rowIndex); };

            host.Children.Add(grid);
        }

        /// <summary>The right-aligned line-number column (or "·" for a gap cell).</summary>
        private static TextBlock MakeGutter(int value, Color color)
        {
            return new TextBlock
            {
                Text = value < 0 ? "·" : value.ToString(CultureInfo.InvariantCulture),
                FontFamily = new System.Windows.Media.FontFamily("Consolas"),
                FontSize = 11,
                Foreground = new SolidColorBrush(color),
                Width = 48,
                TextAlignment = TextAlignment.Right,
                VerticalAlignment = VerticalAlignment.Top,
            };
        }

        /// <summary>
        /// One pane cell: the class background + a 3px left edge (add green / del red / mod
        /// purple-or-blue), a "+ " / "- " / "~ " prefix in the edge color, and — when changed-
        /// chars are on — intra-line marks from <see cref="CharTokens"/>. A CONFLICT modified
        /// cell gets the oracle's extra treatment: a red bottom edge (a nested outer Border —
        /// WPF can't mix left+bottom border colors) and a "⚡ " prefix instead of "~ ".
        /// </summary>
        private FrameworkElement MakeCell(CellSpec c, int gutterValue, bool conflictMod)
        {
            Color bg;
            Color edge = Colors.Transparent;
            string prefix = "";
            Color prefixColor = CtxFg;

            switch (c.State)
            {
                case TwCellState.Add:
                    bg = LineAddedBrush.Color;
                    edge = AddEdge;
                    prefix = "+ ";
                    prefixColor = AddEdge;
                    break;

                case TwCellState.Del:
                    bg = LineRemovedBrush.Color;
                    edge = DelEdge;
                    prefix = "- ";
                    prefixColor = DelEdge;
                    break;

                case TwCellState.Mod:
                    bg = ActiveModLineBrush.Color;
                    edge = _modifiedHueBlue ? ModBlueEdge : ModPurpleEdge;
                    prefix = conflictMod ? "⚡ " : "~ ";
                    prefixColor = conflictMod ? ConflictEdge : edge;
                    break;

                case TwCellState.Gap:
                    bg = GapBg;
                    break;

                default:
                    bg = CtxBg;
                    break;
            }

            var textBlock = new TextBlock
            {
                FontFamily = new System.Windows.Media.FontFamily("Consolas"),
                FontSize = 11,
                Foreground = new SolidColorBrush(CellFg(c.State)),
                TextWrapping = TextWrapping.Wrap,
            };

            if (prefix != "")
            {
                textBlock.Inlines.Add(new Run(prefix)
                {
                    Foreground = new SolidColorBrush(prefixColor),
                    FontWeight = FontWeights.Bold,
                });
            }

            bool strike = c.State == TwCellState.Del; // the ghosted reference line is struck through
            if (c.Tokens != null)
            {
                foreach (CharToken t in c.Tokens)
                {
                    var run = new Run(t.Text);
                    switch (t.Kind)
                    {
                        case CharTokenKind.Add:
                            // Add marks use the add family even inside a mod cell's <ins> runs —
                            // except in an ADD cell, where the locked palette overrides the mock
                            // CSS quirk of reusing the mod mark.
                            run.Background = new SolidColorBrush(c.State == TwCellState.Add ? AddMark : ActiveModMark());
                            run.Foreground = new SolidColorBrush(c.State == TwCellState.Add ? AddMarkFg : ActiveModMarkFg());
                            break;

                        case CharTokenKind.Del:
                            run.Background = new SolidColorBrush(DelMark);
                            run.Foreground = new SolidColorBrush(DelMarkFg);
                            break;
                    }

                    if (strike)
                    {
                        run.TextDecorations = TextDecorations.Strikethrough;
                    }
                    textBlock.Inlines.Add(run);
                }
            }
            else if (c.Text != "")
            {
                var plain = new Run(c.Text);
                if (strike)
                {
                    plain.TextDecorations = TextDecorations.Strikethrough;
                }
                textBlock.Inlines.Add(plain);
            }

            var inner = new Border
            {
                Background = new SolidColorBrush(bg),
                Margin = new Thickness(0.5),
                Child = MakeCellContent(gutterValue, c.State, textBlock),
            };

            if (edge != Colors.Transparent)
            {
                inner.BorderBrush = new SolidColorBrush(edge);
                inner.BorderThickness = new Thickness(3, 0, 0, 0);
            }

            if (!conflictMod)
            {
                return inner;
            }

            // Conflict mod: the red bottom edge wraps the left-edge border.
            var outer = new Border
            {
                Background = new SolidColorBrush(bg),
                Margin = new Thickness(0.5),
                BorderBrush = new SolidColorBrush(ConflictEdge),
                BorderThickness = new Thickness(0, 0, 0, 2.5),
                Child = inner,
            };
            return outer;
        }

        /// <summary>The cell's gutter + text row (the left edge lives on the wrapping border).</summary>
        private static StackPanel MakeCellContent(int gutterValue, TwCellState state, TextBlock text)
        {
            Color gutterColor;
            switch (state)
            {
                case TwCellState.Add:
                    gutterColor = GutterAdd;
                    break;

                case TwCellState.Del:
                    gutterColor = GutterDel;
                    break;

                default:
                    gutterColor = state == TwCellState.Gap ? GutterGap : GutterDefault;
                    break;
            }

            var sp = new StackPanel { Orientation = Orientation.Horizontal };
            sp.Children.Add(MakeGutter(gutterValue, gutterColor));
            sp.Children.Add(text);
            return sp;
        }

        /// <summary>The cell's text color for its state (ctx grey / add green / del red / mod purple-or-blue).</summary>
        private Color CellFg(TwCellState state)
        {
            switch (state)
            {
                case TwCellState.Add:
                    return AddFg; // #14532D per diff.css --add-fg

                case TwCellState.Del:
                    return Color.FromRgb(0x7F, 0x1D, 0x1D); // --del-fg

                case TwCellState.Mod:
                    return _modifiedHueBlue ? Color.FromRgb(0x1E, 0x3A, 0x5F) : Color.FromRgb(0x3B, 0x2A, 0x5A);

                default:
                    return CtxFg;
            }
        }

        /// <summary>The modified-family character-mark background for the active hue.</summary>
        private Color ActiveModMark()
        {
            return _modifiedHueBlue ? ModBlueMark : ModPurpleMark;
        }

        /// <summary>The modified-family character-mark text color for the active hue.</summary>
        private Color ActiveModMarkFg()
        {
            return _modifiedHueBlue ? ModBlueMarkFg : ModPurpleMarkFg;
        }

        // ── toolbar legend (the modified swatch follows the hue toggle) ───────────────

        /// <summary>
        /// The color legend for the viewer header: context / added / deleted / modified /
        /// element-boundary swatches. The modified swatch shows the active hue's family, so a
        /// hue toggle (which rebuilds the whole panes zone) updates it in place.
        /// </summary>
        private FrameworkElement MakeViewerLegend()
        {
            var sp = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(14, 0, 0, 0),
            };

            Color modSwatch = _modifiedHueBlue ? Color.FromRgb(0xC3, 0xD8, 0xF6) : Color.FromRgb(0xD9, 0xC9, 0xF2);
            AddLegendItem(sp, Color.FromRgb(0xF3, 0xF4, 0xF6), "context");
            AddLegendItem(sp, Color.FromRgb(0xC7, 0xEC, 0xD4), "added");
            AddLegendItem(sp, Color.FromRgb(0xF6, 0xC9, 0xC9), "deleted");
            AddLegendItem(sp, modSwatch, "modified");
            AddLegendItem(sp, Color.FromRgb(0xE1, 0xE3, 0xE7), "element boundary");

            return sp;
        }

        private static void AddLegendItem(StackPanel host, Color swatchColor, string label)
        {
            var item = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 11, 0),
            };

            item.Children.Add(new Border
            {
                Width = 11,
                Height = 11,
                Background = new SolidColorBrush(swatchColor),
                BorderBrush = new SolidColorBrush(Color.FromArgb(0x22, 0, 0, 0)),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(3),
                VerticalAlignment = VerticalAlignment.Center,
            });

            item.Children.Add(new TextBlock
            {
                Text = label,
                FontSize = 11,
                Foreground = new SolidColorBrush(Color.FromRgb(0x6B, 0x72, 0x80)),
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(5, 0, 0, 0),
            });

            host.Children.Add(item);
        }

        // ── effective hunks (the display/decision layer over the row model) ─────────────

        /// <summary>
        /// The 3-way hunks the viewer currently shows: the element's manual list when it matches
        /// this (reference, context) snapshot — user-driven splits are per-snapshot (spec §3.4) —
        /// otherwise a fresh <see cref="ThreeWayLineDiff.GroupHunks"/> over the row model with the
        /// current context window. Reference-invariant: changing the reference never changes this
        /// list, only the coloring.
        /// </summary>
        private List<ThreeWayHunk> EffectiveHunks(ElementDiff entry, ElementUiState s)
        {
            if (s != null && s.ManualHunks != null && s.ManualRef == _referenceSide && s.ManualCtx == _contextLines)
            {
                return s.ManualHunks;
            }

            List<ThreeWayLineRow> rows = entry.ThreeWayLines ?? new List<ThreeWayLineRow>();
            return ThreeWayLineDiff.GroupHunks(rows, _contextLines);
        }

        // ── viewer re-render entry points (called from the xaml.cs handlers) ────────────

        /// <summary>
        /// Re-renders the live three-way viewer in place — the pane grid. Used after a reference
        /// change, a split/reset, and a collapse toggle; the classification notes below the panes
        /// keep their position.
        /// </summary>
        private void RerenderViewer(ElementDiff entry)
        {
            if (entry == null || _paneGrid == null)
            {
                return;
            }

            RebuildPaneGrid(entry);
        }

        /// <summary>
        /// Clears the whole panes zone (toolbar header + viewer grid + classification notes) and
        /// rebuilds it — used by the toolbar toggles so the legend swatch and the button labels
        /// update together with the grid.
        /// </summary>
        private void RebuildPanesZone(ElementDiff entry)
        {
            if (entry == null)
            {
                return;
            }

            panesHost.Children.Clear();
            _paneGrid = null;
            BuildPanes(entry);
        }
    }
}
