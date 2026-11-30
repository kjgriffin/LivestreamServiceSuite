using LutheRun.ReImport;

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;

namespace SlideCreater
{
    /// <summary>
    /// Round 5 Phase D (R5-3/R5-4) — the live MERGE RESULT pane: Q1 Variant A, an independent
    /// full-height right-side pane next to the three-way viewer (the body row built by
    /// <c>BuildBodyRow</c>, drag-resizable via its handle). It renders exactly what the shared
    /// provenance computation produces — <see cref="MergeProductComposer.ComposeMergeProvenance"/>
    /// for the decidable classes, plus the per-class display rules for the rest (the mockup's
    /// mergeLines) — so the pane and the apply (Phase E) can never disagree: one computation
    /// feeds both. Every pick / split / reference / context / collapse change re-renders it via
    /// <c>RebuildPaneGrid</c>; a line edit only patches the badge + this line in place, so the
    /// caret stays where it is (D12). Product line numbers live in the gutter; dropped lines are
    /// struck-through ghosts with no number ("·").
    /// </summary>
    public partial class LSBReImportDiffUI
    {
        // ── merge-pane state ───────────────────────────────────────────────────────

        private Border _mergeHost; // column 2 of the body row — filled by RebuildMergePane
        private TextBlock _mergeBadge; // live badge: "⚡ N unresolved" / "✓ resolved" / per-class outcome
        private Border _mergeBadgeBorder; // its pill (bg + border colors patched in place)
        private StackPanel _mergeLinesHost; // one row per aligned row of the complete product
        private List<MergeLineUi> _mergeLines = new List<MergeLineUi>();

        /// <summary>One merge-pane line: its styled cell, origin tag and — for decidable classes — the live edit box.</summary>
        private sealed class MergeLineUi
        {
            public int Row; // aligned-row index (the list is 1:1 with the row model)
            public Border Cell;
            public TextBlock Tag;
            public TextBox Box; // null when the class is not editable (non-decidable)
        }

        /// <summary>The merge-pane badge tone (the mockup's .mbadge.bad/.ok/.warn).</summary>
        private enum BadgeTone
        {
            Bad,
            Ok,
            Warn,
        }

        // The D9 palette (the mockup's diff5.css .ml.* rules): origin backgrounds + edges.
        private static readonly Color MergeBaseBg = Color.FromRgb(0xF3, 0xF5, 0xF8);
        private static readonly Color MergeBaseEdge = Color.FromRgb(0x64, 0x74, 0x8B);
        private static readonly Color MergeCurBg = Color.FromRgb(0xFF, 0xF9, 0xEB);
        private static readonly Color MergeCurEdge = Color.FromRgb(0xD9, 0x77, 0x06);
        private static readonly Color MergeNewBg = Color.FromRgb(0xF5, 0xF1, 0xFD);
        private static readonly Color MergeNewEdge = Color.FromRgb(0x7C, 0x3A, 0xED);
        private static readonly Color MergeUserBg = Color.FromRgb(0xFE, 0xFC, 0xE8);
        private static readonly Color MergeUserEdge = Color.FromRgb(0xCA, 0x8A, 0x04);
        private static readonly Color MergeUnresBg = Color.FromRgb(0xFE, 0xF2, 0xF2);
        private static readonly Color MergeUnresEdge = Color.FromRgb(0xEF, 0x44, 0x44);
        private static readonly Color MergeDroppedBg = Color.FromRgb(0xF4, 0xF5, 0xF7);
        private static readonly Color MergeCtxBg = Color.FromRgb(0xFB, 0xFC, 0xFD);
        private static readonly Color MergeTextFg = Color.FromRgb(0x37, 0x41, 0x51);
        private static readonly Color MergeDroppedFg = Color.FromRgb(0x9A, 0xA1, 0xAB);
        private static readonly Color MergeGutterFg = Color.FromRgb(0xB3, 0xB9, 0xC2);

        // The badge pills (the mockup's .mbadge.bad/.ok/.warn).
        private static readonly Color BadgeBadBg = Color.FromRgb(0xFD, 0xEC, 0xEB);
        private static readonly Color BadgeBadFg = Color.FromRgb(0x92, 0x28, 0x20);
        private static readonly Color BadgeBadBorder = Color.FromRgb(0xF2, 0xB8, 0xB3);
        private static readonly Color BadgeOkBg = Color.FromRgb(0xE9, 0xF7, 0xEE);
        private static readonly Color BadgeOkFg = Color.FromRgb(0x14, 0x53, 0x2D);
        private static readonly Color BadgeOkBorder = Color.FromRgb(0xB7, 0xD9, 0xC2);
        private static readonly Color BadgeWarnBg = Color.FromRgb(0xFE, 0xF9, 0xEC);
        private static readonly Color BadgeWarnFg = Color.FromRgb(0x92, 0x60, 0x0B);
        private static readonly Color BadgeWarnBorder = Color.FromRgb(0xF5, 0xD7, 0x8E);

        // ── build ────────────────────────────────────────────────────────────────────

        /// <summary>
        /// Phase D (R5-3): rebuilds the MERGE RESULT pane for <paramref name="entry"/> — header
        /// (title + hint + live badge), origin legend and one line per aligned row of the COMPLETE
        /// product document. Called from <c>RebuildPaneGrid</c>, so every pick / split / reference /
        /// context / collapse change mirrors here; a line edit only patches this pane in place
        /// (no rebuild — the caret stays).
        /// </summary>
        private void RebuildMergePane(ElementDiff entry)
        {
            if (_bodyRow == null || _mergeHost == null)
            {
                return; // BuildBodyRow has not run yet
            }

            ElementUiState s = StateFor(entry);
            List<MergeLine> lines = BuildMergeLines(entry, s);
            bool editable = MergeProductComposer.IsDecidable(entry.Classification);

            _mergeHost.Child = null;
            _mergeLines.Clear();

            var root = new Grid();
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // header
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // legend
            root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) }); // lines

            // Header: title + hint on the left, live badge on the right.
            var headGrid = new Grid();
            headGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            headGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var titleCol = new StackPanel { Orientation = Orientation.Vertical };
            titleCol.Children.Add(new TextBlock
            {
                Text = "MERGE RESULT",
                FontSize = 11,
                FontWeight = FontWeights.Bold,
                Foreground = new SolidColorBrush(Color.FromRgb(0x37, 0x41, 0x51)),
            });
            titleCol.Children.Add(new TextBlock
            {
                Text = editable
                    ? "click a line to edit it · Enter adds a line within the edit · right-click for revert/copy"
                    : "read-only preview of what applying will produce",
                FontSize = 9.5,
                Foreground = new SolidColorBrush(Color.FromRgb(0x9C, 0xA3, 0xAF)),
                TextWrapping = TextWrapping.Wrap,
            });
            Grid.SetColumn(titleCol, 0);
            headGrid.Children.Add(titleCol);

            _mergeBadgeBorder = new Border
            {
                CornerRadius = new CornerRadius(99),
                Padding = new Thickness(8, 2, 8, 2),
                VerticalAlignment = VerticalAlignment.Top,
                ToolTip = "What applying the current decisions will write into the project",
                Child = (_mergeBadge = new TextBlock { FontSize = 10, FontWeight = FontWeights.Bold }),
            };
            Grid.SetColumn(_mergeBadgeBorder, 1);
            headGrid.Children.Add(_mergeBadgeBorder);

            var headerWrap = new Border
            {
                Padding = new Thickness(8, 6, 8, 4),
                Child = headGrid,
            };
            Grid.SetRow(headerWrap, 0);
            root.Children.Add(headerWrap);

            // Legend: the origin swatches (the mockup's legend row).
            var legend = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(8, 2, 8, 4) };
            AddLegendItem(legend, "B", MergeBaseBg, MergeBaseEdge, "from BASE");
            AddLegendItem(legend, "C", MergeCurBg, MergeCurEdge, "from CURRENT");
            AddLegendItem(legend, "N", MergeNewBg, MergeNewEdge, "from NEW");
            AddLegendItem(legend, "✎", MergeUserBg, MergeUserEdge, "your edit");
            AddLegendItem(legend, "⚡", MergeUnresBg, MergeUnresEdge, "unresolved");
            AddLegendItem(legend, "—", MergeDroppedBg, Color.FromRgb(0xC3, 0xC9, 0xD1), "dropped");
            Grid.SetRow(legend, 1);
            root.Children.Add(legend);

            // One line per aligned row — product numbers skip dropped lines (they show "·").
            _mergeLinesHost = new StackPanel();
            int num = 0;
            for (int i = 0; i < lines.Count; i++)
            {
                MergeLine ml = lines[i];
                if (ml.Kind != MergeLineKind.Dropped)
                {
                    num++; // the next product line number
                }

                AppendMergeLine(_mergeLinesHost, entry, s, ml, ml.Kind == MergeLineKind.Dropped ? -1 : num, editable);
            }

            var sv = new ScrollViewer
            {
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                Content = _mergeLinesHost,
            };
            Grid.SetRow(sv, 2);
            root.Children.Add(sv);

            _mergeHost.Child = root;
            PatchMergeBadge(entry, s); // the initial badge state
        }

        /// <summary>One legend swatch: a small origin-colored square + label.</summary>
        private static void AddLegendItem(StackPanel host, string tag, Color bg, Color edge, string label)
        {
            var item = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Margin = new Thickness(0, 0, 10, 0),
                VerticalAlignment = VerticalAlignment.Center,
            };
            item.Children.Add(new Border
            {
                Width = 10,
                Height = 10,
                Background = new SolidColorBrush(bg),
                BorderBrush = new SolidColorBrush(edge),
                BorderThickness = new Thickness(1),
                Margin = new Thickness(0, 0, 4, 0),
                VerticalAlignment = VerticalAlignment.Center,
            });
            item.Children.Add(new TextBlock
            {
                Text = label,
                FontSize = 9.5,
                Foreground = new SolidColorBrush(Color.FromRgb(0x6B, 0x72, 0x80)),
                VerticalAlignment = VerticalAlignment.Center,
            });
            host.Children.Add(item);
        }

        /// <summary>
        /// The line's display text with only its final terminator removed — the stored/provenance
        /// text keeps terminators (D10 byte-exactness), but a TextBox/TextBlock renders a trailing
        /// newline as an extra empty line, which doubled every row's height. Internal newlines
        /// (multi-line edits) are kept. <see cref="CommitMergeLineEdit"/> re-terminates every visual
        /// line on commit, so the round-trip stays byte-exact.
        /// </summary>
        private static string DisplayLineText(string text)
        {
            if (string.IsNullOrEmpty(text))
            {
                return "";
            }

            if (text.EndsWith("\r\n", StringComparison.Ordinal))
            {
                return text.Substring(0, text.Length - 2);
            }

            if (text.EndsWith("\n", StringComparison.Ordinal))
            {
                return text.Substring(0, text.Length - 1);
            }

            return text;
        }

        /// <summary>
        /// One merge-pane line: [product number | origin tag | text]. Decidable classes get a live
        /// multi-line TextBox (D12) on every row; the other classes render read-only. Dropped lines
        /// are struck-through ghosts with no product number ("·").
        /// </summary>
        private void AppendMergeLine(StackPanel host, ElementDiff entry, ElementUiState s, MergeLine ml, int num, bool editable)
        {
            Color bg;
            string tagText;
            Color tagColor;
            bool struck = false;

            switch (ml.Kind)
            {
                case MergeLineKind.FromBase:
                    bg = MergeBaseBg; tagText = "B"; tagColor = MergeBaseEdge; break;

                case MergeLineKind.FromCurrent:
                    bg = MergeCurBg; tagText = "C"; tagColor = MergeCurEdge; break;

                case MergeLineKind.FromNew:
                    bg = MergeNewBg; tagText = "N"; tagColor = MergeNewEdge; break;

                case MergeLineKind.User:
                    bg = MergeUserBg; tagText = "✎"; tagColor = MergeUserEdge; break;

                case MergeLineKind.Unresolved:
                    bg = MergeUnresBg; tagText = "⚡"; tagColor = MergeUnresEdge; break;

                case MergeLineKind.Dropped:
                    bg = MergeDroppedBg; tagText = "—"; tagColor = Color.FromRgb(0xC3, 0xC9, 0xD1); struck = true; break;

                default: // Ctx — a neutral context line.
                    bg = MergeCtxBg; tagText = ""; tagColor = Colors.Black; break;
            }

            // The stored/provenance text keeps its terminator (D10 byte-exactness); display it
            // WITHOUT one — a trailing newline renders as an extra empty line and doubled every
            // row's height. Internal newlines (multi-line edits) are kept.
            string display = DisplayLineText(ml.Text);

            var cell = new Border
            {
                Background = new SolidColorBrush(bg),
                Margin = new Thickness(0, 0.5, 0, 0.5), // the diff pane's cell rhythm (ThreeWay.cs Margin(0.5))
            };
            if (!struck && ml.Kind != MergeLineKind.Ctx)
            {
                // The origin's 3px left edge (the mockup's inset box-shadow).
                cell.BorderThickness = new Thickness(3, 0, 0, 0);
                cell.BorderBrush = new SolidColorBrush(tagColor);
            }

            var rowGrid = new Grid();
            rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto }); // gutter
            rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto }); // tag
            rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) }); // text

            var gut = new TextBlock
            {
                Text = num < 0 ? "·" : num.ToString(CultureInfo.InvariantCulture),
                FontFamily = new System.Windows.Media.FontFamily("Consolas"),
                FontSize = 11,
                Foreground = new SolidColorBrush(MergeGutterFg),
                Width = 42,
                TextAlignment = TextAlignment.Right,
                VerticalAlignment = VerticalAlignment.Top,
            };
            Grid.SetColumn(gut, 0);
            rowGrid.Children.Add(gut);

            var tag = new TextBlock
            {
                Text = tagText,
                FontSize = 10.5,
                FontWeight = FontWeights.Bold,
                Foreground = new SolidColorBrush(tagColor),
                Width = 20,
                TextAlignment = TextAlignment.Center,
                VerticalAlignment = VerticalAlignment.Top,
            };
            Grid.SetColumn(tag, 1);
            rowGrid.Children.Add(tag);

            FrameworkElement content;
            TextBox box = null;
            if (editable)
            {
                // D12: a live multi-line edit — Enter inserts a line WITHIN the edit (the stored text
                // keeps its newlines); committing restyles this line in place, so the caret stays.
                box = new TextBox
                {
                    AcceptsReturn = true,
                    Text = display, // no final terminator — it would render as a phantom empty line
                    FontFamily = new System.Windows.Media.FontFamily("Consolas"),
                    FontSize = 11, // the diff pane's Consolas 11 (ThreeWay.cs MakeCell)
                    Foreground = new SolidColorBrush(struck ? MergeDroppedFg : MergeTextFg),
                    Background = Brushes.Transparent,
                    BorderThickness = new Thickness(0),
                    Padding = new Thickness(2, 0, 8, 0),
                    TextWrapping = TextWrapping.Wrap,
                    VerticalScrollBarVisibility = ScrollBarVisibility.Hidden,
                };
                if (struck)
                {
                    box.FontStyle = FontStyles.Italic; // the ghost of a dropped line
                }

                box.TextChanged += delegate(object o, TextChangedEventArgs e) { CommitMergeLineEdit(entry, s, ml.Row); };

                var menu = new ContextMenu();
                var revertItem = new MenuItem { Header = "Revert this line" };
                revertItem.Click += delegate { RevertMergeLine(entry, s, ml.Row); };
                // The mockup's mergeMenu: revert is only actionable when the line carries an edit.
                menu.Opened += delegate(object o, RoutedEventArgs e) { revertItem.IsEnabled = s.HunkLineEdits.ContainsKey(ml.Row); };
                var copyItem = new MenuItem { Header = "Copy line text" };
                copyItem.Click += delegate { CopyMergeLineText(box); };
                menu.Items.Add(revertItem);
                menu.Items.Add(copyItem);
                box.ContextMenu = menu;

                content = box;
            }
            else
            {
                var txt = new TextBlock
                {
                    Text = display, // no final terminator — it would render as a phantom empty line
                    FontFamily = new System.Windows.Media.FontFamily("Consolas"),
                    FontSize = 11, // the diff pane's Consolas 11 (ThreeWay.cs MakeCell)
                    Foreground = new SolidColorBrush(struck ? MergeDroppedFg : MergeTextFg),
                    TextWrapping = TextWrapping.Wrap,
                    Margin = new Thickness(2, 0, 8, 0),
                };
                if (struck)
                {
                    txt.FontStyle = FontStyles.Italic;
                    txt.TextDecorations = TextDecorations.Strikethrough; // house style (ThreeWay.cs)
                    txt.ToolTip = "Dropped — not present in the result";
                }
                else if (ml.Kind == MergeLineKind.Unresolved)
                {
                    txt.ToolTip = "Unresolved — pick a version for this hunk, or edit this line directly";
                }

                content = txt;
            }

            Grid.SetColumn(content, 2);
            rowGrid.Children.Add(content);
            cell.Child = rowGrid;
            host.Children.Add(cell);

            _mergeLines.Add(new MergeLineUi { Row = ml.Row, Cell = cell, Tag = tag, Box = box });
        }

        // ── the line list (the shared provenance + per-class display rules) ───────────

        /// <summary>
        /// The merge-pane's line list — one per aligned row of the COMPLETE product document.
        /// Decidable classes render exactly what the shared provenance computation produces
        /// (picks + edits; unresolved lines in display mode show the reference side's text), with
        /// CONFLICT "Remove from project" overriding everything to dropped ghosts (R2-6). Every
        /// other class applies its per-class display rule (the mockup's mergeLines): ADDED shows
        /// NEW's content (struck when excluded); REMOVED shows CURRENT's (amber when kept, struck
        /// otherwise); USER_EDITED keeps the CURRENT edit by default — changed lines amber — and
        /// [Adopt NEW] would drop it; USER_OWNED / UNCHANGED are neutral copies.
        /// </summary>
        private List<MergeLine> BuildMergeLines(ElementDiff entry, ElementUiState s)
        {
            ChunkClassification cls = entry.Classification;
            List<ThreeWayLineRow> rows = entry.ThreeWayLines ?? new List<ThreeWayLineRow>();

            if (MergeProductComposer.IsDecidable(cls))
            {
                // Display mode: unresolved lines show the reference side's text — what you are looking at.
                HunkPick? refSide = (HunkPick)(int)_referenceSide;
                var lines = MergeProductComposer.ComposeMergeProvenance(entry, EffectiveHunks(entry, s), s.HunkPicks, s.HunkLineEdits, refSide);

                if (cls == ChunkClassification.CONFLICT && s.RemoveFromProject)
                {
                    // R2-6: "Remove from project" wins over the content picks — the result is empty.
                    lines.Clear();
                    for (int r = 0; r < rows.Count; r++)
                    {
                        lines.Add(new MergeLine { Row = r, Kind = MergeLineKind.Dropped, Text = MergeProductComposer.FirstPresent(rows[r]), Origin = null });
                    }
                }

                return lines;
            }

            var out_ = new List<MergeLine>(rows.Count);
            switch (cls)
            {
                case ChunkClassification.ADDED:
                    // The element enters the project with its NEW content — struck through when excluded.
                    for (int r = 0; r < rows.Count; r++)
                    {
                        out_.Add(new MergeLine
                        {
                            Row = r,
                            Kind = s.AddToProject ? MergeLineKind.FromNew : MergeLineKind.Dropped,
                            Text = rows[r].New ?? MergeProductComposer.FirstPresent(rows[r]),
                            Origin = HunkPick.New,
                        });
                    }
                    break;

                case ChunkClassification.REMOVED:
                    // The element leaves the project — CURRENT's content is what gets deleted (amber when kept).
                    for (int r = 0; r < rows.Count; r++)
                    {
                        out_.Add(new MergeLine
                        {
                            Row = r,
                            Kind = !s.RemoveFromProject ? MergeLineKind.FromCurrent : MergeLineKind.Dropped,
                            Text = rows[r].Current ?? MergeProductComposer.FirstPresent(rows[r]),
                            Origin = HunkPick.Current,
                        });
                    }
                    break;

                case ChunkClassification.USER_EDITED:
                    // Keep the user's CURRENT edit by default (changed lines amber); [Adopt NEW] drops it.
                    bool adoptNew = s.Mode == DecisionMode.AdoptNew;
                    List<ThreeWayHunk> spans = EffectiveHunks(entry, s);
                    for (int r = 0; r < rows.Count; r++)
                    {
                        if (adoptNew)
                        {
                            out_.Add(new MergeLine { Row = r, Kind = MergeLineKind.FromNew, Text = rows[r].New ?? MergeProductComposer.FirstPresent(rows[r]), Origin = HunkPick.New });
                        }
                        else if (InAnySpan(spans, r))
                        {
                            out_.Add(new MergeLine { Row = r, Kind = MergeLineKind.FromCurrent, Text = rows[r].Current ?? MergeProductComposer.FirstPresent(rows[r]), Origin = HunkPick.Current });
                        }
                        else
                        {
                            out_.Add(new MergeLine { Row = r, Kind = MergeLineKind.Ctx, Text = MergeProductComposer.FirstPresent(rows[r]), Origin = null });
                        }
                    }
                    break;

                default: // USER_OWNED / UNCHANGED — a neutral copy of the element (the mockup's firstPresent).
                    for (int r = 0; r < rows.Count; r++)
                    {
                        out_.Add(new MergeLine { Row = r, Kind = MergeLineKind.Ctx, Text = MergeProductComposer.FirstPresent(rows[r]), Origin = null });
                    }
                    break;
            }

            return out_;
        }

        /// <summary>True when aligned row <paramref name="r"/> falls inside any effective hunk span.</summary>
        private static bool InAnySpan(List<ThreeWayHunk> spans, int r)
        {
            for (int i = 0; i < spans.Count; i++)
            {
                if (r >= spans[i].FirstRow && r <= spans[i].LastRow)
                {
                    return true;
                }
            }

            return false;
        }

        // ── live editing (D12) ───────────────────────────────────────────────────────

        /// <summary>
        /// D12: commits the live edit of aligned row <paramref name="row"/> into
        /// <see cref="ElementUiState.HunkLineEdits"/> — the stored text preserves terminators per D10:
        /// user newlines are normalized to the original line's terminator, which is appended after
        /// EVERY visual line (the display box carries no final terminator — see
        /// <see cref="DisplayLineText"/> — so the last line the user sees is its own line and gets one
        /// too; empty input keeps a blank line) — then restyles THIS line in place to gold ✎ (style
        /// props + sibling tag only, so the caret stays where it is) and patches the badge + element
        /// status live. No rebuild: every other line keeps its styling and text.
        /// </summary>
        private void CommitMergeLineEdit(ElementDiff entry, ElementUiState s, int row)
        {
            if (row < 0 || row >= _mergeLines.Count || _mergeLines[row].Box == null)
            {
                return; // the pane was rebuilt under this event — nothing to commit into
            }

            MergeLineUi ui = _mergeLines[row];
            string text = ui.Box.Text;

            List<ThreeWayLineRow> rows = entry.ThreeWayLines ?? new List<ThreeWayLineRow>();
            if (row >= rows.Count)
            {
                return;
            }

            // The original line's trailing terminator — the stored edit keeps terminators, so a
            // composed product stays byte-exact against the side it came from.
            string firstPresent = MergeProductComposer.FirstPresent(rows[row]);
            string term = firstPresent.EndsWith("\r\n", StringComparison.Ordinal) ? "\r\n"
                : firstPresent.EndsWith("\n", StringComparison.Ordinal) ? "\n" : "";

            // Normalize every user newline to that terminator, then terminate EVERY visual line —
            // the display box carries no final terminator (AppendMergeLine strips it), so a plain
            // single-line edit still ends up terminated in storage. Empty input keeps a blank line.
            string norm = text.Replace("\r\n", "\n").Replace("\r", "\n");
            if (term.Length > 0)
            {
                norm = norm.Replace("\n", term);
                norm += term; // every visual line — including the last one — keeps its terminator
            }

            s.HunkLineEdits[row] = norm;

            // In-place restyle to gold ✎ — no rebuild, so the caret stays where it is.
            ui.Cell.Background = new SolidColorBrush(MergeUserBg);
            ui.Cell.BorderThickness = new Thickness(3, 0, 0, 0);
            ui.Cell.BorderBrush = new SolidColorBrush(MergeUserEdge);
            ui.Tag.Text = "✎";
            ui.Tag.Foreground = new SolidColorBrush(MergeUserEdge);

            UpdateDecisionLabel(entry, s); // label + merge-pane badge, both patched in place (no rebuild)
        }

        /// <summary>
        /// The merge-pane's right-click menu (the mockup's mergeMenu): clears the row's edit and
        /// re-renders so the line re-derives from its pick/default. A no-op when the line carries
        /// no edit — which is also why the item is disabled in that state.
        /// </summary>
        private void RevertMergeLine(ElementDiff entry, ElementUiState s, int row)
        {
            if (!s.HunkLineEdits.Remove(row))
            {
                return; // nothing to revert — the line already shows its picked/default text
            }

            RerenderViewer(entry); // full re-render: the line re-derives, badge + label refresh
        }

        /// <summary>Copies the row's current (possibly edited) text to the clipboard.</summary>
        private static void CopyMergeLineText(TextBox box)
        {
            try
            {
                Clipboard.SetText(box.Text);
            }
            catch
            {
                // The clipboard can be unavailable (e.g. a remote session) — copying is best-effort.
            }
        }

        // ── the live badge + element status line ─────────────────────────────────────

        /// <summary>
        /// Phase D: patches the merge-pane badge IN PLACE (no rebuild, so a live edit's caret
        /// survives) — called at the end of <c>UpdateDecisionLabel</c>, which is where every pick /
        /// mode / checkbox change funnels through. Never calls back into UpdateDecisionLabel.
        /// </summary>
        private void PatchMergeBadge(ElementDiff entry, ElementUiState s)
        {
            if (_mergeBadge == null || _mergeBadgeBorder == null)
            {
                return; // the pane is not built (or was cleared by a zone rebuild)
            }

            string text;
            BadgeTone tone;
            MergeBadgeInfo(entry, s, BuildMergeLines(entry, s), out text, out tone);

            Color bg, fg, border;
            switch (tone)
            {
                case BadgeTone.Bad:
                    bg = BadgeBadBg; fg = BadgeBadFg; border = BadgeBadBorder; break;

                case BadgeTone.Warn:
                    bg = BadgeWarnBg; fg = BadgeWarnFg; border = BadgeWarnBorder; break;

                default:
                    bg = BadgeOkBg; fg = BadgeOkFg; border = BadgeOkBorder; break;
            }

            _mergeBadge.Text = text;
            _mergeBadge.Foreground = new SolidColorBrush(fg);
            _mergeBadgeBorder.Background = new SolidColorBrush(bg);
            _mergeBadgeBorder.BorderBrush = new SolidColorBrush(border);
            _mergeBadgeBorder.BorderThickness = new Thickness(1);
        }

        /// <summary>
        /// The merge-pane badge per class (the mockup's mergeBadge strings, verbatim): decidable
        /// classes report their live unresolved count — user-edited lines are resolved, they win
        /// over the pick; CONFLICT "Remove from project" short-circuits. Every other class shows its
        /// apply outcome: ADDED added/excluded, REMOVED kept/removed, USER_EDITED keeping/dropping
        /// the edit (warn), USER_OWNED / UNCHANGED untouched.
        /// </summary>
        private static void MergeBadgeInfo(ElementDiff entry, ElementUiState s, List<MergeLine> lines, out string text, out BadgeTone tone)
        {
            ChunkClassification cls = entry.Classification;
            if (cls == ChunkClassification.CONFLICT || cls == ChunkClassification.GENERATED_UPDATED)
            {
                if (cls == ChunkClassification.CONFLICT && s.RemoveFromProject)
                {
                    text = "⌫ will be removed from project";
                    tone = BadgeTone.Bad;
                    return;
                }

                int unres = 0;
                for (int i = 0; i < lines.Count; i++)
                {
                    if (lines[i].Kind == MergeLineKind.Unresolved)
                    {
                        unres++;
                    }
                }

                text = unres > 0 ? "⚡ " + unres + " unresolved" : "✓ resolved";
                tone = unres > 0 ? BadgeTone.Bad : BadgeTone.Ok;
                return;
            }

            switch (cls)
            {
                case ChunkClassification.ADDED:
                    text = s.AddToProject ? "✓ will be added to project" : "⌫ excluded — not in the result";
                    tone = s.AddToProject ? BadgeTone.Ok : BadgeTone.Bad;
                    break;

                case ChunkClassification.REMOVED:
                    text = !s.RemoveFromProject ? "✓ kept in project" : "⌫ will be removed from project";
                    tone = !s.RemoveFromProject ? BadgeTone.Ok : BadgeTone.Bad;
                    break;

                case ChunkClassification.USER_EDITED:
                    text = s.Mode == DecisionMode.AdoptNew ? "→ adopting NEW — your edit is dropped" : "✓ keeping your edit";
                    tone = s.Mode == DecisionMode.AdoptNew ? BadgeTone.Warn : BadgeTone.Ok;
                    break;

                case ChunkClassification.USER_OWNED:
                    text = "✓ yours — untouched by reimport";
                    tone = BadgeTone.Ok;
                    break;

                default: // UNCHANGED
                    text = "✓ unchanged";
                    tone = BadgeTone.Ok;
                    break;
            }
        }
    }
}
