using LutheRun.ReImport;

using Microsoft.Web.WebView2.Wpf;

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;

using Xenon.AssetManagment;

namespace SlideCreater
{
    /// <summary>
    /// W5.2–W5.4 (feature-implementation-plan.md :483–485, spec §5.2) — the re-import diff
    /// window: the summary bar (element counts + options delta + source-HTML identity), the
    /// element list (one row per aligned element/region in new order — status badge,
    /// caption, source-change indicator ✎/⚙/✓ — with the plan's filter set), the
    /// four-button row (<c>Apply defaults…</c> · <c>Apply selection…</c> ·
    /// <c>Export report (HTML)</c> · <c>Cancel</c>), and the detail pane: the 3-pane
    /// BASE | CURRENT | NEW diff + the per-hunk / global adopt-keep-hand-merge decisions
    /// (W5.3), and the per-element asset thumbnails + source-HTML preview with an
    /// in-browser view (W5.4).
    /// </summary>
    /// <remarks>
    /// Flow (plan §5.3): the engine run succeeds → this window opens non-modal
    /// (owner = main window) → <c>Apply defaults…</c> closes it and hands back to the
    /// caller's two-step confirm (<c>Apply…</c> → <c>Confirm merge</c>) and then
    /// <see cref="ReImportApply.ApplyAsync"/> — the ONLY mutation point. Cancel (Esc,
    /// the button, or the window close) applies nothing and leaves the project
    /// byte-identical.
    ///
    /// House style: the content is built programmatically — the DTOs are the source of
    /// truth and there are no XAML bindings to keep in sync (the same approach as
    /// <see cref="ReImportResultWindow"/>).
    /// </remarks>
    public partial class LSBReImportDiffUI : Window
    {
        private const int CaptionMaxLength = 60;

        private readonly ReImportDiffReport _report;
        private readonly Action _onApplyDefaults;
        private readonly ImportSnapshot _snapshot;
        private readonly List<ProjectAsset> _currentAssets;
        private bool _applyInvoked;
        private bool _suppressFilterEvent;

        private readonly List<ElementDiff> _allEntries = new List<ElementDiff>();
        private List<ElementDiff> _visibleEntries = new List<ElementDiff>();

        // Per-element UI state (W5.3) — keyed by the ElementDiff reference, so the decisions
        // survive re-selecting a row (the detail pane rebuilds from (entry, state); the state
        // does not).
        private readonly Dictionary<ElementDiff, ElementUiState> _uiState =
            new Dictionary<ElementDiff, ElementUiState>();

        // The live parts of the current detail pane (reassigned on every BuildDetail).
        private TextBlock _decisionLabel;
        private Border _handMergePanel;
        private TextBox _handMergeEditor;
        private List<CheckBox> _hunkCheckboxes = new List<CheckBox>();
        private bool _suppressHunkEvents;

        /// <summary>The decision mode for one element (W5.3).</summary>
        private enum DecisionMode
        {
            /// <summary>No override — the classification default applies.</summary>
            Auto,
            AdoptNew,
            KeepCurrent,
            HandMerged,
        }

        /// <summary>
        /// The user's per-element UI state (W5.3). <see cref="HandEdit"/> is <c>null</c> until
        /// the user first produces a hand-merge (the prefill is stored there the moment the
        /// editor is filled — so an empty string is a deliberate, legal merge);
        /// <see cref="HunkAdopt"/> mirrors the hunk checkboxes (index = position in
        /// <see cref="EffectiveHunks"/>).
        /// </summary>
        private class ElementUiState
        {
            public DecisionMode Mode = DecisionMode.Auto;
            public bool[] HunkAdopt;
            public string HandEdit;
            public bool RemoveFromProject;
            public bool AddToProject = true;
        }

        /// <summary>One diff pane (title + text) in the 3-pane view (W5.3).</summary>
        private class PaneSpec
        {
            public PaneSpec(string title, string text)
            {
                Title = title;
                Text = text;
            }

            public string Title { get; }
            public string Text { get; }
        }

        /// <summary>One asset row in the per-element asset panel (W5.4).</summary>
        private class AssetRowInfo
        {
            public AssetRowInfo(string name, string status)
            {
                Name = name;
                Status = status;
            }

            public string Name { get; }
            public string Status { get; }
        }

        /// <summary>
        /// Presents one diff report for review. <paramref name="report"/> is the
        /// engine's assembled three-way diff (never null); <paramref name="onApplyDefaults"/>
        /// is the caller's apply flow (the two-step confirm + <see cref="ReImportApply.ApplyAsync"/>
        /// + bookkeeping + result window) — invoked at most once, from either Apply button
        /// (both materialize the per-element decisions into <see cref="ElementDiff.Decision"/>
        /// first), and this window closes right after. <paramref name="snapshot"/> (optional)
        /// is the import snapshot — the BASE-side source-HTML previews (W5.4);
        /// <paramref name="currentAssets"/> (optional) is the project's asset list — the
        /// thumbnails for unchanged/dropped assets (W5.4).
        /// </summary>
        public LSBReImportDiffUI(
            ReImportDiffReport report,
            Action onApplyDefaults,
            ImportSnapshot snapshot = null,
            IEnumerable<ProjectAsset> currentAssets = null)
        {
            if (report == null)
            {
                throw new ArgumentNullException(nameof(report));
            }

            _report = report;
            _onApplyDefaults = onApplyDefaults;
            _snapshot = snapshot;

            if (currentAssets != null)
            {
                _currentAssets = new List<ProjectAsset>();
                foreach (ProjectAsset asset in currentAssets)
                {
                    _currentAssets.Add(asset);
                }
            }
            else
            {
                _currentAssets = null;
            }

            InitializeComponent();
            BuildContent();
        }

        private void BuildContent()
        {
            BuildSummaryBar();

            // Report order IS the display order (plan §5.2: new (THEIRS) document order, then
            // REMOVED, then USER_OWNED — the differ assembles it that way).
            if (_report.Elements != null)
            {
                _allEntries.AddRange(_report.Elements);
            }

            filterBox.Items.Add("All");
            filterBox.Items.Add("Conflicts");
            filterBox.Items.Add("Updated");
            filterBox.Items.Add("Added");
            filterBox.Items.Add("Removed");
            _suppressFilterEvent = true;
            filterBox.SelectedIndex = 0;
            _suppressFilterEvent = false;
            RefreshList();
        }

        // ── Zone 1: summary bar (plan §5.2) ──────────────────────────────────

        private void BuildSummaryBar()
        {
            int n = _report.UnchangedCount + _report.GeneratedUpdatedCount + _report.UserEditedCount
                   + _report.ConflictCount + _report.AddedCount + _report.RemovedCount
                   + _report.UserOwnedCount;

            txtSummary.Text = n + " elements: " + _report.UnchangedCount + " unchanged · "
                             + _report.GeneratedUpdatedCount + " updated · "
                             + _report.UserEditedCount + " edited · "
                             + _report.ConflictCount + " conflicts · "
                             + _report.AddedCount + " added · "
                             + _report.RemovedCount + " removed"
                             + (_report.UserOwnedCount > 0 ? " · " + _report.UserOwnedCount + " user-owned" : "");

            if (_report.OptionsChangedCount == 0)
            {
                txtOptions.Text = "Options: no changes";
            }
            else
            {
                txtOptions.Text = "Options: " + _report.OptionsChangedCount + " changed";
                txtOptions.Inlines.Add(new System.Windows.Documents.LineBreak());
                if (_report.OptionChanges != null)
                {
                    foreach (OptionChange change in _report.OptionChanges)
                    {
                        if (change == null)
                        {
                            continue;
                        }

                        string line = change.Name + ": " + FormatValue(change.Previous) + " → " + FormatValue(change.Current);
                        if (change.AffectsElementCount)
                        {
                            line += "   (changes the element count)";
                        }

                        txtOptions.Inlines.Add(new System.Windows.Documents.Run("    " + line));
                        txtOptions.Inlines.Add(new System.Windows.Documents.LineBreak());
                    }
                }
            }

            string state = _report.SourceHtmlChanged ? "changed since the import" : "identical to the import";
            string shaLine = "Source HTML: " + state;
            if (Sha16(_report.SnapshotSourceHtmlSha256) != "" && Sha16(_report.NewSourceHtmlSha256) != "")
            {
                shaLine += " (sha " + Sha16(_report.SnapshotSourceHtmlSha256) + "… → " + Sha16(_report.NewSourceHtmlSha256) + "…)";
            }
            txtSourceHtml.Text = shaLine;
        }

        // ── Zone 2: element list + filter (plan §5.2) ─────────────────────────

        private void FilterBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            // Suppressed while BuildContent sets the initial selection (its own
            // RefreshList is the real population — without the guard it would run twice).
            if (_suppressFilterEvent)
            {
                return;
            }

            RefreshList();
        }

        private void ElementList_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            // The list's items are the row UIElements (not ElementDiffs) — map the selected
            // index back to the parallel _visibleEntries list RefreshList populated.
            int idx = elementList.SelectedIndex;
            if (idx >= 0 && idx < _visibleEntries.Count)
            {
                BuildDetail(_visibleEntries[idx]);
            }
            else
            {
                BuildDetail(null);
            }
        }

        /// <summary>
        /// Re-populates the list per the selected filter (the plan's literal set:
        /// All = everything; Conflicts = CONFLICT only; Updated = GENERATED_UPDATED only;
        /// Added = ADDED only; Removed = REMOVED only — USER_EDITED and USER_OWNED rows are
        /// visible under All only, matching the plan's filter list).
        /// </summary>
        private void RefreshList()
        {
            string filter = filterBox.SelectedItem as string ?? "All";
            List<ElementDiff> visible = _allEntries
                .Where(entry => entry != null && MatchesFilter(entry, filter))
                .ToList();
            _visibleEntries = visible;

            elementList.Items.Clear();
            foreach (ElementDiff entry in visible)
            {
                elementList.Items.Add(BuildRow(entry));
            }

            txtFilterCount.Text = visible.Count + " of " + _allEntries.Count + " shown";

            if (visible.Count > 0)
            {
                elementList.SelectedIndex = 0;
                // Deterministic: SelectionChanged may not re-fire when the first item's
                // identity is unchanged across a re-population, so drive the detail zone
                // directly (a duplicate BuildDetail is harmless — it rebuilds the panel).
                BuildDetail(visible[0]);
            }
            else
            {
                elementList.SelectedItem = null;
                BuildDetail(null);
            }
        }

        static bool MatchesFilter(ElementDiff entry, string filter)
        {
            switch (filter)
            {
                case "Conflicts":
                    return entry.Classification == ChunkClassification.CONFLICT;
                case "Updated":
                    return entry.Classification == ChunkClassification.GENERATED_UPDATED;
                case "Added":
                    return entry.Classification == ChunkClassification.ADDED;
                case "Removed":
                    return entry.Classification == ChunkClassification.REMOVED;
                case "All":
                default:
                    return true;
            }
        }

        private UIElement BuildRow(ElementDiff entry)
        {
            ImportChunk chunk = entry.Chunk;
            string typeLabel = chunk != null && !string.IsNullOrEmpty(chunk.Type)
                ? chunk.Type
                : (chunk != null && !string.IsNullOrEmpty(chunk.Id) ? chunk.Id
                : (entry.Classification == ChunkClassification.USER_OWNED ? "user text" : "(region)"));

            Grid row = new Grid { Margin = new Thickness(0, 0, 0, 3) };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            Border badge = new Border
            {
                Background = BadgeBrush(entry.Classification),
                CornerRadius = new CornerRadius(3),
                Padding = new Thickness(6, 2, 6, 2),
                Margin = new Thickness(0, 0, 8, 0),
                VerticalAlignment = VerticalAlignment.Center,
                Child = new TextBlock
                {
                    Text = entry.Classification.ToString(),
                    Foreground = Brushes.White,
                    FontSize = 11,
                    FontWeight = FontWeights.Bold,
                },
            };
            Grid.SetColumn(badge, 0);
            row.Children.Add(badge);

            StackPanel text = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            text.Children.Add(new TextBlock
            {
                Text = DeriveCaption(chunk),
                FontSize = 13,
                TextTrimming = TextTrimming.CharacterEllipsis,
            });

            string meta = typeLabel;
            if (chunk != null && !string.IsNullOrEmpty(chunk.BlockType))
            {
                meta += " · " + chunk.BlockType;
            }

            if (chunk != null && chunk.Inferred)
            {
                meta += " · inferred";
            }

            if (chunk != null && chunk.Malformed)
            {
                meta += " · malformed (never auto-merged)";
            }

            if (entry.IdentityGuess)
            {
                meta += " · identity guess";
            }

            text.Children.Add(new TextBlock
            {
                Text = meta,
                FontSize = 11,
                Foreground = new SolidColorBrush(Color.FromRgb(0x60, 0x60, 0x60)),
            });
            Grid.SetColumn(text, 1);
            row.Children.Add(text);

            // Source-change indicator (plan §5.2: ✎ source / ⚙ generator / ✓ same).
            string indicatorText;
            Brush indicatorBrush;
            if (entry.Classification == ChunkClassification.UNCHANGED)
            {
                indicatorText = "✓ same";
                indicatorBrush = new SolidColorBrush(Color.FromRgb(0x2E, 0x7D, 0x32));
            }
            else if (entry.Classification == ChunkClassification.USER_OWNED)
            {
                indicatorText = "— user text";
                indicatorBrush = new SolidColorBrush(Color.FromRgb(0x6A, 0x3D, 0x9A));
            }
            else if (entry.ChangeReason == ThreeWayChunkDiffer.ReasonNoSourceChange)
            {
                indicatorText = "⚙ generator";
                indicatorBrush = new SolidColorBrush(Color.FromRgb(0x55, 0x55, 0x55));
            }
            else
            {
                indicatorText = "✎ source";
                indicatorBrush = new SolidColorBrush(Color.FromRgb(0x8B, 0x45, 0x13));
            }

            TextBlock indicator = new TextBlock
            {
                Text = indicatorText,
                FontSize = 12,
                FontWeight = FontWeights.SemiBold,
                Foreground = indicatorBrush,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(10, 0, 0, 0),
            };
            Grid.SetColumn(indicator, 2);
            row.Children.Add(indicator);

            return row;
        }

        // ── Zone 3: detail pane (W5.3 3-pane diff + decisions, W5.4 assets + source HTML) ──

        private void BuildDetail(ElementDiff entry)
        {
            detailPanel.Children.Clear();

            // Rebind the live references (they belong to the pane we are about to build).
            _decisionLabel = null;
            _handMergePanel = null;
            _handMergeEditor = null;
            _hunkCheckboxes = new List<CheckBox>();
            _suppressHunkEvents = true;

            if (entry == null)
            {
                AddDetailLine("No element selected — choose a row from the list.", bold: true);
                AddDetailNote("Select a row to review its three-way diff (BASE | CURRENT | NEW), the " +
                             "per-hunk decisions (conflicts), the asset changes and the source-HTML " +
                             "preview (W5.3 / W5.4, plan §5.2 zone 3).");
                return;
            }

            AddDetailLine(entry.Classification.ToString(), bold: true);

            ImportChunk chunk = entry.Chunk;
            if (chunk != null && chunk.Malformed)
            {
                AddDetailChip("⚠ MALFORMED — never auto-merged (plan §7 R2); if you choose Adopt NEW, " +
                              "the engine forces Keep Current");
            }

            if (entry.IdentityGuess)
            {
                AddDetailChip("identity resolved by the fallback alignment (a guess — verify this is the right element)");
            }

            if (chunk != null)
            {
                AddDetailMeta("id", chunk.Id);
                AddDetailMeta("type", chunk.Type);
                AddDetailMeta("block", chunk.BlockType);
                AddDetailMeta("order", chunk.ElementOrder.ToString(CultureInfo.InvariantCulture));
                AddDetailMeta("inferred", chunk.Inferred ? "true" : "false");
                AddDetailMeta("marked", chunk.Marked ? "true" : "false");
                AddDetailMeta("malformed", chunk.Malformed ? "true" : "false");
                AddDetailMeta("generator", chunk.Generator);
                AddDetailMeta("fingerprint", chunk.Fingerprint);
                AddDetailMeta("lines", chunk.LineStart.ToString(CultureInfo.InvariantCulture)
                             + "–" + chunk.LineEnd.ToString(CultureInfo.InvariantCulture));
            }

            if (entry.ChangeReason != "")
            {
                AddDetailMeta("change reason", entry.ChangeReason);
            }

            ElementUiState s = StateFor(entry);

            _decisionLabel = new TextBlock
            {
                FontSize = 12,
                FontWeight = FontWeights.Bold,
                Foreground = new SolidColorBrush(Color.FromRgb(0x10, 0x40, 0x80)),
                Margin = new Thickness(0, 8, 0, 2),
                TextWrapping = TextWrapping.Wrap,
            };
            detailPanel.Children.Add(_decisionLabel);
            UpdateDecisionLabel(entry, s);

            BuildPanes(entry);

            switch (entry.Classification)
            {
                case ChunkClassification.CONFLICT:
                    BuildConflictControls(entry, s);
                    break;

                case ChunkClassification.GENERATED_UPDATED:
                    BuildGeneratedControls(entry, s);
                    break;

                case ChunkClassification.ADDED:
                    BuildAddedControl(entry, s);
                    break;

                case ChunkClassification.REMOVED:
                    BuildRemovedControl(entry, s);
                    break;

                default:
                    AddDetailNote(DisplayOnlyNoteFor(entry.Classification));
                    break;
            }

            BuildAssetPanel(entry);
            BuildSourceHtmlPanel(entry);

            _suppressHunkEvents = false;
        }

        private static string DisplayOnlyNoteFor(ChunkClassification cls)
        {
            switch (cls)
            {
                case ChunkClassification.UNCHANGED:
                    return "No decision needed — NEW is identical to BASE and CURRENT; the new run " +
                           "reproduced this element exactly.";

                case ChunkClassification.USER_EDITED:
                    return "Display only — NEW equals BASE (the new run reproduced the original exactly) " +
                           "and your edit is the only difference. The default keeps your edit (Keep Current).";

                case ChunkClassification.USER_OWNED:
                    return "Display only — this element is not part of the generated content (user-owned); " +
                           "a re-import never changes it.";

                default:
                    return "";
            }
        }

        // ── W5.3: panes ───────────────────────────────────────────────────────

        private void BuildPanes(ElementDiff entry)
        {
            List<PaneSpec> panes = PanesFor(entry);
            if (panes.Count == 0)
            {
                AddDetailNote("No text to display for this element.");
                return;
            }

            var grid = new UniformGrid
            {
                Rows = 1,
                Columns = panes.Count,
                Margin = new Thickness(0, 4, 0, 8),
            };
            foreach (PaneSpec pane in panes)
            {
                grid.Children.Add(MakePaneBox(pane.Title, pane.Text));
            }
            detailPanel.Children.Add(grid);

            if (entry.Classification == ChunkClassification.UNCHANGED)
            {
                AddDetailNote("NEW is identical to both panes.");
            }
            else if (entry.Classification == ChunkClassification.USER_EDITED)
            {
                AddDetailNote("NEW equals BASE — the only difference is your edit (CURRENT).");
            }
        }

        private static List<PaneSpec> PanesFor(ElementDiff entry)
        {
            switch (entry.Classification)
            {
                case ChunkClassification.UNCHANGED:
                    return new List<PaneSpec>
                    {
                        new PaneSpec("BASE (snapshot)", entry.BaseText),
                        new PaneSpec("CURRENT (project)", entry.CurrentText),
                    };

                case ChunkClassification.USER_EDITED:
                    return new List<PaneSpec>
                    {
                        new PaneSpec("BASE (snapshot)", entry.BaseText),
                        new PaneSpec("CURRENT (your edit)", entry.CurrentText),
                    };

                case ChunkClassification.GENERATED_UPDATED:
                case ChunkClassification.CONFLICT:
                    return new List<PaneSpec>
                    {
                        new PaneSpec("BASE (snapshot)", entry.BaseText),
                        new PaneSpec("CURRENT (project)", entry.CurrentText),
                        new PaneSpec("NEW (new run)", entry.NewText),
                    };

                case ChunkClassification.ADDED:
                    return new List<PaneSpec> { new PaneSpec("NEW (added by the new run)", entry.NewText) };

                case ChunkClassification.REMOVED:
                    return new List<PaneSpec>
                    {
                        new PaneSpec("BASE (snapshot)", entry.BaseText),
                        new PaneSpec("CURRENT (project)", entry.CurrentText),
                    };

                case ChunkClassification.USER_OWNED:
                    return new List<PaneSpec> { new PaneSpec("CURRENT (user-owned)", entry.CurrentText) };

                default:
                    return new List<PaneSpec>();
            }
        }

        private FrameworkElement MakePaneBox(string title, string text)
        {
            var stack = new StackPanel { Margin = new Thickness(2) };
            stack.Children.Add(new TextBlock
            {
                Text = title,
                FontSize = 11,
                FontWeight = FontWeights.Bold,
                Margin = new Thickness(0, 0, 0, 2),
            });
            stack.Children.Add(MakeReadOnlyPane(text, 220));
            return stack;
        }

        private static TextBox MakeReadOnlyPane(string text, double height)
        {
            return new TextBox
            {
                Text = text ?? "",
                Height = height,
                IsReadOnly = true,
                IsReadOnlyCaretVisible = false,
                FontFamily = new System.Windows.Media.FontFamily("Consolas"),
                FontSize = 11,
                BorderThickness = new Thickness(1),
                BorderBrush = new SolidColorBrush(Color.FromRgb(0xD0, 0xD0, 0xD0)),
                Background = Brushes.White,
                AcceptsReturn = true,
                AcceptsTab = true,
                TextWrapping = TextWrapping.Wrap,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            };
        }

        // ── W5.3: CONFLICT — per-hunk decisions + global controls ─────────────

        private void BuildConflictControls(ElementDiff entry, ElementUiState s)
        {
            List<Hunk> hunks = EffectiveHunks(entry);

            if (hunks.Count > 0)
            {
                AddDetailSection(
                    "Per-hunk decisions",
                    "Tick \"adopt NEW\" on each hunk you want to take from the new run. " +
                    "All on → Adopt NEW · all off → Keep Current · mixed → Hand-merge (pre-filled below).");

                foreach (Hunk hunk in hunks)
                {
                    _hunkCheckboxes.Add(MakeHunkCard(entry, s, hunk));
                }

                // Reflect the stored state (the checkboxes were just built with their defaults).
                _suppressHunkEvents = true;
                for (int i = 0; i < _hunkCheckboxes.Count && i < s.HunkAdopt.Length; i++)
                {
                    _hunkCheckboxes[i].IsChecked = s.HunkAdopt[i];
                }
                _suppressHunkEvents = false;
            }
            else
            {
                AddDetailSection(
                    "Per-hunk decisions",
                    "No hunk data for this element — choose a whole-body decision below.");
            }

            var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 8, 0, 0) };
            row.Children.Add(MakeDecisionButton("Adopt all (NEW)", delegate { SetMode(entry, s, DecisionMode.AdoptNew); }));
            row.Children.Add(MakeDecisionButton("Keep all (current)", delegate { SetMode(entry, s, DecisionMode.KeepCurrent); }));
            row.Children.Add(MakeDecisionButton("Hand-merge…", delegate { SetMode(entry, s, DecisionMode.HandMerged); }));
            detailPanel.Children.Add(row);

            _handMergePanel = BuildHandMergePanel(entry, s);
            UpdateDecisionLabel(entry, s);
            _handMergePanel.Visibility = s.Mode == DecisionMode.HandMerged ? Visibility.Visible : Visibility.Collapsed;
        }

        private CheckBox MakeHunkCard(ElementDiff entry, ElementUiState s, Hunk hunk)
        {
            var card = new Border
            {
                Background = new SolidColorBrush(Color.FromRgb(0xFB, 0xFB, 0xFB)),
                BorderBrush = new SolidColorBrush(Color.FromRgb(0xC8, 0xC8, 0xC8)),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(3),
                Padding = new Thickness(8),
                Margin = new Thickness(0, 0, 0, 6),
            };

            var cb = new CheckBox
            {
                Content = "adopt NEW",
                IsChecked = false,
                FontSize = 11,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 8, 0),
            };
            cb.Checked += delegate { OnHunkToggled(entry, s); };
            cb.Unchecked += delegate { OnHunkToggled(entry, s); };

            var header = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 4) };
            header.Children.Add(cb);
            header.Children.Add(new TextBlock
            {
                Text = HunkRangeLabel(hunk),
                FontSize = 11,
                FontWeight = FontWeights.Bold,
                VerticalAlignment = VerticalAlignment.Center,
                TextWrapping = TextWrapping.Wrap,
            });

            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            var left = new StackPanel();
            left.Children.Add(MakeReadOnlyPane(hunk.CurrentText, 120));
            Grid.SetColumn(left, 0);
            grid.Children.Add(left);

            var right = new StackPanel { Margin = new Thickness(6, 0, 0, 0) };
            right.Children.Add(MakeReadOnlyPane(hunk.NewText, 120));
            Grid.SetColumn(right, 1);
            grid.Children.Add(right);

            var stack = new StackPanel();
            stack.Children.Add(header);
            stack.Children.Add(grid);
            card.Child = stack;
            detailPanel.Children.Add(card);

            return cb;
        }

        private static string HunkRangeLabel(Hunk hunk)
        {
            string cur = hunk.CurrentStartLine == 0
                ? "CURRENT: (insertion — not present)"
                : "CURRENT lines " + hunk.CurrentStartLine + "–" + (hunk.CurrentStartLine + hunk.CurrentLineCount - 1);
            string nev = hunk.NewStartLine == 0
                ? "NEW: (deletion — not present)"
                : "NEW lines " + hunk.NewStartLine + "–" + (hunk.NewStartLine + hunk.NewLineCount - 1);
            return cur + "   ·   " + nev;
        }

        private void OnHunkToggled(ElementDiff entry, ElementUiState s)
        {
            if (_suppressHunkEvents || _hunkCheckboxes.Count == 0)
            {
                return;
            }

            for (int i = 0; i < _hunkCheckboxes.Count; i++)
            {
                s.HunkAdopt[i] = _hunkCheckboxes[i].IsChecked == true;
            }

            bool allAdopt = true;
            bool anyAdopt = false;
            foreach (bool b in s.HunkAdopt)
            {
                if (b)
                {
                    anyAdopt = true;
                }
                else
                {
                    allAdopt = false;
                }
            }

            DecisionMode mode = allAdopt
                ? DecisionMode.AdoptNew
                : anyAdopt ? DecisionMode.HandMerged : DecisionMode.KeepCurrent;
            SetMode(entry, s, mode, prefillHandEdit: mode == DecisionMode.HandMerged);
        }

        // ── W5.3: GENERATED_UPDATED controls ──────────────────────────────────

        private void BuildGeneratedControls(ElementDiff entry, ElementUiState s)
        {
            AddDetailSection(
                "Decision",
                "The generator changed this element (source or options). Adopt the NEW text, keep the " +
                "CURRENT one, or hand-merge (the editor below pre-fills with the NEW text).");

            var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 8, 0, 0) };
            row.Children.Add(MakeDecisionButton("Adopt NEW", delegate { SetMode(entry, s, DecisionMode.AdoptNew); }));
            row.Children.Add(MakeDecisionButton("Keep current", delegate { SetMode(entry, s, DecisionMode.KeepCurrent); }));
            row.Children.Add(MakeDecisionButton("Hand-merge…", delegate { SetMode(entry, s, DecisionMode.HandMerged); }));
            detailPanel.Children.Add(row);

            _handMergePanel = BuildHandMergePanel(entry, s);
            UpdateDecisionLabel(entry, s);
            _handMergePanel.Visibility = s.Mode == DecisionMode.HandMerged ? Visibility.Visible : Visibility.Collapsed;
        }

        // ── W5.3: hand-merge editor ───────────────────────────────────────────

        private Border BuildHandMergePanel(ElementDiff entry, ElementUiState s)
        {
            var border = new Border
            {
                Background = new SolidColorBrush(Color.FromRgb(0xF4, 0xF9, 0xF4)),
                BorderBrush = new SolidColorBrush(Color.FromRgb(0xB0, 0xD0, 0xB0)),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(3),
                Padding = new Thickness(8),
                Margin = new Thickness(0, 8, 0, 0),
            };

            var stack = new StackPanel();
            stack.Children.Add(new TextBlock
            {
                Text = "Hand-merged text — used verbatim. An empty box is a legal merge (the engine keeps the CURRENT body and warns).",
                FontSize = 11,
                Margin = new Thickness(0, 0, 0, 4),
                TextWrapping = TextWrapping.Wrap,
            });

            var box = new TextBox
            {
                Text = s.HandEdit ?? "",
                AcceptsReturn = true,
                AcceptsTab = true,
                FontFamily = new System.Windows.Media.FontFamily("Consolas"),
                FontSize = 11,
                Height = 160,
                BorderThickness = new Thickness(1),
                BorderBrush = new SolidColorBrush(Color.FromRgb(0xC0, 0xC0, 0xC0)),
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            };
            box.TextChanged += delegate { s.HandEdit = box.Text; };
            _handMergeEditor = box;
            stack.Children.Add(box);

            var btnRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 4, 0, 0) };
            btnRow.Children.Add(MakeDecisionButton("Paste CURRENT", delegate { InsertAtCaret(box, entry.CurrentText); }));
            btnRow.Children.Add(MakeDecisionButton("Paste NEW", delegate { InsertAtCaret(box, entry.NewText); }));
            stack.Children.Add(btnRow);

            border.Child = stack;
            return border;
        }

        private static void InsertAtCaret(TextBox box, string text)
        {
            int start = box.SelectionStart;
            int length = box.SelectionLength;
            string before = box.Text.Substring(0, start);
            string after = box.Text.Substring(start + length);
            box.Text = before + text + after;
            box.SelectionStart = before.Length + text.Length;
            box.SelectionLength = 0;
            box.Focus();
        }

        // ── W5.3: ADDED / REMOVED controls ────────────────────────────────────

        private void BuildAddedControl(ElementDiff entry, ElementUiState s)
        {
            AddDetailSection(
                "Decision",
                "This element is new in the source. Add it to the project, or exclude it (it will not " +
                "appear in the merged output).");

            var cb = new CheckBox
            {
                Content = "Add to project",
                IsChecked = s.AddToProject,
                Margin = new Thickness(0, 4, 0, 4),
                FontSize = 12,
            };
            cb.Checked += delegate { s.AddToProject = true; UpdateDecisionLabel(entry, s); };
            cb.Unchecked += delegate { s.AddToProject = false; UpdateDecisionLabel(entry, s); };
            detailPanel.Children.Add(cb);
        }

        private void BuildRemovedControl(ElementDiff entry, ElementUiState s)
        {
            AddDetailSection(
                "Decision",
                "This element was removed from the source. Keep it in the project as-is, or remove it.");

            var cb = new CheckBox
            {
                Content = "Remove from project",
                IsChecked = s.RemoveFromProject,
                Margin = new Thickness(0, 4, 0, 4),
                FontSize = 12,
            };
            cb.Checked += delegate { s.RemoveFromProject = true; UpdateDecisionLabel(entry, s); };
            cb.Unchecked += delegate { s.RemoveFromProject = false; UpdateDecisionLabel(entry, s); };
            detailPanel.Children.Add(cb);
        }

        // ── W5.3: shared decision plumbing ────────────────────────────────────

        private void SetMode(ElementDiff entry, ElementUiState s, DecisionMode mode, bool prefillHandEdit = false)
        {
            s.Mode = mode;

            if (mode == DecisionMode.HandMerged)
            {
                if (prefillHandEdit && s.HandEdit == null)
                {
                    s.HandEdit = PrefillHandMerge(entry, s);
                }

                if (_handMergeEditor != null && _handMergeEditor.Text != (s.HandEdit ?? ""))
                {
                    _handMergeEditor.Text = s.HandEdit ?? "";
                }

                if (_handMergePanel != null)
                {
                    _handMergePanel.Visibility = Visibility.Visible;
                }
            }
            else
            {
                bool allAdopt = mode == DecisionMode.AdoptNew;
                _suppressHunkEvents = true;
                for (int i = 0; i < _hunkCheckboxes.Count; i++)
                {
                    _hunkCheckboxes[i].IsChecked = allAdopt;
                }
                for (int i = 0; i < s.HunkAdopt.Length; i++)
                {
                    s.HunkAdopt[i] = allAdopt;
                }
                _suppressHunkEvents = false;

                if (_handMergePanel != null)
                {
                    _handMergePanel.Visibility = Visibility.Collapsed;
                }
            }

            UpdateDecisionLabel(entry, s);
        }

        private void UpdateDecisionLabel(ElementDiff entry, ElementUiState s)
        {
            if (_decisionLabel == null)
            {
                return;
            }

            ChunkClassification cls = entry.Classification;
            string text;
            if (cls == ChunkClassification.ADDED)
            {
                text = s.AddToProject
                    ? "Decision: ADD to project (the new element is adopted)"
                    : "Decision: EXCLUDE — the new element will not be added";
            }
            else if (cls == ChunkClassification.REMOVED)
            {
                text = s.RemoveFromProject
                    ? "Decision: REMOVE from project"
                    : "Decision: KEEP in project (the element stays as-is)";
            }
            else if (cls == ChunkClassification.UNCHANGED || cls == ChunkClassification.USER_OWNED)
            {
                text = "Decision: none — display only";
            }
            else if (cls == ChunkClassification.USER_EDITED)
            {
                text = "Decision: keep your edit (the new run made no change here) — display only";
            }
            else
            {
                switch (s.Mode)
                {
                    case DecisionMode.AdoptNew:
                        text = "Decision: ADOPT NEW — the new text replaces this element";
                        break;

                    case DecisionMode.KeepCurrent:
                        text = "Decision: KEEP CURRENT — your version stays";
                        break;

                    case DecisionMode.HandMerged:
                        text = "Decision: HAND-MERGED — the text you edited is used verbatim";
                        break;

                    default:
                        text = "Decision: " + DefaultDecisionFor(cls)
                             + " (classification default — change it with the controls below)";
                        break;
                }
            }

            _decisionLabel.Text = text;
        }

        private static string PrefillHandMerge(ElementDiff entry, ElementUiState s)
        {
            switch (entry.Classification)
            {
                case ChunkClassification.CONFLICT:
                    return ComposeHandMerged(entry, s);

                case ChunkClassification.GENERATED_UPDATED:
                    return entry.NewText ?? "";

                default:
                    return entry.CurrentText ?? "";
            }
        }

        private static Button MakeDecisionButton(string text, Action onClick)
        {
            var b = new Button
            {
                Content = text,
                Padding = new Thickness(10, 4, 10, 4),
                Margin = new Thickness(0, 0, 6, 0),
                FontSize = 11,
            };
            b.Click += delegate { onClick(); };
            return b;
        }

        private void AddDetailSection(string title, string note)
        {
            detailPanel.Children.Add(new TextBlock
            {
                Text = title,
                FontSize = 12,
                FontWeight = FontWeights.Bold,
                Margin = new Thickness(0, 10, 0, 2),
            });
            if (note != null && note != "")
            {
                detailPanel.Children.Add(new TextBlock
                {
                    Text = note,
                    FontSize = 11,
                    Foreground = new SolidColorBrush(Color.FromRgb(0x60, 0x60, 0x60)),
                    Margin = new Thickness(0, 0, 0, 4),
                    TextWrapping = TextWrapping.Wrap,
                });
            }
        }

        private void AddDetailChip(string text)
        {
            detailPanel.Children.Add(new Border
            {
                Background = new SolidColorBrush(Color.FromRgb(0xFF, 0xF3, 0xE0)),
                BorderBrush = new SolidColorBrush(Color.FromRgb(0xE0, 0xC0, 0x80)),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(3),
                Padding = new Thickness(8, 4, 8, 4),
                Margin = new Thickness(0, 0, 0, 4),
                Child = new TextBlock
                {
                    Text = text,
                    FontSize = 11,
                    Foreground = new SolidColorBrush(Color.FromRgb(0x70, 0x50, 0x00)),
                    TextWrapping = TextWrapping.Wrap,
                },
            });
        }

        // ── W5.4: per-element asset panel ─────────────────────────────────────

        private void BuildAssetPanel(ElementDiff entry)
        {
            var newNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            AddAssetNames(newNames, entry.NewText);

            var oldNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            AddAssetNames(oldNames, entry.BaseText);
            AddAssetNames(oldNames, entry.CurrentText);

            var rows = new List<AssetRowInfo>();

            foreach (string name in oldNames)
            {
                rows.Add(newNames.Contains(name)
                    ? new AssetRowInfo(name, AssetStatusFor(name))
                    : new AssetRowInfo(name, "dropped — no longer referenced"));
            }

            foreach (string name in newNames)
            {
                if (!oldNames.Contains(name))
                {
                    rows.Add(new AssetRowInfo(name, "added — new asset"));
                }
            }

            rows.Sort(delegate (AssetRowInfo a, AssetRowInfo b)
            {
                return string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase);
            });

            if (rows.Count == 0)
            {
                AddDetailSection("Assets", "This element references no image assets.");
                return;
            }

            AddDetailSection(
                "Assets",
                rows.Count + (rows.Count == 1 ? " asset" : " assets") + " referenced by this element:");

            foreach (AssetRowInfo row in rows)
            {
                detailPanel.Children.Add(MakeAssetRow(row));
            }
        }

        private static void AddAssetNames(HashSet<string> set, string text)
        {
            // Same extractor the engine's asset delta uses (AssetDeltaResolver) — pure, never throws.
            foreach (string name in AssetDeltaResolver.ExtractAssetNames(text))
            {
                set.Add(name);
            }
        }

        private string AssetStatusFor(string name)
        {
            if (InReplaced(name))
            {
                return "replaced — content changed";
            }

            if (InAdded(name))
            {
                return "added — new asset";
            }

            return "unchanged";
        }

        private bool InAdded(string name)
        {
            if (_report.Assets != null)
            {
                foreach (string n in _report.Assets.Added)
                {
                    if (string.Equals(n, name, StringComparison.OrdinalIgnoreCase))
                    {
                        return true;
                    }
                }
            }

            return false;
        }

        private bool InReplaced(string name)
        {
            if (_report.Assets != null)
            {
                foreach (AssetReplace r in _report.Assets.Replaced)
                {
                    if (r != null && string.Equals(r.Name, name, StringComparison.OrdinalIgnoreCase))
                    {
                        return true;
                    }
                }
            }

            return false;
        }

        private FrameworkElement MakeAssetRow(AssetRowInfo info)
        {
            var grid = new Grid { Margin = new Thickness(0, 2, 0, 2) };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(34) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var thumb = new Border
            {
                Width = 28,
                Height = 28,
                BorderBrush = new SolidColorBrush(Color.FromRgb(0xC0, 0xC0, 0xC0)),
                BorderThickness = new Thickness(1),
                Background = new SolidColorBrush(Color.FromRgb(0xF0, 0xF0, 0xF0)),
                VerticalAlignment = VerticalAlignment.Center,
            };

            ImageSource src = ThumbImageFor(info.Name, info.Status);
            if (src != null)
            {
                thumb.Child = new Image { Source = src, Stretch = Stretch.Uniform };
            }
            else
            {
                thumb.Child = new TextBlock
                {
                    Text = "?",
                    FontSize = 14,
                    FontWeight = FontWeights.Bold,
                    Foreground = new SolidColorBrush(Color.FromRgb(0x90, 0x90, 0x90)),
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                };
            }
            Grid.SetColumn(thumb, 0);
            grid.Children.Add(thumb);

            var name = new TextBlock
            {
                Text = info.Name,
                FontSize = 12,
                Margin = new Thickness(8, 0, 0, 0),
                VerticalAlignment = VerticalAlignment.Center,
                TextWrapping = TextWrapping.NoWrap,
            };
            Grid.SetColumn(name, 1);
            grid.Children.Add(name);

            var status = new TextBlock
            {
                Text = info.Status,
                FontSize = 11,
                Foreground = StatusBrush(info.Status),
                Margin = new Thickness(8, 0, 0, 0),
                VerticalAlignment = VerticalAlignment.Center,
            };
            Grid.SetColumn(status, 2);
            grid.Children.Add(status);

            return grid;
        }

        private ImageSource ThumbImageFor(string name, string status)
        {
            // Added / replaced assets: the staged bitmap from this run (System.Drawing.Bitmap →
            // WPF BitmapImage via the house GraphicsHelper converter — fully qualified so the
            // System.Windows.Media.Color import stays unambiguous).
            if ((status == "added — new asset" || status == "replaced — content changed")
                && _report.Result != null && _report.Result.StagedAssets != null)
            {
                StagedAsset staged;
                if (_report.Result.StagedAssets.TryGetValue(name, out staged)
                    && staged != null && staged.Bitmap != null)
                {
                    try
                    {
                        return Xenon.Helpers.GraphicsHelper.ConvertToBitmapImage(staged.Bitmap);
                    }
                    catch
                    {
                        // Fall through to the project asset (a replaced asset has one).
                    }
                }
            }

            // Unchanged / dropped: the project's current file (or the replaced asset's old file).
            ProjectAsset asset = CurrentAssetByName(name);
            if (asset != null && !string.IsNullOrEmpty(asset.CurrentPath))
            {
                try
                {
                    if (System.IO.File.Exists(asset.CurrentPath))
                    {
                        var bmp = new BitmapImage();
                        bmp.BeginInit();
                        bmp.UriSource = new Uri(asset.CurrentPath, UriKind.Absolute);
                        bmp.CacheOption = BitmapCacheOption.OnLoad;
                        bmp.EndInit();
                        return bmp;
                    }
                }
                catch
                {
                    // Fall through to the "?" placeholder.
                }
            }

            return null;
        }

        private ProjectAsset CurrentAssetByName(string name)
        {
            if (_currentAssets == null)
            {
                return null;
            }

            foreach (ProjectAsset a in _currentAssets)
            {
                if (a != null && string.Equals(a.Name, name, StringComparison.OrdinalIgnoreCase))
                {
                    return a;
                }
            }

            return null;
        }

        private static Brush StatusBrush(string status)
        {
            if (status.StartsWith("dropped", StringComparison.Ordinal))
            {
                return new SolidColorBrush(Color.FromRgb(0xC0, 0x30, 0x30));
            }

            if (status.StartsWith("replaced", StringComparison.Ordinal))
            {
                return new SolidColorBrush(Color.FromRgb(0xB0, 0x60, 0x00));
            }

            if (status.StartsWith("added", StringComparison.Ordinal))
            {
                return new SolidColorBrush(Color.FromRgb(0x20, 0x70, 0x20));
            }

            return new SolidColorBrush(Color.FromRgb(0x60, 0x60, 0x60));
        }

        // ── W5.4: source-HTML preview ─────────────────────────────────────────

        private void BuildSourceHtmlPanel(ElementDiff entry)
        {
            ImportChunk chunk = entry.Chunk;
            if (chunk == null)
            {
                return;
            }

            string newPreview = chunk.SourceHtmlPreview ?? "";
            string basePreview = LookupBasePreview(chunk);

            if (newPreview == "" && basePreview == "")
            {
                return;
            }

            AddDetailSection(
                "Source HTML",
                "The HTML the source page contained for this element (the truncated previews the " +
                "parser stored) — shown as raw markup.");

            var grid = new Grid { Margin = new Thickness(0, 2, 0, 6) };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            var left = new StackPanel();
            left.Children.Add(new TextBlock
            {
                Text = "NEW (this run)",
                FontSize = 10,
                FontWeight = FontWeights.Bold,
                Margin = new Thickness(0, 0, 0, 2),
            });
            left.Children.Add(MakeReadOnlyPane(newPreview == "" ? "(no preview stored by the parser)" : newPreview, 100));
            Grid.SetColumn(left, 0);
            grid.Children.Add(left);

            var right = new StackPanel { Margin = new Thickness(6, 0, 0, 0) };
            right.Children.Add(new TextBlock
            {
                Text = "BASE (snapshot)",
                FontSize = 10,
                FontWeight = FontWeights.Bold,
                Margin = new Thickness(0, 0, 0, 2),
            });
            right.Children.Add(MakeReadOnlyPane(basePreview == "" ? "(no preview stored by the parser)" : basePreview, 100));
            Grid.SetColumn(right, 1);
            grid.Children.Add(right);

            detailPanel.Children.Add(grid);

            detailPanel.Children.Add(
                MakeDecisionButton("Open in browser…", delegate { ShowHtmlInBrowser(newPreview, basePreview); }));
        }

        private string LookupBasePreview(ImportChunk chunk)
        {
            if (_snapshot == null || _snapshot.Elements == null)
            {
                return "";
            }

            // Id first (exact), then fingerprint (the deterministic cross-run identity).
            SnapshotElement match = null;
            if (chunk.Id != null)
            {
                foreach (SnapshotElement se in _snapshot.Elements)
                {
                    if (se != null && string.Equals(se.Id, chunk.Id, StringComparison.Ordinal))
                    {
                        match = se;
                        break;
                    }
                }
            }

            if (match == null && chunk.Fingerprint != null)
            {
                foreach (SnapshotElement se in _snapshot.Elements)
                {
                    if (se != null && string.Equals(se.Fingerprint, chunk.Fingerprint, StringComparison.Ordinal))
                    {
                        match = se;
                        break;
                    }
                }
            }

            if (match == null || match.SourceHtml == null)
            {
                return "";
            }

            return match.SourceHtml.PreviewHtml ?? "";
        }

        private void ShowHtmlInBrowser(string newPreview, string basePreview)
        {
            string page = BuildPreviewPage(newPreview, basePreview);

            var w = new Window
            {
                Title = "Source HTML — diff preview",
                Width = 900,
                Height = 700,
                Owner = this,
                ShowInTaskbar = false,
            };

            var view = new WebView2();
            w.Content = view;

            bool disposed = false;
            w.Closed += delegate
            {
                if (!disposed)
                {
                    disposed = true;
                    try
                    {
                        view.Dispose();
                    }
                    catch
                    {
                        // Already gone.
                    }
                }
            };

            w.Show();

            // WebView2 init is async and must complete on the UI thread; awaiting the dispatcher
            // lambda keeps this fully awaited (no fire-and-forget Task, no CS4014).
            Task.Run(async delegate
            {
                try
                {
                    await Dispatcher.InvokeAsync(async delegate
                    {
                        await view.EnsureCoreWebView2Async();
                        view.NavigateToString(page);
                    });
                }
                catch
                {
                    // WebView2 runtime unavailable — fall back to a plain read-only view.
                    await Dispatcher.InvokeAsync(delegate
                    {
                        w.Content = new TextBox
                        {
                            Text = "WebView2 is unavailable on this machine — raw HTML below.\n\n" + page,
                            IsReadOnly = true,
                            AcceptsReturn = true,
                            FontFamily = new System.Windows.Media.FontFamily("Consolas"),
                            FontSize = 11,
                            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                        };
                    });
                }
            });
        }

        private static string BuildPreviewPage(string newPreview, string basePreview)
        {
            // The previews are untrusted web-page HTML — escape and display as raw markup, never
            // render them live (they could carry scripts).
            var sb = new StringBuilder();
            sb.AppendLine("<!DOCTYPE html>");
            sb.AppendLine("<html><head><meta charset=\"utf-8\">");
            sb.AppendLine("<title>Source HTML — diff preview</title>");
            sb.AppendLine("<style>");
            sb.AppendLine("body { font-family: system-ui, sans-serif; margin: 16px; }");
            sb.AppendLine("h2 { font-size: 16px; margin: 18px 0 6px 0; }");
            sb.AppendLine("pre { white-space: pre-wrap; word-break: break-word; background: #f6f6f6;");
            sb.AppendLine("     border: 1px solid #ddd; border-radius: 4px; padding: 10px;");
            sb.AppendLine("     font-family: Consolas, monospace; font-size: 12px; }");
            sb.AppendLine(".none { color: #888; }");
            sb.AppendLine("</style></head><body>");
            sb.AppendLine("<h2>NEW (this run)</h2>");
            if (newPreview == "")
            {
                sb.AppendLine("<p class=\"none\">(no preview stored by the parser)</p>");
            }
            else
            {
                sb.AppendLine("<pre>" + System.Net.WebUtility.HtmlEncode(newPreview) + "</pre>");
            }
            sb.AppendLine("<h2>BASE (snapshot)</h2>");
            if (basePreview == "")
            {
                sb.AppendLine("<p class=\"none\">(no preview stored by the parser)</p>");
            }
            else
            {
                sb.AppendLine("<pre>" + System.Net.WebUtility.HtmlEncode(basePreview) + "</pre>");
            }
            sb.AppendLine("</body></html>");
            return sb.ToString();
        }

        // ── W5.3: state + decision materialization ────────────────────────────

        private ElementUiState StateFor(ElementDiff entry)
        {
            ElementUiState s;
            if (_uiState.TryGetValue(entry, out s))
            {
                return s;
            }

            s = new ElementUiState();
            s.HunkAdopt = new bool[EffectiveHunks(entry).Count];
            _uiState[entry] = s;
            return s;
        }

        private static List<Hunk> EffectiveHunks(ElementDiff entry)
        {
            if (entry.Hunks != null && entry.Hunks.Count > 0)
            {
                return entry.Hunks;
            }

            // No hunk data (only CONFLICT / GENERATED_UPDATED carry real hunks) — treat the whole
            // body as one pseudo-hunk when the texts actually differ.
            if (entry.BaseText != entry.CurrentText
                || entry.CurrentText != entry.NewText
                || entry.BaseText != entry.NewText)
            {
                var hunk = new Hunk
                {
                    IsChange = true,
                    CurrentStartLine = 1,
                    CurrentLineCount = CountLines(entry.CurrentText),
                    NewStartLine = 1,
                    NewLineCount = CountLines(entry.NewText),
                    CurrentText = entry.CurrentText,
                    NewText = entry.NewText,
                };
                return new List<Hunk> { hunk };
            }

            return new List<Hunk>();
        }

        private static int CountLines(string text)
        {
            if (string.IsNullOrEmpty(text))
            {
                return 0;
            }

            int count = 1;
            foreach (char c in text)
            {
                if (c == '\n')
                {
                    count++;
                }
            }

            // A trailing terminator does not start a new (empty) line.
            if (text.EndsWith("\n", StringComparison.Ordinal))
            {
                count--;
            }

            return count;
        }

        private static string ComposeHandMerged(ElementDiff entry, ElementUiState s)
        {
            List<Hunk> hunks = EffectiveHunks(entry);
            if (hunks.Count == 0)
            {
                return entry.CurrentText ?? "";
            }

            // Walk the hunks in order over the CURRENT text: gap lines are kept verbatim from
            // CURRENT, and each hunk contributes its NEW text when adopted, its CURRENT text
            // otherwise. Positions are monotone (hunks are disjoint and ordered).
            string current = entry.CurrentText ?? "";
            var sb = new StringBuilder();
            int pos = 0;

            for (int i = 0; i < hunks.Count; i++)
            {
                Hunk hunk = hunks[i];
                if (hunk == null)
                {
                    continue;
                }

                int start = LineStartOffset(current, hunk.CurrentStartLine);
                if (start < pos)
                {
                    start = pos;
                }

                sb.Append(current.Substring(pos, start - pos));

                bool adopted = i < s.HunkAdopt.Length && s.HunkAdopt[i];
                sb.Append(adopted ? (hunk.NewText ?? "") : (hunk.CurrentText ?? ""));

                // Advance past this hunk's CURRENT-side span (the next gap starts after it).
                int end = LineStartOffset(current, hunk.CurrentStartLine + hunk.CurrentLineCount);
                if (end < start)
                {
                    end = start;
                }
                pos = end;
            }

            if (pos < current.Length)
            {
                sb.Append(current.Substring(pos));
            }

            return sb.ToString();
        }

        /// <summary>
        /// The character offset where 1-based line <paramref name="line"/> begins (a <c>\n</c>
        /// starts the next line; CRLF counts once). Line ≤ 1 → 0 (also the opposite-side-insertion
        /// case); past the end → <c>text.Length</c>.
        /// </summary>
        private static int LineStartOffset(string text, int line)
        {
            if (string.IsNullOrEmpty(text) || line <= 1)
            {
                return 0;
            }

            int seen = 1; // the first line
            for (int i = 0; i < text.Length; i++)
            {
                if (text[i] == '\n')
                {
                    seen++;
                    if (seen >= line)
                    {
                        return i + 1;
                    }
                }
            }

            return text.Length;
        }

        /// <summary>
        /// Mirror of the differ's <c>DefaultDecision</c> (ThreeWayChunkDiffer) — the classification
        /// default the engine applies when <see cref="ChunkDecision.Default"/> is left in place.
        /// </summary>
        private static ChunkDecision DefaultDecisionFor(ChunkClassification cls)
        {
            switch (cls)
            {
                case ChunkClassification.GENERATED_UPDATED:
                case ChunkClassification.ADDED:
                    return ChunkDecision.AdoptNew;

                case ChunkClassification.USER_EDITED:
                case ChunkClassification.CONFLICT:
                case ChunkClassification.REMOVED:
                    return ChunkDecision.KeepCurrent;

                default:
                    return ChunkDecision.Default;
            }
        }

        private void ResetToDefaults()
        {
            _uiState.Clear();
        }

        private void MaterializeDecisions()
        {
            foreach (ElementDiff entry in _allEntries)
            {
                if (entry == null)
                {
                    continue;
                }

                ElementUiState s = null;
                _uiState.TryGetValue(entry, out s);

                switch (entry.Classification)
                {
                    case ChunkClassification.ADDED:
                        // Default on ADDED would resolve to AdoptNew — an unchecked "Add to
                        // project" must EXCLUDE the element, not adopt it.
                        entry.Decision = s == null || s.AddToProject
                            ? ChunkDecision.AdoptNew
                            : ChunkDecision.Delete;
                        entry.HandMergedText = "";
                        break;

                    case ChunkClassification.REMOVED:
                        entry.Decision = s != null && s.RemoveFromProject
                            ? ChunkDecision.Delete
                            : ChunkDecision.KeepCurrent;
                        entry.HandMergedText = "";
                        break;

                    case ChunkClassification.CONFLICT:
                    case ChunkClassification.GENERATED_UPDATED:
                        if (s == null || s.Mode == DecisionMode.Auto)
                        {
                            entry.Decision = DefaultDecisionFor(entry.Classification);
                        }
                        else if (s.Mode == DecisionMode.HandMerged)
                        {
                            entry.Decision = ChunkDecision.HandMerged;
                            // HandEdit != null wins (an empty string is a deliberate merge — the
                            // engine keeps the CURRENT body and warns); null → prefill.
                            entry.HandMergedText = s.HandEdit ?? PrefillHandMerge(entry, s);
                        }
                        else
                        {
                            entry.Decision = s.Mode == DecisionMode.AdoptNew
                                ? ChunkDecision.AdoptNew
                                : ChunkDecision.KeepCurrent;
                        }

                        if (entry.Decision != ChunkDecision.HandMerged)
                        {
                            entry.HandMergedText = "";
                        }
                        break;

                    default:
                        entry.Decision = ChunkDecision.Default;
                        entry.HandMergedText = "";
                        break;
                }
            }
        }

        private void AddDetailLine(string text, bool bold)
        {
            detailPanel.Children.Add(new TextBlock
            {
                Text = text,
                FontSize = bold ? 14 : 12,
                FontWeight = bold ? FontWeights.Bold : FontWeights.Normal,
                Margin = new Thickness(0, 0, 0, bold ? 8 : 2),
                TextWrapping = TextWrapping.Wrap,
            });
        }

        private void AddDetailMeta(string label, string value)
        {
            if (string.IsNullOrEmpty(value))
            {
                return;
            }

            var grid = new Grid { Margin = new Thickness(0, 0, 0, 2) };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(120) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            TextBlock l = new TextBlock
            {
                Text = label,
                FontSize = 11,
                Foreground = new SolidColorBrush(Color.FromRgb(0x60, 0x60, 0x60)),
                VerticalAlignment = VerticalAlignment.Top,
            };
            Grid.SetColumn(l, 0);
            grid.Children.Add(l);

            TextBlock v = new TextBlock
            {
                Text = value,
                FontSize = 12,
                TextWrapping = TextWrapping.Wrap,
            };
            Grid.SetColumn(v, 1);
            grid.Children.Add(v);

            detailPanel.Children.Add(grid);
        }

        private void AddDetailNote(string text)
        {
            detailPanel.Children.Add(new Border
            {
                Background = new SolidColorBrush(Color.FromRgb(0xF0, 0xF0, 0xF0)),
                CornerRadius = new CornerRadius(3),
                Padding = new Thickness(8),
                Margin = new Thickness(0, 10, 0, 0),
                Child = new TextBlock
                {
                    Text = text,
                    FontSize = 11,
                    Foreground = new SolidColorBrush(Color.FromRgb(0x40, 0x40, 0x40)),
                    TextWrapping = TextWrapping.Wrap,
                },
            });
        }

        // ── Caption + helpers ─────────────────────────────────────────────────

        /// <summary>
        /// The row caption: the first non-blank, non-comment line of the representative
        /// chunk's <c>XenonCode</c> (the chunk is the THEIRS side for paired/ADDED entries and
        /// the BASE side for REMOVED — that is what <see cref="ElementDiff.Chunk"/> carries),
        /// truncated to <see cref="CaptionMaxLength"/>. Fallback chain: <c>Chunk.Type</c> →
        /// <c>Chunk.Id</c> (sys-region markers carry no <c>type</c> attribute, so <c>sys:header</c>
        /// etc. is the right visible label there).
        /// </summary>
        static string DeriveCaption(ImportChunk chunk)
        {
            if (chunk != null && !string.IsNullOrEmpty(chunk.XenonCode))
            {
                foreach (string raw in chunk.XenonCode.Split('\n'))
                {
                    string line = raw.Trim();
                    if (line.Length == 0)
                    {
                        continue;
                    }

                    if (line.StartsWith("///", StringComparison.Ordinal)
                        || line.StartsWith("//", StringComparison.Ordinal))
                    {
                        continue;
                    }

                    if (line.Length > CaptionMaxLength)
                    {
                        line = line.Substring(0, CaptionMaxLength) + "…";
                    }

                    return line;
                }
            }

            if (chunk != null && !string.IsNullOrEmpty(chunk.Type))
            {
                return chunk.Type;
            }

            return chunk != null && !string.IsNullOrEmpty(chunk.Id) ? chunk.Id : "(no code)";
        }

        static Brush BadgeBrush(ChunkClassification classification)
        {
            Color color = classification switch
            {
                ChunkClassification.UNCHANGED => Color.FromRgb(0x8A, 0x8A, 0x8A),
                ChunkClassification.GENERATED_UPDATED => Color.FromRgb(0x1E, 0x66, 0xC7),
                ChunkClassification.USER_EDITED => Color.FromRgb(0x2E, 0x7D, 0x32),
                ChunkClassification.CONFLICT => Color.FromRgb(0xC0, 0x39, 0x2B),
                ChunkClassification.ADDED => Color.FromRgb(0x1B, 0x7F, 0x79),
                ChunkClassification.REMOVED => Color.FromRgb(0xB4, 0x6A, 0x0D),
                ChunkClassification.USER_OWNED => Color.FromRgb(0x6A, 0x3D, 0x9A),
                _ => Color.FromRgb(0x8A, 0x8A, 0x8A),
            };
            return new SolidColorBrush(color);
        }

        static string FormatValue(object value)
        {
            if (value == null)
            {
                return "(unset)";
            }

            string text = value.ToString();
            return string.IsNullOrEmpty(text) ? "(empty)" : text;
        }

        /// <summary>The first 12 hex chars of a sha256 ("" when blank).</summary>
        static string Sha16(string sha)
        {
            if (string.IsNullOrEmpty(sha))
            {
                return "";
            }

            return sha.Length > 12 ? sha.Substring(0, 12) : sha;
        }

        // ── Buttons (plan §5.2) ───────────────────────────────────────────────

        private void ApplyDefaultsButton_Click(object sender, RoutedEventArgs e)
        {
            if (_applyInvoked)
            {
                return;
            }

            _applyInvoked = true;

            // "Apply defaults…" = the classification defaults for every element (the W5.1
            // behavior): discard any per-element choices made in the detail pane, materialize
            // the defaults, then hand back to the caller's two-step confirm + apply flow
            // (plan §5.3: Apply is two-step; this window closes first, then the caller's
            // dialogs run).
            ResetToDefaults();
            MaterializeDecisions();

            _onApplyDefaults?.Invoke();
            Close();
        }

        private void ApplySelectionButton_Click(object sender, RoutedEventArgs e)
        {
            if (_applyInvoked)
            {
                return;
            }

            _applyInvoked = true;

            // "Apply selection…" = the per-element decisions as made in the detail pane (W5.3):
            // materialize them into the report, then the same two-step confirm + apply flow.
            MaterializeDecisions();

            _onApplyDefaults?.Invoke();
            Close();
        }

        private void ExportReportButton_Click(object sender, RoutedEventArgs e)
        {
            string suggested = "reimport-diff-report.html";
            var sfd = new Microsoft.Win32.SaveFileDialog
            {
                Title = "Export re-import diff report (HTML)",
                Filter = "HTML report (*.html)|*.html",
                FileName = suggested,
            };

            if (sfd.ShowDialog(this) != true)
            {
                return; // user cancelled — nothing to do
            }

            try
            {
                File.WriteAllText(sfd.FileName, BuildHtmlReport(), Encoding.UTF8);
                MessageBox.Show(
                    this,
                    "Report saved to:\r\n" + sfd.FileName,
                    "Re-Import LSB Service — Report exported",
                    MessageBoxButton.OK,
                    MessageBoxImage.Information);
            }
            catch (Exception ex)
            {
                MessageBox.Show(
                    this,
                    "The report could not be saved:\r\n\r\n" + ex.Message,
                    "Re-Import LSB Service — Report export failed",
                    MessageBoxButton.OK,
                    MessageBoxImage.Error);
            }
        }

        private void CancelButton_Click(object sender, RoutedEventArgs e)
        {
            Close();
        }

        // ── HTML report export (plan §5.3: "the HTML report export … for offline review") ──

        /// <summary>
        /// A self-contained, offline-readable HTML rendering of the diff report: the summary
        /// bar, the options delta, the element table (badge, type, caption, source indicator,
        /// change reason) and the asset delta. Every value is HTML-escaped. (The plan names
        /// <c>GenerateHTMLReport</c> as the precedent; that helper renders the import wizard's
        /// own data shape, so the report DTO is rendered here directly — same purpose.)
        /// </summary>
        string BuildHtmlReport()
        {
            var sb = new StringBuilder();
            sb.Append("<!DOCTYPE html>\r\n");
            sb.Append("<html><head><meta charset=\"utf-8\">");
            sb.Append("<title>Re-Import LSB Service — Diff Report</title>");
            sb.Append("<style>");
            sb.Append("body{font-family:Segoe UI,Arial,sans-serif;margin:24px;color:#222}");
            sb.Append("h1{font-size:20px}h2{font-size:15px;margin-top:22px}");
            sb.Append("table{border-collapse:collapse;width:100%;margin-top:8px}");
            sb.Append("th,td{border:1px solid #ccc;padding:4px 8px;text-align:left;font-size:13px;vertical-align:top}");
            sb.Append("th{background:#f2f2f2}");
            sb.Append(".badge{display:inline-block;color:#fff;border-radius:3px;padding:1px 6px;font-size:11px;font-weight:bold}");
            sb.Append(".meta{color:#666;font-size:12px}");
            sb.Append(".note{background:#f0f0f0;border-radius:3px;padding:8px;margin-top:10px;font-size:12px}");
            sb.Append("code{background:#f4f4f4;padding:0 4px}");
            sb.Append("</style></head><body>");

            sb.Append("<h1>Re-Import LSB Service — Diff Report</h1>");
            sb.Append("<p class=\"meta\">Exported " + Escape(DateTime.Now.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture))
                      + " — the project was NOT modified by viewing or exporting this report.</p>");

            // Summary (mirrors the summary bar).
            int n = _report.UnchangedCount + _report.GeneratedUpdatedCount + _report.UserEditedCount
                    + _report.ConflictCount + _report.AddedCount + _report.RemovedCount
                    + _report.UserOwnedCount;
            sb.Append("<p><b>" + n + " elements:</b> " + _report.UnchangedCount + " unchanged · "
                      + _report.GeneratedUpdatedCount + " updated · "
                      + _report.UserEditedCount + " edited · "
                      + _report.ConflictCount + " conflicts · "
                      + _report.AddedCount + " added · "
                      + _report.RemovedCount + " removed"
                      + (_report.UserOwnedCount > 0 ? " · " + _report.UserOwnedCount + " user-owned" : "") + "</p>");
            sb.Append("<p><b>Options:</b> "
                      + (_report.OptionsChangedCount == 0 ? "no changes" : _report.OptionsChangedCount + " changed")
                      + "</p>");
            string state = _report.SourceHtmlChanged ? "changed since the import" : "identical to the import";
            sb.Append("<p><b>Source HTML:</b> " + Escape(state));
            if (Sha16(_report.SnapshotSourceHtmlSha256) != "" && Sha16(_report.NewSourceHtmlSha256) != "")
            {
                sb.Append(" (sha <code>" + Escape(_report.SnapshotSourceHtmlSha256) + "</code> → <code>"
                          + Escape(_report.NewSourceHtmlSha256) + "</code>)");
            }
            sb.Append("</p>");

            // Options delta.
            if (_report.OptionsChangedCount > 0 && _report.OptionChanges != null && _report.OptionChanges.Count > 0)
            {
                sb.Append("<h2>Options (" + _report.OptionsChangedCount + " changed)</h2>");
                sb.Append("<table><tr><th>Setting</th><th>Previous</th><th>Current</th></tr>");
                foreach (OptionChange change in _report.OptionChanges)
                {
                    if (change == null)
                    {
                        continue;
                    }

                    sb.Append("<tr><td>" + Escape(change.Name)
                              + (change.AffectsElementCount ? " <span class=\"meta\">(changes the element count)</span>" : "")
                              + "</td><td>" + Escape(FormatValue(change.Previous))
                              + "</td><td>" + Escape(FormatValue(change.Current)) + "</td></tr>");
                }
                sb.Append("</table>");
            }

            // Element table (in report order = display order).
            sb.Append("<h2>Elements (" + _allEntries.Count + ")</h2>");
            sb.Append("<table><tr><th>Status</th><th>Type</th><th>Caption</th><th>Source</th><th>Change reason</th></tr>");
            foreach (ElementDiff entry in _allEntries)
            {
                if (entry == null)
                {
                    continue;
                }

                ImportChunk chunk = entry.Chunk;
                string typeLabel = chunk != null && !string.IsNullOrEmpty(chunk.Type)
                    ? chunk.Type
                    : (chunk != null ? chunk.Id : "");
                string indicator = SourceIndicator(entry);

                sb.Append("<tr>");
                sb.Append("<td><span class=\"badge\" style=\"background:" + BadgeCss(entry.Classification)
                          + "\">" + Escape(entry.Classification.ToString()) + "</span></td>");
                sb.Append("<td>" + Escape(typeLabel)
                          + (chunk != null && !string.IsNullOrEmpty(chunk.BlockType) ? "<br><span class=\"meta\">" + Escape(chunk.BlockType) + "</span>" : "")
                          + "</td>");
                sb.Append("<td>" + Escape(DeriveCaption(chunk)) + "</td>");
                sb.Append("<td>" + Escape(indicator) + "</td>");
                sb.Append("<td>" + Escape(entry.ChangeReason != "" ? entry.ChangeReason : "—") + "</td>");
                sb.Append("</tr>");
            }
            sb.Append("</table>");

            // Asset delta.
            if (_report.Assets != null)
            {
                sb.Append("<h2>Assets</h2>");
                sb.Append("<p><b>" + _report.Assets.Added.Count + " added:</b> "
                          + Escape(string.Join(", ", _report.Assets.Added)) + "</p>");
                sb.Append("<p><b>" + _report.Assets.Replaced.Count + " replaced:</b> ");
                if (_report.Assets.Replaced.Count > 0)
                {
                    sb.Append(Escape(string.Join(", ", _report.Assets.Replaced.Select(r => r != null ? r.Name : ""))));
                }
                else
                {
                    sb.Append("—");
                }
                sb.Append("</p>");
                sb.Append("<p><b>" + _report.Assets.Orphans.Count + " orphaned</b> (reported only — not deleted): "
                          + Escape(string.Join(", ", _report.Assets.Orphans)) + "</p>");
            }

            sb.Append("<div class=\"note\">Summary report (plan §5.2) — per-element 3-pane diffs, hunk decisions and asset/source previews live in the diff window (W5.3 / W5.4). Applying (defaults or your per-element selection) goes through the two-step confirm (Apply… → Confirm merge); this report is read-only.</div>");
            sb.Append("</body></html>");
            return sb.ToString();
        }

        static string SourceIndicator(ElementDiff entry)
        {
            if (entry.Classification == ChunkClassification.UNCHANGED)
            {
                return "✓ same";
            }

            if (entry.Classification == ChunkClassification.USER_OWNED)
            {
                return "— user text";
            }

            if (entry.ChangeReason == ThreeWayChunkDiffer.ReasonNoSourceChange)
            {
                return "⚙ generator";
            }

            return "✎ source";
        }

        static string BadgeCss(ChunkClassification classification)
        {
            return classification switch
            {
                ChunkClassification.UNCHANGED => "#8A8A8A",
                ChunkClassification.GENERATED_UPDATED => "#1E66C7",
                ChunkClassification.USER_EDITED => "#2E7D32",
                ChunkClassification.CONFLICT => "#C0392B",
                ChunkClassification.ADDED => "#1B7F79",
                ChunkClassification.REMOVED => "#B46A0D",
                ChunkClassification.USER_OWNED => "#6A3D9A",
                _ => "#8A8A8A",
            };
        }

        /// <summary>HTML-escapes the five significant characters (order matters: &amp; first).</summary>
        static string Escape(string text)
        {
            if (string.IsNullOrEmpty(text))
            {
                return "";
            }

            return text.Replace("&", "&amp;")
                       .Replace("<", "&lt;")
                       .Replace(">", "&gt;")
                       .Replace("\"", "&quot;")
                       .Replace("'", "&#39;");
        }
    }
}
