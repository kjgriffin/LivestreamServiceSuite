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
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Resources;
using System.Windows.Threading;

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
    /// BASE | CURRENT | NEW diff (R2-2: only the changed characters of a modified line are
    /// highlighted; R2-4: scrollable panes + ±10 progressive context around
    /// each change) + the per-hunk / global adopt-keep-hand-merge decisions
    /// (W5.3), the rendered source-HTML preview — the MAIN display of the element's source
    /// HTML (WebView2, NEW | BASE side-by-side, R2-5), with the raw markup demoted to a
    /// "View raw (debug)…" window — and the per-element asset thumbnails (W5.4).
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

        // ui-improvement item 4: the source file's full path — the sidecar CSS folder
        // (<service>_files/*.css) is derived from it for the rendered preview.
        private readonly string _sourceHtmlPath;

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
        // R2-6: the CONFLICT pane's "Remove from project" checkbox — one detail pane at a
        // time, reassigned on every BuildDetail like the other live references.
        private CheckBox _removeConflictCb;

        // ui-improvement item 2a: the context window behind the currently displayed hunk cards.
        // LineDiff.DefaultContext (3) = the engine's own hunks; anything else re-runs
        // LineDiff.Diff over (CurrentText, NewText) with that window.
        // "All" maps to 1_000_000 (int.MaxValue overflows `re + context` inside BuildHunks).
        private const int AllContextLines = 1_000_000;
        private int _contextLines = LineDiff.DefaultContext;
        private ElementDiff _currentEntry;
        private bool _suppressContextEvent;

        // ui-improvement item 2b: the reference side each pane's lines are colored against
        // (BASE / CURRENT / NEW). Window-level, like _contextLines, so the choice persists
        // across row selection.
        private ReferenceSide _referenceSide = ReferenceSide.Base;

        // The live pane grid inside panesHost (item 2b) — replaced in place when the
        // reference changes so the classification notes below it keep their position.
        private FrameworkElement _paneGrid;

        // R2-4: how many context lines the panes show around each change run (default 10,
        // stepped ±10 by the header buttons, floored at 0). Window-level, like _referenceSide,
        // so the choice persists across row selection. Deliberately distinct from _contextLines
        // (item 2a), which only re-diffs the CONFLICT hunk cards.
        private int _paneContext = 10;
        private TextBlock _paneContextLabel;

        // R2-4: the pane view mode (window-level, like _referenceSide, so it persists across
        // row selection). Element = the chunk texts diffed against the selected reference
        // (item 2b). WholeFile = each side's ENTIRE file (Result.{Base,Current,New}Text) with
        // the chunk's span highlighted and cross-pane scroll sync (MapLines line map) — so the
        // user can see the element in the context of the file above/below it.
        private PaneView _paneView = PaneView.Element;
        // The header controls that only make sense in Element mode (the Reference combo, the
        // legend, the pane-context stepper) — collapsed in WholeFile mode.
        private StackPanel _elementHeaderControls;

        // R2-4: the whole-file panes currently participating in scroll sync (rebuilt with the
        // pane grid; empty in Element mode). _syncLock guards against re-entry (setting a
        // pane's offset fires its own ScrollChanged). _syncMaps caches the ordered-pair line
        // correspondence maps (LineDiff.MapLines — pure engine).
        private readonly List<SyncPane> _syncPanes = new List<SyncPane>();
        private bool _syncLock;
        private readonly Dictionary<long, int[]> _syncMaps = new Dictionary<long, int[]>();

        // R2-3 (replaces ui-improvement item 3's flaky 300ms hover popup): the
        // asset-thumbnail preview is now click-driven. Hovering a real thumbnail shows the
        // magnifying-glass cursor (Cursors\magnifier.cur, a "click to preview" affordance);
        // clicking opens ONE shared non-modal window (Owner = this) — default 700×560,
        // freely resizable — with the image filling it (Stretch = Uniform). Clicking the
        // same thumbnail again, Esc, X, or switching element closes it.
        // _assetPreviewName/_assetPreviewSource identify what the window currently shows
        // (null when it is closed) so the same-thumbnail click toggles it shut.
        private Window _assetPreview;
        private string _assetPreviewName;
        private ImageSource _assetPreviewSource;

        // R2-5: the rendered source-HTML main display — one persistent WebView2 in
        // previewHost (created lazily; the first EnsureCoreWebView2Async is awaited before
        // the first navigation, and _previewGen guards against a slow init racing a
        // later selection). The temp page is written once and overwritten per selection
        // (the wizard's file:// pattern); the CSS sidecar copies are cached for the window
        // lifetime. _previewBroken = the WebView2 runtime is missing → the host keeps a
        // read-only raw fallback instead. The _previewHtml* fields back the "View raw
        // (debug)…" and "Open in browser…" buttons for the current selection.
        private WebView2 _previewView;
        private bool _previewBroken;
        private int _previewGen;
        private string _previewTempPage;
        // R2-5: the first RefreshPreview runs during construction (RefreshList → BuildDetail)
        // — before this window's Show(). Its init + navigate are captured here and flushed
        // by Window_IsVisibleChanged once the window is visible (the browser window's
        // proven attach → show → init → navigate ordering).
        private PendingPreview? _pendingPreview;
        private List<string> _previewCssFiles;
        private string _previewHtmlNew;
        private string _previewStoredNew;
        private string _previewBaseRaw;

        /// <summary>The decision mode for one element (W5.3).</summary>
        private enum DecisionMode
        {
            /// <summary>No override — the classification default applies.</summary>
            Auto,
            AdoptNew,
            KeepCurrent,
            HandMerged,
        }

        /// <summary>ui-improvement item 2b: which side a pane's lines are diffed against.</summary>
        private enum ReferenceSide
        {
            Base,
            Current,
            New,
        }

        /// <summary>R2-4: the pane view mode (Element chunks vs whole files).</summary>
        private enum PaneView
        {
            Element,
            WholeFile,
        }

        /// <summary>
        /// The user's per-element UI state (W5.3). <see cref="HandEdit"/> is <c>null</c> until
        /// the user first produces a hand-merge (the prefill is stored there the moment the
        /// editor is filled — so an empty string is a deliberate, legal merge);
        /// <see cref="HunkAdopt"/> mirrors the hunk checkboxes (index = position in
        /// <see cref="ActiveHunks"/>); <see cref="Hunks"/> is the re-diffed hunk list for the
        /// currently selected context window (null = the engine's default context of 3 —
        /// ui-improvement item 2a).
        /// </summary>
        private class ElementUiState
        {
            public DecisionMode Mode = DecisionMode.Auto;
            public bool[] HunkAdopt;
            public string HandEdit;
            // R2-6: the "Remove from project" strategy — the UI mirror of the engine's
            // Delete decision. Default is per classification (set in StateFor): REMOVED
            // (unedited dropped) starts checked (REMOVE is the engine default); CONFLICT
            // (user-edited dropped) starts unchecked (KeepCurrent is the default — the user
            // picks the strategy: keep / adopt / hand-merge / remove).
            public bool RemoveFromProject;
            public bool AddToProject = true;
            public List<Hunk> Hunks;
        }

        /// <summary>R2-4: which side of the re-import a pane shows (whole-file mode).</summary>
        private enum WholeSide
        {
            Base,
            Current,
            New,
        }

        /// <summary>One diff pane (title + text) in the 3-pane view (W5.3).</summary>
        private class PaneSpec
        {
            public PaneSpec(string title, string text, WholeSide side)
            {
                Title = title;
                Text = text;
                Side = side;
            }

            public string Title { get; }
            public string Text { get; }

            /// <summary>R2-4: the side this pane's text belongs to (whole-file panes show
            /// that side's entire file; element panes show that side's chunk).</summary>
            public WholeSide Side { get; }
        }

        /// <summary>
        /// R2-4: one whole-file pane participating in cross-pane scroll sync.
        /// <see cref="Host"/> has exactly one child per rendered line (whole-file mode renders
        /// the side's own file 1:1), so a line index is both a row index and a file-line index —
        /// what the <see cref="LineDiff.MapLines"/> correspondence map needs.
        /// </summary>
        private class SyncPane
        {
            public WholeSide Side;
            public ScrollViewer Viewer;
            public StackPanel Host;
            public string Text; // the side's whole file — the MapLines source for this pane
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
        /// thumbnails for unchanged/dropped assets (W5.4);
        /// <paramref name="sourceHtmlPath"/> (optional, ui-improvement item 4) is the full path
        /// of the source HTML file — the window derives the Chrome-save sidecar folder
        /// (<c>&lt;service&gt;_files/*.css</c>) from it to render the source-HTML preview styled;
        /// null → the preview renders unstyled and the raw-markup view still works.
        /// </summary>
        public LSBReImportDiffUI(
            ReImportDiffReport report,
            Action onApplyDefaults,
            ImportSnapshot snapshot = null,
            IEnumerable<ProjectAsset> currentAssets = null,
            string sourceHtmlPath = null)
        {
            if (report == null)
            {
                throw new ArgumentNullException(nameof(report));
            }

            _report = report;
            _onApplyDefaults = onApplyDefaults;
            _snapshot = snapshot;
            _sourceHtmlPath = string.IsNullOrEmpty(sourceHtmlPath) ? null : sourceHtmlPath;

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

            // R2-5: the constructor's initial RefreshPreview (RefreshList → BuildDetail) runs
            // before this window's Show() — the WebView2 init + navigate it defers flush here,
            // once the window is actually visible (the browser window's proven ordering).
            IsVisibleChanged += Window_IsVisibleChanged;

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

            // R2-5: the rendered preview writes a temp page (and cached CSS copies) next to
            // the user's temp folder — clean them up when the window closes.
            Closing += Preview_Closing;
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

        // ── Layout: GridSplitter clamp + zone fitting (ui-improvement item 1) ────

        private const double SidebarMinWidth = 220;
        private const double DetailMinWidth = 380;

        private void Splitter_DragCompleted(object sender, DragCompletedEventArgs e)
        {
            // R2-1: the splitter now resizes the sidebar column, so clamp it between a
            // minimum and a maximum — the maximum leaves the detail (Star) column enough
            // width to stay usable (min DetailMinWidth) instead of letting the sidebar
            // swallow the whole window.
            if (sidebarColumn.Width.IsAbsolute)
            {
                double available = centerGrid.ActualWidth;
                double max = Math.Max(SidebarMinWidth, available - DetailMinWidth);
                sidebarColumn.Width = new GridLength(
                    Math.Clamp(sidebarColumn.Width.Value, SidebarMinWidth, max), GridUnitType.Pixel);
            }
        }

        private void DetailArea_SizeChanged(object sender, SizeChangedEventArgs e)
        {
            FitDetailZones(e.NewSize.Height);
        }

        /// <summary>
        /// The top and bottom zones are Auto rows with their own content (and unbounded
        /// desired heights); <see cref="FitDetailZones"/> caps the bottom zone so the
        /// Star rows always keep their minimums (pane 240px, rendered preview 140px — R2-5)
        /// (ui-improvement item 1).
        /// </summary>
        private void FitDetailZones(double availableHeight)
        {
            if (availableHeight <= 0)
            {
                return;
            }

            // 190px = the top zone budget (topScroll.MaxHeight in the XAML);
            // 240px = the pane row minimum (the RowDefinition MinHeight);
            // 140px = the rendered-preview zone minimum (R2-5).
            bottomScroll.MaxHeight = Math.Max(100, availableHeight - 190 - 240 - 140);
        }

        private UIElement BuildRow(ElementDiff entry)
        {
            ImportChunk chunk = entry.Chunk;
            string typeLabel = chunk != null && !string.IsNullOrEmpty(chunk.Type)
                ? chunk.Type
                : (chunk != null && !string.IsNullOrEmpty(chunk.Id) ? chunk.Id
                : (entry.Classification == ChunkClassification.USER_OWNED ? "user text" : "(region)"));

            Grid row = new Grid { Margin = new Thickness(0, 0, 0, 2) };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            // ui-improvement item 5: the recommended default action (Auto column).
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            Border badge = new Border
            {
                Background = BadgeBrush(entry.Classification),
                CornerRadius = new CornerRadius(3),
                Padding = new Thickness(5, 1, 5, 1),
                Margin = new Thickness(0, 0, 6, 0),
                VerticalAlignment = VerticalAlignment.Center,
                Child = new TextBlock
                {
                    Text = entry.Classification.ToString(),
                    Foreground = Brushes.White,
                    FontSize = 10,
                    FontWeight = FontWeights.Bold,
                },
            };
            Grid.SetColumn(badge, 0);
            row.Children.Add(badge);

            // ui-improvement item 1: one compact line — badge + caption + the source-change
            // indicator (the row used to be two loose lines: badge + caption + a meta line).
            // The type/block/flags and the change reason demote to the row's tooltip.
            TextBlock caption = new TextBlock
            {
                Text = DeriveCaption(chunk),
                FontSize = 12,
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis,
            };
            Grid.SetColumn(caption, 1);
            row.Children.Add(caption);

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

            if (!string.IsNullOrEmpty(entry.ChangeReason))
            {
                meta += "\nchange reason: " + entry.ChangeReason;
            }

            row.ToolTip = meta;

            // ui-improvement item 5: the recommended default action — the engine's
            // per-classification default (DefaultDecisionFor, the mirror of the differ's
            // DefaultDecision) as a small colored label, distinct from the classification
            // badge (left) and the source-change indicator (right).
            ChunkDecision def = DefaultDecisionFor(entry.Classification);
            string actionText;
            Brush actionBrush;
            if (def == ChunkDecision.AdoptNew)
            {
                actionText = entry.Classification == ChunkClassification.ADDED ? "+ add" : "→ NEW";
                actionBrush = new SolidColorBrush(Color.FromRgb(0x2E, 0x7D, 0x32));
            }
            else if (def == ChunkDecision.Delete)
            {
                // R2-6: unedited removed elements default to REMOVE.
                actionText = "- remove";
                actionBrush = new SolidColorBrush(Color.FromRgb(0xB0, 0x30, 0x30)); // red
            }
            else if (def == ChunkDecision.KeepCurrent)
            {
                bool conflict = entry.Classification == ChunkClassification.CONFLICT;
                actionText = conflict ? "keep ⚠ review" : "keep";
                actionBrush = new SolidColorBrush(conflict
                    ? Color.FromRgb(0x9A, 0x6A, 0x00) // amber — the one that needs attention
                    : Color.FromRgb(0x3D, 0x5A, 0x80)); // neutral gray-blue
            }
            else
            {
                actionText = "—";
                actionBrush = new SolidColorBrush(Color.FromRgb(0x80, 0x80, 0x80));
            }

            TextBlock action = new TextBlock
            {
                Text = actionText,
                FontSize = 11,
                FontWeight = FontWeights.SemiBold,
                Foreground = actionBrush,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(10, 0, 0, 0),
            };
            Grid.SetColumn(action, 2);
            row.Children.Add(action);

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
            Grid.SetColumn(indicator, 3);
            row.Children.Add(indicator);

            return row;
        }

        // ── Zone 3: detail pane (W5.3 3-pane diff + decisions, W5.4 assets + source HTML) ──

        private void BuildDetail(ElementDiff entry)
        {
            _currentEntry = entry;

            topPanel.Children.Clear();
            panesHost.Children.Clear();
            _paneGrid = null;
            _paneContextLabel = null; // its header row was just cleared with the host
            CloseAssetPreview(); // the old thumbnails are about to be discarded — so is their preview
            detailBottom.Children.Clear();

            // Rebind the live references (they belong to the pane we are about to build).
            _decisionLabel = null;
            _handMergePanel = null;
            _handMergeEditor = null;
            _hunkCheckboxes = new List<CheckBox>();
            _removeConflictCb = null;
            _suppressHunkEvents = true;

            if (entry == null)
            {
                AddDetailLine("No element selected — choose a row from the list.", bold: true);
                AddDetailNote("Select a row to review its three-way diff (BASE | CURRENT | NEW), the " +
                             "per-hunk decisions (conflicts), the asset changes and the rendered " +
                             "source-HTML preview (W5.3 / W5.4, plan §5.2 zone 3).", topPanel);
                RefreshPreview(null);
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

            // ui-improvement item 1: the meta rows share a 2-column grid so the top zone
            // stays compact (the old one-column stack ran the height budget past ~190px).
            var metaHost = new UniformGrid
            {
                Columns = 2,
                Margin = new Thickness(0, 0, 0, 4),
            };
            if (chunk != null)
            {
                AddDetailMeta(metaHost, "id", chunk.Id);
                AddDetailMeta(metaHost, "type", chunk.Type);
                AddDetailMeta(metaHost, "block", chunk.BlockType);
                AddDetailMeta(metaHost, "order", chunk.ElementOrder.ToString(CultureInfo.InvariantCulture));
                AddDetailMeta(metaHost, "inferred", chunk.Inferred ? "true" : "false");
                AddDetailMeta(metaHost, "marked", chunk.Marked ? "true" : "false");
                AddDetailMeta(metaHost, "malformed", chunk.Malformed ? "true" : "false");
                AddDetailMeta(metaHost, "generator", chunk.Generator);
                AddDetailMeta(metaHost, "fingerprint", chunk.Fingerprint);
                AddDetailMeta(metaHost, "lines", chunk.LineStart.ToString(CultureInfo.InvariantCulture)
                             + "–" + chunk.LineEnd.ToString(CultureInfo.InvariantCulture));
            }

            if (entry.ChangeReason != "")
            {
                AddDetailMeta(metaHost, "change reason", entry.ChangeReason);
            }

            if (metaHost.Children.Count > 0)
            {
                topPanel.Children.Add(metaHost);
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
            topPanel.Children.Add(_decisionLabel);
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
                    AddDetailNote(DisplayOnlyNoteFor(entry.Classification), detailBottom);
                    break;
            }

            BuildAssetPanel(entry);
            RefreshPreview(entry);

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
                var note = MakeDetailNote("No text to display for this element.");
                Grid.SetRow(note, 1); // the Star body row — it is the only content
                note.VerticalAlignment = VerticalAlignment.Center;
                panesHost.Children.Add(note);
                return;
            }

            // ui-improvement item 2b + R2-2 rework: every pane is rendered as the line diff
            // of its text against the selected reference (strong KDiff3-like palette: added
            // = strong green line, removed = strong red line, modified = strong amber line
            // with the changed characters tinted a darker accent — green when the pane is
            // newer than the reference, red when older), so the pane itself shows what
            // changed relative to BASE, CURRENT, or NEW.
            var headerRow = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Margin = new Thickness(0, 4, 0, 4),
            };

            // R2-4: the Element | Whole file view toggle (window-level, like the reference
            // selector — it persists across row selection). Whole file shows each side's
            // ENTIRE file with the chunk's span highlighted and cross-pane scroll sync.
            headerRow.Children.Add(new TextBlock
            {
                Text = "View:",
                FontSize = 11,
                FontWeight = FontWeights.SemiBold,
                VerticalAlignment = VerticalAlignment.Center,
            });
            headerRow.Children.Add(MakeViewCombo());

            // The controls below only apply to Element mode — they are wrapped so the view
            // toggle can collapse them (in WholeFile mode the reference and the pane context
            // have no effect on the rendered panes).
            var elementControls = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Visibility = _paneView == PaneView.Element ? Visibility.Visible : Visibility.Collapsed,
            };
            elementControls.Children.Add(new TextBlock
            {
                Text = "Reference:",
                FontSize = 11,
                FontWeight = FontWeights.SemiBold,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(14, 0, 0, 0),
            });
            elementControls.Children.Add(MakeReferenceCombo());
            // R2-4: progressive pane-context controls — how many lines the panes show around
            // each change run (stepped ±10; see PaneContextStep_Click). Distinct from the
            // item-2a hunk-context combo, which only affects the CONFLICT hunk cards.
            elementControls.Children.Add(new TextBlock
            {
                Text = "Pane context:",
                FontSize = 11,
                FontWeight = FontWeights.SemiBold,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(14, 0, 0, 0),
            });
            elementControls.Children.Add(MakeContextStepButton("-10", -10));
            var contextLabel = new TextBlock
            {
                Text = _paneContext.ToString(CultureInfo.InvariantCulture),
                FontSize = 11,
                MinWidth = 18,
                TextAlignment = TextAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(6, 0, 6, 0),
            };
            elementControls.Children.Add(contextLabel);
            elementControls.Children.Add(MakeContextStepButton("+10", +10));
            _paneContextLabel = contextLabel;
            _elementHeaderControls = elementControls;
            headerRow.Children.Add(elementControls);
            // R2-2 rework: the color legend is ALWAYS visible — the reference-keyed coloring
            // applies in BOTH Element and Whole file modes, so it lives in the always-visible
            // header row (not in the element-only controls, which the view toggle collapses).
            headerRow.Children.Add(new TextBlock
            {
                Text = "each pane = its lines vs the reference — added = green · removed = red · modified = amber, changed characters tinted green (pane newer) / red (pane older)",
                FontSize = 11,
                Foreground = new SolidColorBrush(Color.FromRgb(0x60, 0x60, 0x60)),
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(10, 0, 0, 0),
            });

            Grid.SetRow(headerRow, 0);
            panesHost.Children.Add(headerRow);
            RebuildPaneGrid(entry);

            if (entry.Classification == ChunkClassification.UNCHANGED)
            {
                var note = MakeDetailNote("NEW is identical to both panes.");
                Grid.SetRow(note, 2);
                panesHost.Children.Add(note);
            }
            else if (entry.Classification == ChunkClassification.USER_EDITED)
            {
                var note = MakeDetailNote("NEW equals BASE — the only difference is your edit (CURRENT).");
                Grid.SetRow(note, 2);
                panesHost.Children.Add(note);
            }
        }

        /// <summary>
        /// ui-improvement item 2b / R2-4: (re)builds the pane grid for <paramref name="entry"/>
        /// against the current <see cref="_referenceSide"/> (Element mode) or the current
        /// <see cref="_paneView"/> (WholeFile mode). On the first call the grid is inserted
        /// after the header row; on reference/view changes it is replaced in place so the
        /// notes below it keep their position.
        /// </summary>
        private void RebuildPaneGrid(ElementDiff entry)
        {
            FrameworkElement grid = _paneView == PaneView.WholeFile
                ? MakeWholeFilePanes(entry)
                : MakeElementPanes(entry);

            int idx = _paneGrid != null ? panesHost.Children.IndexOf(_paneGrid) : -1;
            if (idx >= 0)
            {
                panesHost.Children.RemoveAt(idx);
            }
            Grid.SetRow(grid, 1); // R2-4: the Star body row — bounded, so the panes scroll
            panesHost.Children.Insert(idx >= 0 ? idx : 1, grid);
            _paneGrid = grid;
        }

        /// <summary>
        /// Element mode (item 2b): one pane per side that has text for this element, each
        /// rendered as its line diff against the selected reference.
        /// </summary>
        private FrameworkElement MakeElementPanes(ElementDiff entry)
        {
            List<PaneSpec> panes = PanesFor(entry);
            var grid = new UniformGrid
            {
                Rows = 1,
                Columns = panes.Count,
                Margin = new Thickness(0, 0, 0, 8),
            };
            foreach (PaneSpec pane in panes)
            {
                grid.Children.Add(MakePaneBox(entry, pane));
            }
            _syncPanes.Clear(); // Element mode: no scroll sync (context-windowed panes)
            _syncMaps.Clear();
            return grid;
        }

        // ── R2-4: whole-file mode (view more source above/below the element) ─────────

        /// <summary>
        /// R2-4: whole-file mode — one pane per side that has a file, each showing that
        /// side's ENTIRE file (<c>Result.{Base,Current,New}Text</c>) with this element's span
        /// tinted amber, and cross-pane scroll sync — the panes track each other even when the
        /// sides' line counts differ (the pure <see cref="LineDiff.MapLines"/> correspondence
        /// maps deletions/insertions to their nearest counterpart).
        /// </summary>
        private FrameworkElement MakeWholeFilePanes(ElementDiff entry)
        {
            _syncPanes.Clear();
            _syncMaps.Clear();

            var result = _report != null ? _report.Result : null;
            var sides = new List<WholeSide>();
            if (result != null)
            {
                if (result.BaseText != null)
                {
                    sides.Add(WholeSide.Base);
                }
                if (result.CurrentText != null)
                {
                    sides.Add(WholeSide.Current);
                }
                if (result.NewText != null)
                {
                    sides.Add(WholeSide.New);
                }
            }

            if (sides.Count == 0)
            {
                return MakeDetailNote("No whole-file text to display for this run.");
            }

            var grid = new UniformGrid
            {
                Rows = 1,
                Columns = sides.Count,
                Margin = new Thickness(0, 0, 0, 8),
            };
            foreach (WholeSide side in sides)
            {
                grid.Children.Add(MakeWholeFilePane(entry, side));
            }

            // Precompute the ordered-pair line maps once (pure engine; never throws — it
            // degrades to a proportional map past the DP cap).
            int n = _syncPanes.Count;
            for (int i = 0; i < n; i++)
            {
                for (int j = 0; j < n; j++)
                {
                    if (i != j)
                    {
                        _syncMaps[i * 4 + j] = LineDiff.MapLines(_syncPanes[i].Text, _syncPanes[j].Text);
                    }
                }
            }
            return grid;
        }

        /// <summary>R2-4: the side's entire file text, or null when the run has none.</summary>
        private string WholeTextFor(WholeSide side)
        {
            var r = _report != null ? _report.Result : null;
            if (r == null)
            {
                return null;
            }
            switch (side)
            {
                case WholeSide.Current:
                    return r.CurrentText;
                case WholeSide.New:
                    return r.NewText;
                default:
                    return r.BaseText;
            }
        }

        /// <summary>
        /// R2-4: whether the chunk's stored <c>LineStart/LineEnd</c> hint belongs to
        /// <paramref name="side"/>. The hint is a line range in whatever file the chunk was
        /// parsed from, and <see cref="ElementDiff.Chunk"/> carries a different side per entry
        /// type: PAIRED/ADDED carry the NEW-side chunk (hint = NEW lines), REMOVED carries the
        /// BASE chunk (hint = BASE lines), USER_OWNED carries the unmarked CURRENT span (hint =
        /// CURRENT lines). Reusing a hint on another side's file would highlight the wrong range.
        /// </summary>
        private static bool StoredHintAppliesTo(ElementDiff entry, WholeSide side)
        {
            if (entry.Classification == ChunkClassification.USER_OWNED)
            {
                return side == WholeSide.Current;
            }
            if (entry.Classification == ChunkClassification.REMOVED)
            {
                return side == WholeSide.Base;
            }
            return side == WholeSide.New; // PAIRED / ADDED — the chunk is the NEW-side chunk
        }

        /// <summary>
        /// R2-4: one whole-file pane — the side's entire file rendered 1:1 (exactly one host
        /// child per line, so a line index is both a row and a file-line index for the sync
        /// maps), with this element's span tinted amber where it can be located. The span comes
        /// from <see cref="XenonMarkerParser.TryFindSpan"/> (the exact marker range) when the
        /// element's markers are present in THIS file; otherwise it falls back to the chunk's
        /// stored line hint — applied only on the side that hint was parsed from
        /// (<see cref="StoredHintAppliesTo"/>). A side where the element is absent (or the
        /// markers are malformed) shows no tint.
        /// </summary>
        private FrameworkElement MakeWholeFilePane(ElementDiff entry, WholeSide side)
        {
            string text = WholeTextFor(side) ?? "";

            int startLine = 0;
            int endLine = 0;
            bool hasSpan = false;
            if (entry.Chunk != null)
            {
                if (!string.IsNullOrEmpty(entry.Chunk.Id) &&
                    XenonMarkerParser.TryFindSpan(text, entry.Chunk.Id, out startLine, out endLine))
                {
                    hasSpan = true; // markers found in THIS file — exact span
                }
                else if (entry.Chunk.LineStart > 0 && entry.Chunk.LineEnd >= entry.Chunk.LineStart &&
                         StoredHintAppliesTo(entry, side))
                {
                    // Fallback: markers absent on THIS side (or malformed) — use the chunk's
                    // stored line hint, but ONLY on the side that hint was parsed from.
                    startLine = entry.Chunk.LineStart;
                    endLine = entry.Chunk.LineEnd;
                    hasSpan = true;
                }
            }

            string[] lines = SplitLines(text);

            // R2-2 rework: reference-keyed coloring in whole-file mode (the spec requires it
            // in BOTH modes) — classify this file's lines against the selected reference's
            // WHOLE FILE. includeReferenceOnly: false keeps the pane strictly 1:1 with its
            // own file (row index == file-line index — the scroll-sync math TopLineAt /
            // OffsetOfLine relies on it), so reference-only lines are skipped. Past the
            // engine's DP cap (or when the reference side has no whole file) the line diff
            // degrades, so show NO line coloring at all — a wall of amber on a 30k-line file
            // would hide, not show, where the changes are.
            string referenceText = WholeTextFor((WholeSide)_referenceSide);
            bool colorable = referenceText != null
                && (long)lines.Length * (long)SplitLines(referenceText).Length <= LineDiff.MaxDpCells;
            List<PaneLine> classes = colorable
                ? MergedAgainstReference(referenceText, text, (int)side, (int)_referenceSide, false)
                : null;
            bool classesOk = classes != null && classes.Count == lines.Length;
            bool paneNewer = (int)side > (int)_referenceSide;

            var host = new StackPanel();
            for (int i = 0; i < lines.Length; i++)
            {
                int oneBased = i + 1;
                bool inSpan = hasSpan && oneBased >= startLine && oneBased <= endLine;
                LineClass cls = classesOk ? classes[i].Cls : LineClass.Context;

                var textBlock = new TextBlock
                {
                    FontFamily = new System.Windows.Media.FontFamily("Consolas"),
                    FontSize = 11,
                    TextWrapping = TextWrapping.Wrap,
                };
                if (classesOk && cls == LineClass.Modified)
                {
                    // Amber line, only the changed characters tinted (direction-aware).
                    AppendCharHighlightedRuns(textBlock, classes[i].RefText ?? "", lines[i], paneNewer);
                }
                else
                {
                    textBlock.Text = lines[i];
                }

                host.Children.Add(new Border
                {
                    // R2-2: the diff class owns the line background; the element span keeps
                    // its left-edge accent and tints only context lines, so it never hides a
                    // diff class (in R2-4 it owned the background outright).
                    Background = inSpan && cls == LineClass.Context ? ChunkSpanBrush : LineClassBrush(cls),
                    BorderBrush = inSpan ? ChunkSpanEdgeBrush : null,
                    BorderThickness = inSpan ? new Thickness(2, 0, 0, 0) : new Thickness(0),
                    MinHeight = 15,
                    Padding = new Thickness(3, 0, 3, 0),
                    Child = textBlock,
                });
            }

            var sv = new ScrollViewer
            {
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                Padding = new Thickness(2),
                Content = host,
            };
            sv.ScrollChanged += WholePane_ScrollChanged;

            _syncPanes.Add(new SyncPane
            {
                Side = side,
                Viewer = sv,
                Host = host,
                Text = text,
            });

            string sideName = side == WholeSide.Base ? "BASE (snapshot)"
                           : side == WholeSide.Current ? "CURRENT (project)"
                           : "NEW (new run)";
            string title = sideName + " — whole file" + (hasSpan ? " (element span tinted)" : "");

            var grid = new Grid { Margin = new Thickness(2) };
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            var titleBlock = new TextBlock
            {
                Text = title,
                FontSize = 11,
                FontWeight = FontWeights.Bold,
                Margin = new Thickness(0, 0, 0, 2),
            };
            Grid.SetRow(titleBlock, 0);
            grid.Children.Add(titleBlock);
            var frame = new Border
            {
                BorderBrush = new SolidColorBrush(Color.FromRgb(0xD0, 0xD0, 0xD0)),
                BorderThickness = new Thickness(1),
                Background = Brushes.White,
                Child = sv,
            };
            Grid.SetRow(frame, 1);
            grid.Children.Add(frame);
            return grid;
        }

        // ── R2-4: cross-pane scroll sync (whole-file mode only) ─────────────────────

        /// <summary>
        /// R2-4: the index of the line at the top of a whole-file pane's viewport (walked
        /// over the host's one-child-per-line rows) — the anchor the correspondence map
        /// converts into the partner pane's target line.
        /// </summary>
        private static int TopLineAt(SyncPane pane)
        {
            double off = pane.Viewer.VerticalOffset;
            double acc = 0;
            int i = 0;
            foreach (UIElement child in pane.Host.Children)
            {
                double h = (child as FrameworkElement) != null ? ((FrameworkElement)child).ActualHeight : 0;
                if (acc + h > off)
                {
                    return i;
                }
                acc += h;
                i++;
            }
            return Math.Max(0, i - 1);
        }

        /// <summary>R2-4: the vertical offset that puts line <paramref name="line"/> at the top.</summary>
        private static double OffsetOfLine(SyncPane pane, int line)
        {
            double acc = 0;
            int i = 0;
            foreach (UIElement child in pane.Host.Children)
            {
                if (i == line)
                {
                    return acc;
                }
                acc += (child as FrameworkElement) != null ? ((FrameworkElement)child).ActualHeight : 0;
                i++;
            }
            return acc; // past the last line — WPF clamps to the maximum offset
        }

        /// <summary>
        /// R2-4: when one whole-file pane scrolls, scroll the other pane(s) so the partner
        /// line of the top visible line (per the <see cref="LineDiff.MapLines"/> map) reaches
        /// its top — keeping the panes aligned even when the sides' line counts differ.
        /// <see cref="_syncLock"/> stops the echo: setting a partner's offset fires ITS
        /// ScrollChanged, which without the guard would map right back and oscillate.
        /// </summary>
        private void WholePane_ScrollChanged(object sender, ScrollChangedEventArgs e)
        {
            if (_syncLock || _paneView != PaneView.WholeFile || _syncPanes.Count < 2)
            {
                return;
            }

            ScrollViewer srcViewer = sender as ScrollViewer;
            int i = srcViewer != null ? _syncPanes.FindIndex(p => p.Viewer == srcViewer) : -1;
            if (i < 0)
            {
                return;
            }

            int anchor = TopLineAt(_syncPanes[i]);

            _syncLock = true;
            try
            {
                for (int j = 0; j < _syncPanes.Count; j++)
                {
                    if (j == i)
                    {
                        continue;
                    }
                    if (_syncPanes[j].Viewer.ViewportHeight <= 0)
                    {
                        continue; // not measured yet — ScrollToVerticalOffset would throw
                    }
                    int target = _syncMaps[i * 4 + j][anchor];
                    _syncPanes[j].Viewer.ScrollToVerticalOffset(OffsetOfLine(_syncPanes[j], target));
                }
            }
            finally
            {
                _syncLock = false;
            }
        }

        private static List<PaneSpec> PanesFor(ElementDiff entry)
        {
            switch (entry.Classification)
            {
                case ChunkClassification.UNCHANGED:
                    return new List<PaneSpec>
                    {
                        new PaneSpec("BASE (snapshot)", entry.BaseText, WholeSide.Base),
                        new PaneSpec("CURRENT (project)", entry.CurrentText, WholeSide.Current),
                    };

                case ChunkClassification.USER_EDITED:
                    return new List<PaneSpec>
                    {
                        new PaneSpec("BASE (snapshot)", entry.BaseText, WholeSide.Base),
                        new PaneSpec("CURRENT (your edit)", entry.CurrentText, WholeSide.Current),
                    };

                case ChunkClassification.GENERATED_UPDATED:
                case ChunkClassification.CONFLICT:
                    return new List<PaneSpec>
                    {
                        new PaneSpec("BASE (snapshot)", entry.BaseText, WholeSide.Base),
                        new PaneSpec("CURRENT (project)", entry.CurrentText, WholeSide.Current),
                        new PaneSpec("NEW (new run)", entry.NewText, WholeSide.New),
                    };

                case ChunkClassification.ADDED:
                    return new List<PaneSpec> { new PaneSpec("NEW (added by the new run)", entry.NewText, WholeSide.New) };

                case ChunkClassification.REMOVED:
                    return new List<PaneSpec>
                    {
                        new PaneSpec("BASE (snapshot)", entry.BaseText, WholeSide.Base),
                        new PaneSpec("CURRENT (project)", entry.CurrentText, WholeSide.Current),
                    };

                case ChunkClassification.USER_OWNED:
                    return new List<PaneSpec> { new PaneSpec("CURRENT (user-owned)", entry.CurrentText, WholeSide.Current) };

                default:
                    return new List<PaneSpec>();
            }
        }

        private FrameworkElement MakePaneBox(ElementDiff entry, PaneSpec pane)
        {
            // ui-improvement item 1: the title is an Auto row and the text box fills the
            // rest (a Star row) — the panes grow with the window instead of the old
            // fixed 220px boxes.
            var grid = new Grid { Margin = new Thickness(2) };
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

            // ui-improvement item 2b: flag the pane whose text is the selected reference.
            string title = pane.Title
                           + (ReferenceTextFor(entry, _referenceSide) == pane.Text ? " (reference)" : "");
            var titleBlock = new TextBlock
            {
                Text = title,
                FontSize = 11,
                FontWeight = FontWeights.Bold,
                Margin = new Thickness(0, 0, 0, 2),
            };
            Grid.SetRow(titleBlock, 0);
            grid.Children.Add(titleBlock);

            // R2-2 rework: direction-aware classification — the pane's side ordinal vs the
            // selected reference's ordinal (a pane-only line is Added when the pane is newer
            // than the reference, Removed when older; a reference-only line the opposite).
            // Element mode keeps the reference-only ghost lines (includeReferenceOnly: true).
            var lines = MergedAgainstReference(ReferenceTextFor(entry, _referenceSide), pane.Text,
                (int)pane.Side, (int)_referenceSide, true);
            lines = WindowPaneLines(lines, _paneContext); // R2-4: window around the change runs
            var box = MakeLinePane(lines, (int)pane.Side > (int)_referenceSide);
            Grid.SetRow(box, 1);
            grid.Children.Add(box);
            return grid;
        }

        // ── ui-improvement item 2b: reference selector + colored line panes ─────────

        /// <summary>The side text a pane is diffed against, for the selected reference.</summary>
        private static string ReferenceTextFor(ElementDiff entry, ReferenceSide side)
        {
            switch (side)
            {
                case ReferenceSide.Current:
                    return entry.CurrentText ?? "";
                case ReferenceSide.New:
                    return entry.NewText ?? "";
                default:
                    return entry.BaseText ?? "";
            }
        }

        /// <summary>
        /// The BASE / CURRENT / NEW selector. The current selection is restored from
        /// <see cref="_referenceSide"/>; the handler is wired AFTER the selection so the
        /// restore cannot re-enter (the same pattern as the item-2a context combo).
        /// </summary>
        private ComboBox MakeReferenceCombo()
        {
            var combo = new ComboBox
            {
                FontSize = 11,
                MinWidth = 90,
                Margin = new Thickness(8, 0, 0, 0),
                VerticalAlignment = VerticalAlignment.Center,
            };

            foreach (string item in new[] { "BASE", "CURRENT", "NEW" })
            {
                combo.Items.Add(item);
            }

            combo.SelectedIndex = (int)_referenceSide;
            combo.SelectionChanged += ReferenceCombo_SelectionChanged;
            return combo;
        }

        private void ReferenceCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_currentEntry == null)
            {
                return;
            }

            ComboBox combo = sender as ComboBox;
            if (combo == null || combo.SelectedIndex < 0)
            {
                return;
            }

            var side = (ReferenceSide)combo.SelectedIndex;
            if (side == _referenceSide)
            {
                return; // the initial selection restore
            }

            _referenceSide = side;
            RebuildPaneGrid(_currentEntry);
        }

        /// <summary>
        /// R2-4: the Element | Whole file selector. The current selection is restored from
        /// <see cref="_paneView"/>; the handler is wired AFTER the selection so the restore
        /// cannot re-enter (the same pattern as the reference combo).
        /// </summary>
        private ComboBox MakeViewCombo()
        {
            var combo = new ComboBox
            {
                FontSize = 11,
                MinWidth = 84,
                Margin = new Thickness(8, 0, 0, 0),
                VerticalAlignment = VerticalAlignment.Center,
            };

            foreach (string item in new[] { "Element", "Whole file" })
            {
                combo.Items.Add(item);
            }

            combo.SelectedIndex = (int)_paneView;
            combo.SelectionChanged += ViewCombo_SelectionChanged;
            return combo;
        }

        private void ViewCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_currentEntry == null)
            {
                return;
            }

            ComboBox combo = sender as ComboBox;
            if (combo == null || combo.SelectedIndex < 0)
            {
                return;
            }

            var view = (PaneView)combo.SelectedIndex;
            if (view == _paneView)
            {
                return; // the initial selection restore
            }

            _paneView = view;
            if (_elementHeaderControls != null)
            {
                // The reference selector and pane context only affect Element mode.
                _elementHeaderControls.Visibility = view == PaneView.Element ? Visibility.Visible : Visibility.Collapsed;
            }
            RebuildPaneGrid(_currentEntry);
        }

        /// <summary>Classification of one rendered line (the item-2b colors).</summary>
        private enum LineClass
        {
            Context,
            Added,
            Deleted,
            Modified,
            Omitted, // R2-4: a collapsed "N lines hidden" marker, not a real line
        }

        /// <summary>
        /// One line of a rendered pane: the text to show + its classification. For Modified
        /// lines, <see cref="RefText"/> carries the paired reference line (R2-2) so the
        /// renderer can compute the character-level diff and tint only the changed region.
        /// </summary>
        private class PaneLine
        {
            public string Text;
            public LineClass Cls;
            public string RefText; // R2-2: the paired reference line (Modified lines only)
        }

        // R2-2 rework: strong KDiff3-like palette (replacing the pale #E6FFCC / #FFC8C8) —
        // Added = strong green, Deleted = strong red, Modified = strong amber, with the
        // changed characters inside a Modified line tinted a darker accent (green when the
        // pane is newer than the reference, red when older).
        private static readonly Brush LineAddedBrush = new SolidColorBrush(Color.FromRgb(0x66, 0xE2, 0x66));
        private static readonly Brush LineDeletedBrush = new SolidColorBrush(Color.FromRgb(0xF2, 0x6B, 0x6B));
        private static readonly Brush LineModifiedBrush = new SolidColorBrush(Color.FromRgb(0xFF, 0xD2, 0x4D));
        private static readonly Brush AddedCharBrush = new SolidColorBrush(Color.FromRgb(0x1E, 0x9E, 0x1E));
        private static readonly Brush DeletedCharBrush = new SolidColorBrush(Color.FromRgb(0xC2, 0x2B, 0x2B));
        private static readonly Brush LineOmittedBrush = new SolidColorBrush(Color.FromRgb(0xF4, 0xF4, 0xF4));
        private static readonly Brush OmittedMarkerBrush = new SolidColorBrush(Color.FromRgb(0x90, 0x90, 0x90));

        // R2-4: the whole-file panes tint the SELECTED ELEMENT's span (its marker range in
        // that file) amber — deliberately distinct from the add-green / delete-red diff tints
        // so it reads as "this is where the element is", not "this line changed".
        private static readonly Brush ChunkSpanBrush = new SolidColorBrush(Color.FromRgb(0xFF, 0xF1, 0xB8));
        private static readonly Brush ChunkSpanEdgeBrush = new SolidColorBrush(Color.FromRgb(0xE0, 0xB8, 0x4F));

        /// <summary>
        /// ui-improvement item 2b + R2-2 rework: renders <paramref name="pane"/> as the line
        /// diff against <paramref name="reference"/>. Context lines are the pane's own lines
        /// (plain). Within each change run the i-th reference line pairs with the i-th pane
        /// line → Modified (showing the pane text; the paired reference line travels along as
        /// <see cref="PaneLine.RefText"/> so only the changed characters get tinted); unpaired
        /// lines are classified DIRECTION-AWARE (R2-2, ordinal rule — BASE = 0, CURRENT = 1,
        /// NEW = 2): a pane-only line is Added when the pane is newer than the reference
        /// (<paramref name="paneOrdinal"/> &gt; <paramref name="referenceOrdinal"/>) and Removed
        /// when older; a reference-only line is the opposite. This fixes the pre-rework case
        /// where a pane older than the reference still showed its extra lines green (as if
        /// added). When <paramref name="includeReferenceOnly"/> is false the reference-only
        /// lines are skipped entirely — the whole-file panes use that to stay strictly 1:1
        /// with their own file (row index == file-line index, which the scroll sync relies on).
        /// <see cref="LineDiff"/> is a pure engine utility, so running it here keeps the engine
        /// free of any UI concern. Context 0 makes every hunk a maximal change run (no context
        /// padding), so all lines outside runs are context and pairing stays local per run.
        /// </summary>
        private static List<PaneLine> MergedAgainstReference(string reference, string pane,
            int paneOrdinal, int referenceOrdinal, bool includeReferenceOnly)
        {
            string[] r = SplitLines(reference);
            string[] p = SplitLines(pane);
            var hunks = LineDiff.Diff(reference, pane, 0);

            LineClass paneOnlyCls = paneOrdinal > referenceOrdinal ? LineClass.Added : LineClass.Deleted;
            LineClass refOnlyCls = referenceOrdinal > paneOrdinal ? LineClass.Added : LineClass.Deleted;

            var lines = new List<PaneLine>();
            int ri = 0, pi = 0;
            foreach (Hunk h in hunks)
            {
                int rStart = h.CurrentStartLine > 0 ? h.CurrentStartLine - 1 : -1;
                int pStart = h.NewStartLine > 0 ? h.NewStartLine - 1 : -1;

                // Context before this run: the lines both sides shared since the last run.
                // (A run present on one side only still advances both cursors by its
                // context, since context lines exist on both sides.)
                int ctx = 0;
                if (rStart >= 0 && pStart >= 0)
                {
                    ctx = Math.Min(rStart - ri, pStart - pi);
                }
                else if (rStart >= 0)
                {
                    ctx = rStart - ri;
                }
                else if (pStart >= 0)
                {
                    ctx = pStart - pi;
                }
                if (ctx < 0)
                {
                    ctx = 0;
                }

                for (int i = 0; i < ctx; i++)
                {
                    lines.Add(new PaneLine { Text = SafeLine(p, pi + i), Cls = LineClass.Context });
                }

                ri += ctx;
                pi += ctx;

                int paired = Math.Min(h.CurrentLineCount, h.NewLineCount);
                for (int i = 0; i < paired; i++)
                {
                    // R2-2: carry the paired reference line for the character-level diff.
                    lines.Add(new PaneLine
                    {
                        Text = SafeLine(p, pi + i),
                        Cls = LineClass.Modified,
                        RefText = SafeLine(r, ri + i),
                    });
                }
                // R2-2: direction-aware — the pane-only lines are Added when the pane is
                // newer than the reference, Removed when older.
                for (int i = paired; i < h.NewLineCount; i++)
                {
                    lines.Add(new PaneLine { Text = SafeLine(p, pi + i), Cls = paneOnlyCls });
                }
                // Reference-only lines are the opposite; in 1:1 mode (whole-file panes) they
                // are skipped so the pane keeps exactly its own lines.
                if (includeReferenceOnly)
                {
                    for (int i = paired; i < h.CurrentLineCount; i++)
                    {
                        lines.Add(new PaneLine { Text = SafeLine(r, ri + i), Cls = refOnlyCls });
                    }
                }

                ri += h.CurrentLineCount;
                pi += h.NewLineCount;
            }

            int tail = Math.Min(r.Length - ri, p.Length - pi);
            for (int i = 0; i < tail; i++)
            {
                lines.Add(new PaneLine { Text = SafeLine(p, pi + i), Cls = LineClass.Context });
            }

            // Defensive: a consistent diff never leaves leftovers after the last hunk, but
            // show any rather than dropping them (classified like the in-run unpaired lines).
            for (int i = pi + tail; i < p.Length; i++)
            {
                lines.Add(new PaneLine { Text = p[i], Cls = paneOnlyCls });
            }
            if (includeReferenceOnly)
            {
                for (int i = ri + tail; i < r.Length; i++)
                {
                    lines.Add(new PaneLine { Text = r[i], Cls = refOnlyCls });
                }
            }

            return lines;
        }

        /// <summary>
        /// Mirrors <c>LineDiff.SplitLines</c> (CRLF/LF/CR each one terminator; null/empty text →
        /// one empty line), so the UI's line indices line up with the engine's hunk positions.
        /// </summary>
        private static string[] SplitLines(string text)
        {
            return (text ?? "").Split(new[] { "\r\n", "\n", "\r" }, StringSplitOptions.None);
        }

        private static string SafeLine(string[] lines, int idx)
        {
            return idx >= 0 && idx < lines.Length ? lines[idx] : "";
        }

        /// <summary>
        /// The line-rendered pane body: one full-width row per line (Consolas 11, wrapping),
        /// inside the same 1px white border as the read-only panes. R2-2 rework: Added /
        /// Deleted lines keep their STRONG whole-line tint (green / red); a Modified line
        /// gets the strong amber background with its changed characters tinted a darker
        /// accent — green when <paramref name="paneNewer"/> (the pane's changed characters
        /// are what was added vs the reference), red when the pane is older (via the pure
        /// <see cref="CharDiff"/> engine over the paired reference line).
        /// </summary>
        private static FrameworkElement MakeLinePane(IReadOnlyList<PaneLine> lines, bool paneNewer)
        {
            var host = new StackPanel();
            foreach (PaneLine line in lines)
            {
                var textBlock = new TextBlock
                {
                    FontFamily = new System.Windows.Media.FontFamily("Consolas"),
                    FontSize = 11,
                    TextWrapping = TextWrapping.Wrap,
                };
                if (line.Cls == LineClass.Modified)
                {
                    // R2-2: amber line, only the changed character regions tinted (direction-aware).
                    AppendCharHighlightedRuns(textBlock, line.RefText ?? "", line.Text ?? "", paneNewer);
                }
                else
                {
                    textBlock.Text = line.Text;
                    if (line.Cls == LineClass.Omitted)
                    {
                        // R2-4: the "N lines hidden" marker reads as a hint, not a line.
                        textBlock.FontStyle = FontStyles.Italic;
                        textBlock.Foreground = OmittedMarkerBrush;
                    }
                }

                host.Children.Add(new Border
                {
                    Background = LineClassBrush(line.Cls),
                    MinHeight = 15, // empty lines still take a line's height
                    Padding = new Thickness(3, 0, 3, 0),
                    Child = textBlock,
                });
            }

            if (host.Children.Count == 0)
            {
                host.Children.Add(new TextBlock
                {
                    Text = "(empty)",
                    FontStyle = FontStyles.Italic,
                    Foreground = new SolidColorBrush(Color.FromRgb(0x80, 0x80, 0x80)),
                    Margin = new Thickness(4, 2, 0, 0),
                });
            }

            var sv = new ScrollViewer
            {
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                Padding = new Thickness(2),
                Content = host,
            };

            return new Border
            {
                BorderBrush = new SolidColorBrush(Color.FromRgb(0xD0, 0xD0, 0xD0)),
                BorderThickness = new Thickness(1),
                Background = Brushes.White,
                Child = sv,
            };
        }

        /// <summary>
        /// R2-2 rework: appends <paramref name="newText"/> (the pane line) to the TextBlock
        /// as Runs — unchanged characters plain, each changed region of the pane line (the
        /// NEW side of the pure engine <see cref="CharDiff"/> paired diff against the paired
        /// reference line <paramref name="oldText"/>) tinted a darker accent: green
        /// (<see cref="AddedCharBrush"/>) when <paramref name="paneNewer"/> — the pane's
        /// changed characters are what was ADDED vs the reference — and red
        /// (<see cref="DeletedCharBrush"/>) when the pane is older — they are what was
        /// REMOVED going to the newer reference. A region covering the whole line reads
        /// exactly like an Added / Deleted line, which is the right signal (the line was
        /// fully rewritten).
        /// </summary>
        private static void AppendCharHighlightedRuns(TextBlock target, string oldText, string newText, bool paneNewer)
        {
            if (newText.Length == 0)
            {
                return;
            }

            List<CharDiff.CharRange> ranges = CharDiff.ChangedRegionsPaired(oldText, newText).newRanges;
            Brush accent = paneNewer ? AddedCharBrush : DeletedCharBrush;
            int pos = 0;
            foreach (CharDiff.CharRange r in ranges)
            {
                if (r.Start > pos)
                {
                    target.Inlines.Add(new Run(newText.Substring(pos, r.Start - pos)));
                }

                target.Inlines.Add(new Run(newText.Substring(r.Start, r.Length))
                {
                    Background = accent,
                });
                pos = r.Start + r.Length;
            }

            if (pos < newText.Length)
            {
                target.Inlines.Add(new Run(newText.Substring(pos)));
            }
        }

        private static Brush LineClassBrush(LineClass cls)
        {
            switch (cls)
            {
                case LineClass.Added:
                    return LineAddedBrush;
                case LineClass.Deleted:
                    return LineDeletedBrush;
                case LineClass.Omitted:
                    return LineOmittedBrush;
                case LineClass.Modified:
                    return LineModifiedBrush; // R2-2: strong amber (KDiff3-like)
                default:
                    return Brushes.Transparent;
            }
        }

        // ── R2-4: progressive pane context (window around the change runs) ──────

        /// <summary>
        /// R2-4: windows a rendered pane around its change runs — every Added/Deleted/Modified
        /// line is kept, plus <paramref name="context"/> Context lines either side; each omitted
        /// stretch collapses to one "N lines hidden" marker. A pane with no change lines at all
        /// is shown in full (there is nothing to focus the window on). Pure function of the
        /// rendered lines — no engine involvement.
        /// </summary>
        private static List<PaneLine> WindowPaneLines(IReadOnlyList<PaneLine> lines, int context)
        {
            if (lines == null || lines.Count == 0)
            {
                return new List<PaneLine>();
            }

            if (context < 0)
            {
                context = 0;
            }

            bool[] keep = new bool[lines.Count];
            bool anyChange = false;
            for (int i = 0; i < lines.Count; i++)
            {
                if (lines[i].Cls == LineClass.Context)
                {
                    continue;
                }

                anyChange = true;
                int lo = i > context ? i - context : 0;
                int hi = i + context < lines.Count - 1 ? i + context : lines.Count - 1;
                for (int j = lo; j <= hi; j++)
                {
                    keep[j] = true;
                }
            }

            if (!anyChange)
            {
                return new List<PaneLine>(lines); // no changes: show the whole pane
            }

            var result = new List<PaneLine>(lines.Count);
            int cursor = 0;
            while (cursor < lines.Count)
            {
                if (keep[cursor])
                {
                    result.Add(lines[cursor]);
                    cursor++;
                    continue;
                }

                int end = cursor;
                while (end < lines.Count && !keep[end])
                {
                    end++;
                }
                int hidden = end - cursor;
                result.Add(new PaneLine
                {
                    Text = "… " + hidden + (hidden == 1 ? " line" : " lines") + " hidden — click +10 to reveal",
                    Cls = LineClass.Omitted,
                });
                cursor = end;
            }
            return result;
        }

        /// <summary>R2-4: one of the "-10" / "+10" pane-context buttons (Tag = the step).</summary>
        private Button MakeContextStepButton(string text, int step)
        {
            var btn = new Button
            {
                Content = text,
                FontSize = 11,
                Padding = new Thickness(6, 1, 6, 1),
                Margin = new Thickness(4, 0, 0, 0),
                VerticalAlignment = VerticalAlignment.Center,
                Tag = step.ToString(CultureInfo.InvariantCulture),
            };
            btn.Click += PaneContextStep_Click;
            return btn;
        }

        /// <summary>
        /// R2-4: steps the pane context by ±10 (floor 0) and re-renders the pane grid in
        /// place. The header row (and its label) persists across the rebuild, and no decision
        /// state is touched — deliberately NOT the item-2a hunk-context combo, which re-diffs
        /// the CONFLICT element and resets its decisions.
        /// </summary>
        private void PaneContextStep_Click(object sender, RoutedEventArgs e)
        {
            var btn = sender as Button;
            if (btn == null || _currentEntry == null)
            {
                return;
            }

            int step;
            if (!int.TryParse(btn.Tag as string, NumberStyles.Integer, CultureInfo.InvariantCulture, out step))
            {
                return;
            }

            int next = _paneContext + step;
            if (next < 0)
            {
                next = 0;
            }
            if (next == _paneContext)
            {
                return;
            }

            _paneContext = next;
            if (_paneContextLabel != null)
            {
                _paneContextLabel.Text = next.ToString(CultureInfo.InvariantCulture);
            }
            RebuildPaneGrid(_currentEntry);
        }

        private static TextBox MakeReadOnlyPane(string text, double height)
        {
            var box = new TextBox
            {
                Text = text ?? "",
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

            if (height > 0)
            {
                // Fixed height (the hunk cards and source-preview boxes, inside the
                // scrollable bottom zone).
                box.Height = height;
            }
            else
            {
                // Stretch: the parent (the Star pane row) supplies the height —
                // ui-improvement item 1.
                box.VerticalAlignment = VerticalAlignment.Stretch;
            }

            return box;
        }

        // ── W5.3: CONFLICT — per-hunk decisions + global controls ─────────────

        private void BuildConflictControls(ElementDiff entry, ElementUiState s)
        {
            // ui-improvement item 2a: the displayed hunks honor the selected context window
            // (default 3 = the engine's own hunks; see MakeContextCombo).
            List<Hunk> hunks = ActiveHunks(entry, s);
            ComboBox contextCombo = MakeContextCombo();

            if (hunks.Count > 0)
            {
                AddDetailSection(
                    "Per-hunk decisions",
                    "Tick \"adopt NEW\" on each hunk you want to take from the new run. " +
                    "All on → Adopt NEW · all off → Keep Current · mixed → Hand-merge (pre-filled below). " +
                    "Context = the lines shown around each change; changing it re-diffs this element " +
                    "and resets its decisions (higher context merges closer changes into fewer hunks).",
                    contextCombo);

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
                    "No hunk data for this element — choose a whole-body decision below.",
                    contextCombo);
            }

            var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 8, 0, 0) };
            row.Children.Add(MakeDecisionButton("Adopt all (NEW)", delegate { SetMode(entry, s, DecisionMode.AdoptNew); }));
            row.Children.Add(MakeDecisionButton("Keep all (current)", delegate { SetMode(entry, s, DecisionMode.KeepCurrent); }));
            row.Children.Add(MakeDecisionButton("Hand-merge…", delegate { SetMode(entry, s, DecisionMode.HandMerged); }));
            // R2-6: REMOVE is a strategy for CONFLICT too (a user-edited element the new
            // service dropped — the acceptance is keep / remove / hand-merge). Picking any
            // content mode above unchecks it (SetMode clears the flag).
            _removeConflictCb = new CheckBox
            {
                Content = "Remove from project",
                IsChecked = s.RemoveFromProject,
                FontSize = 11,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(10, 0, 0, 0),
                ToolTip = "Delete this element from the project — it will not be in the merged output.",
            };
            _removeConflictCb.Checked += delegate { s.RemoveFromProject = true; UpdateDecisionLabel(entry, s); };
            _removeConflictCb.Unchecked += delegate { s.RemoveFromProject = false; UpdateDecisionLabel(entry, s); };
            row.Children.Add(_removeConflictCb);
            detailBottom.Children.Add(row);

            _handMergePanel = BuildHandMergePanel(entry, s);
            detailBottom.Children.Add(_handMergePanel);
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
            detailBottom.Children.Add(card);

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

        // ── ui-improvement item 2a: context-window combo ─────────────────────

        /// <summary>
        /// Builds the "context lines" combo (3 / 10 / 50 / All) for the CONFLICT sections.
        /// The current selection is restored from <see cref="_contextLines"/>; the handler is
        /// wired AFTER the selection so the restore cannot re-enter (and
        /// <see cref="_suppressContextEvent"/> guards the rebuild path anyway).
        /// </summary>
        private ComboBox MakeContextCombo()
        {
            var combo = new ComboBox
            {
                FontSize = 11,
                MinWidth = 80,
                Margin = new Thickness(8, 0, 0, 0),
                VerticalAlignment = VerticalAlignment.Center,
            };

            foreach (string item in new[] { "3", "10", "50", "All" })
            {
                combo.Items.Add(item);
            }

            combo.SelectedItem = _contextLines == AllContextLines
                ? "All"
                : _contextLines.ToString(CultureInfo.InvariantCulture);

            combo.SelectionChanged += ContextCombo_SelectionChanged;
            return combo;
        }

        /// <summary>
        /// Re-diffs the current CONFLICT element with the picked context window and resets its
        /// decisions (documented choice, R19): the context window changes the hunk boundaries —
        /// close changes merge at higher context — so the stored <c>HunkAdopt</c> positions no
        /// longer map onto the displayed hunks. The state goes back to Auto (the decision label
        /// and the checkboxes visibly re-render), and the hand-merge prefill is re-derived from
        /// the *displayed* hunks the next time it is requested.
        /// </summary>
        private void ContextCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_suppressContextEvent || _currentEntry == null)
            {
                return;
            }

            ComboBox combo = sender as ComboBox;
            if (combo == null || combo.SelectedItem == null)
            {
                return;
            }

            string label = combo.SelectedItem.ToString();
            int ctx;
            if (string.Equals(label, "All", StringComparison.Ordinal))
            {
                ctx = AllContextLines;
            }
            else if (!int.TryParse(label, NumberStyles.None, CultureInfo.InvariantCulture, out ctx))
            {
                return;
            }

            if (ctx == _contextLines)
            {
                return;
            }

            _contextLines = ctx;

            ElementDiff entry = _currentEntry;
            ElementUiState s = StateFor(entry);

            List<Hunk> hunks = ctx == LineDiff.DefaultContext
                ? EffectiveHunks(entry)
                : LineDiff.Diff(entry.CurrentText ?? "", entry.NewText ?? "", ctx);

            // Reset: Auto + fresh (all-off) hunk state, sized to the NEW hunk list.
            s.Hunks = ctx == LineDiff.DefaultContext ? null : hunks;
            s.Mode = DecisionMode.Auto;
            s.HandEdit = null;
            s.HunkAdopt = new bool[hunks.Count];

            _suppressContextEvent = true;
            BuildDetail(entry);
            _suppressContextEvent = false;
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
            detailBottom.Children.Add(row);

            _handMergePanel = BuildHandMergePanel(entry, s);
            detailBottom.Children.Add(_handMergePanel);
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
            detailBottom.Children.Add(cb);
        }

        private void BuildRemovedControl(ElementDiff entry, ElementUiState s)
        {
            AddDetailSection(
                "Decision",
                "This element was removed from the source and you did not edit it — it is " +
                "removed from the project by default (R2-6). Uncheck to keep it in the project as-is.");

            var cb = new CheckBox
            {
                Content = "Remove from project",
                IsChecked = s.RemoveFromProject,
                Margin = new Thickness(0, 4, 0, 4),
                FontSize = 12,
            };
            cb.Checked += delegate { s.RemoveFromProject = true; UpdateDecisionLabel(entry, s); };
            cb.Unchecked += delegate { s.RemoveFromProject = false; UpdateDecisionLabel(entry, s); };
            detailBottom.Children.Add(cb);
        }

        // ── W5.3: shared decision plumbing ────────────────────────────────────

        private void SetMode(ElementDiff entry, ElementUiState s, DecisionMode mode, bool prefillHandEdit = false)
        {
            s.Mode = mode;

            // R2-6: picking a content strategy cancels "Remove from project" — the user is
            // deciding how to keep the element. (Unchecking fires the handler, which
            // clears the flag and refreshes the decision label.)
            if (s.RemoveFromProject && _removeConflictCb != null)
            {
                _removeConflictCb.IsChecked = false;
            }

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
            else if (cls == ChunkClassification.CONFLICT && s.RemoveFromProject)
            {
                // R2-6: the "Remove from project" checkbox wins over the content mode.
                text = "Decision: REMOVE from project — the element will not be in the merged output";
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

        /// <summary>
        /// Adds a titled section header to the bottom detail zone. <paramref name="trailing"/>
        /// (optional, ui-improvement item 2a) sits on the title row, right-aligned — the
        /// context combo lives there for the CONFLICT sections.
        /// </summary>
        private void AddDetailSection(string title, string note, FrameworkElement trailing = null)
        {
            if (trailing == null)
            {
                detailBottom.Children.Add(new TextBlock
                {
                    Text = title,
                    FontSize = 12,
                    FontWeight = FontWeights.Bold,
                    Margin = new Thickness(0, 10, 0, 2),
                });
            }
            else
            {
                var row = new Grid
                {
                    Margin = new Thickness(0, 10, 0, 2),
                };
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                Grid.SetColumn(trailing, 1);
                row.Children.Add(trailing);
                row.Children.Add(new TextBlock
                {
                    Text = title,
                    FontSize = 12,
                    FontWeight = FontWeights.Bold,
                    VerticalAlignment = VerticalAlignment.Center,
                });
                detailBottom.Children.Add(row);
            }
            if (note != null && note != "")
            {
                detailBottom.Children.Add(new TextBlock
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
            topPanel.Children.Add(new Border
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
                detailBottom.Children.Add(MakeAssetRow(row));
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
                var img = new Image { Source = src, Stretch = Stretch.Uniform };

                // R2-3: hover = magnifier cursor, click = the shared preview window —
                // handlers on the 28×28 Border so the whole cell is live (the "?"
                // placeholder below gets neither). Tag = the asset name (toggle key).
                thumb.Tag = info.Name;
                thumb.MouseEnter += Thumb_MouseEnter;
                thumb.MouseLeave += Thumb_MouseLeave;
                thumb.MouseLeftButtonUp += Thumb_Click;
                thumb.Child = img;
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

        // ── R2-3: magnifier cursor + click-to-preview for the asset thumbnails ───────
        // (Replaces ui-improvement item 3's flaky 300ms hover popup.) Hovering a real
        // thumbnail shows the magnifying-glass cursor (Cursors\magnifier.cur, the
        // click-to-preview affordance); leaving restores the default arrow. Clicking
        // opens ONE shared non-modal window (Owner = this, default 700x560, freely
        // resizable) with the image filling it; clicking the same thumbnail again, Esc,
        // X, or switching element dismisses it. The ? placeholder gets no cursor
        // change and no click action.
        // The window is a real (non-modal) window, so it can never sit over the list
        // to eat scroll-wheel events, and the diff window stays fully usable.

        /// <summary>
        /// R2-3: the magnifying-glass cursor (the "click to preview" affordance). Loaded
        /// once from the pack resource <c>Cursors\magnifier.cur</c>; falls back to the
        /// standard hand cursor if the asset is ever missing (the plan's documented
        /// substitute).
        /// </summary>
        private static Cursor MagnifierCursor
        {
            get
            {
                if (_magnifierCursor == null)
                {
                    try
                    {
                        // The Cursor constructor fully loads the bytes into a native
                        // HCURSOR, so the resource stream can be left to the GC.
                        StreamResourceInfo info = Application.GetResourceStream(
                            new Uri("pack://application:,,,/Cursors/magnifier.cur"));
                        _magnifierCursor = (info != null) ? new Cursor(info.Stream) : Cursors.Hand;
                    }
                    catch
                    {
                        _magnifierCursor = Cursors.Hand;
                    }
                }

                return _magnifierCursor;
            }
        }

        private static Cursor _magnifierCursor;

        private void Thumb_MouseEnter(object sender, MouseEventArgs e)
        {
            FrameworkElement fe = sender as FrameworkElement;
            if (fe != null)
            {
                fe.Cursor = MagnifierCursor;
            }
        }

        private void Thumb_MouseLeave(object sender, MouseEventArgs e)
        {
            FrameworkElement fe = sender as FrameworkElement;
            if (fe != null)
            {
                fe.Cursor = null; // restore the default arrow
            }
        }

        private void Thumb_Click(object sender, MouseButtonEventArgs e)
        {
            Border thumb = sender as Border;
            Image img = (thumb != null) ? (thumb.Child as Image) : null;
            ImageSource src = (img != null) ? img.Source : null;
            string name = (thumb != null) ? (thumb.Tag as string) : null;
            if (src == null || name == null)
            {
                return;
            }

            // Toggle: the same thumbnail clicked again closes the preview (plan R2-3:
            // dismissed by clicking again). Any other thumbnail refreshes the window.
            if (_assetPreview != null
                && string.Equals(_assetPreviewName, name, StringComparison.OrdinalIgnoreCase)
                && _assetPreviewSource == src)
            {
                CloseAssetPreview();
                return;
            }

            ShowAssetPreview(src, name);
        }

        /// <summary>
        /// R2-3: shows the asset in the shared non-modal preview window (created once,
        /// then refreshed in place). Caption = the asset name; the image fills the rest
        /// (Stretch = Uniform) up to the window size.
        /// </summary>
        private void ShowAssetPreview(ImageSource source, string name)
        {
            if (_assetPreview == null)
            {
                _assetPreview = new Window
                {
                    Owner = this, // non-modal; the diff window stays usable
                    ShowInTaskbar = false,
                    WindowStartupLocation = WindowStartupLocation.CenterOwner,
                    ResizeMode = ResizeMode.CanResize,
                    MinWidth = 320,
                    MinHeight = 240,
                    Width = 700,
                    Height = 560,
                    Background = new SolidColorBrush(Color.FromRgb(0xF0, 0xF0, 0xF0)),
                };
                _assetPreview.PreviewKeyDown += AssetPreview_KeyDown;
                _assetPreview.Closed += delegate
                {
                    _assetPreview = null;
                    _assetPreviewName = null;
                    _assetPreviewSource = null;
                };
            }

            _assetPreview.Title = "Asset preview - " + name;

            var panel = new DockPanel();
            var caption = new TextBlock
            {
                Text = name,
                FontSize = 13,
                FontWeight = FontWeights.SemiBold,
                Margin = new Thickness(10, 8, 10, 4),
            };
            DockPanel.SetDock(caption, Dock.Top);
            panel.Children.Add(caption);
            panel.Children.Add(new Image
            {
                Source = source,
                Stretch = Stretch.Uniform,
                Margin = new Thickness(10),
            });
            _assetPreview.Content = panel;

            _assetPreviewName = name;
            _assetPreviewSource = source;

            if (!_assetPreview.IsLoaded)
            {
                _assetPreview.Show();
            }
            else
            {
                _assetPreview.Activate();
            }
        }

        private void AssetPreview_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Escape)
            {
                CloseAssetPreview();
                e.Handled = true;
            }
        }

        private void CloseAssetPreview()
        {
            if (_assetPreview != null)
            {
                _assetPreview.Close(); // the Closed handler clears the fields
            }

            _assetPreview = null;
            _assetPreviewName = null;
            _assetPreviewSource = null;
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

        // ── W5.4: source-HTML preview (R2-5: the rendered view is the MAIN display) ─────

        /// <summary>
        /// R2-5: the rendered source-HTML preview (NEW | BASE side-by-side) — the main display
        /// of the selected element's source HTML, visible as soon as a row is selected. One
        /// persistent WebView2 in previewHost (created lazily; the first
        /// <see cref="Microsoft.Web.WebView2.Wpf.WebView2.EnsureCoreWebView2Async"/> is awaited
        /// before the first navigation, and <c>_previewGen</c> guards a slow init against a
        /// later selection); each selection rebuilds the same page as "Open in browser…" and
        /// navigates a temp file:// page (the wizard's pattern — file:// stylesheet
        /// subresources), or the string when the temp write fails. WebView2 runtime missing →
        /// a read-only raw view in the host instead.
        /// </summary>
        private async void RefreshPreview(ElementDiff entry)
        {
            int gen = ++_previewGen;

            ImportChunk chunk = entry == null ? null : entry.Chunk;
            string newHtml = chunk == null ? "" : FullNewHtml(chunk);
            string newPreview = chunk == null ? "" : (chunk.SourceHtmlPreview ?? "");
            string basePreview = chunk == null ? "" : LookupBasePreview(chunk);

            // Back the zone's two buttons for this selection (the raw-debug window prefers the
            // full markup when it serializes; the browser window keeps the stored previews).
            _previewHtmlNew = newHtml;
            _previewStoredNew = newPreview;
            _previewBaseRaw = basePreview;

            bool hasAny = newHtml != "" || newPreview != "" || basePreview != "";

            txtPreviewTitle.Text = "Source HTML — rendered (NEW | BASE)";
            btnPreviewRaw.IsEnabled = hasAny;
            btnPreviewBrowser.IsEnabled = hasAny;

            if (!hasAny)
            {
                _pendingPreview = null;
                txtPreviewStatus.Text = "No source HTML stored for this element.";
                ShowPreviewPlaceholder(
                    "No source HTML stored for this element — the parser did not capture markup " +
                    "for it (or this element is not HTML).");
                return;
            }

            txtPreviewStatus.Text = "";

            if (!_previewBroken)
            {
                if (_previewView == null)
                {
                    try
                    {
                        _previewView = new WebView2();
                    }
                    catch
                    {
                        _previewView = null;
                    }
                }
            }

            if (_previewView == null)
            {
                ShowPreviewFallback(newHtml, newPreview, basePreview);
                return;
            }

            // R2-5: attach BEFORE init. The working "Open in browser…" window (ShowHtmlInBrowser)
            // does attach → Show → EnsureCoreWebView2Async → navigate; a WebView2 controller
            // created before its control is in a live visual tree renders blank, so the in-app
            // pane came up empty even when the content was present.
            bool inHost = false;
            foreach (UIElement child in previewHost.Children)
            {
                if (child == _previewView)
                {
                    inHost = true;
                    break;
                }
            }

            if (!inHost)
            {
                previewHost.Children.Clear();
                previewHost.Children.Add(_previewView);
            }

            _previewView.Visibility = Visibility.Visible;

            // The first RefreshPreview runs during the constructor (RefreshList → BuildDetail) —
            // before this window's Show(). Defer init + navigation until the window is actually
            // visible (mirrors the browser window's ordering); Window_IsVisibleChanged flushes
            // the pending request once we are.
            if (!IsVisible)
            {
                _pendingPreview = new PendingPreview(gen, newHtml, newPreview, basePreview);
                return;
            }

            await ShowPreviewInWebView(gen, newHtml, newPreview, basePreview);
        }

        /// <summary>
        /// R2-5: the deferred first render — the <see cref="RefreshPreview"/> request that ran
        /// before this window was visible (the constructor's RefreshList → BuildDetail). One
        /// outstanding request at a time; a newer selection replaces it and the gen guard drops
        /// stale flushes.
        /// </summary>
        private struct PendingPreview
        {
            public PendingPreview(int gen, string newHtml, string newPreview, string basePreview)
            {
                Gen = gen;
                NewHtml = newHtml;
                NewPreview = newPreview;
                BasePreview = basePreview;
            }

            public int Gen;
            public string NewHtml;
            public string NewPreview;
            public string BasePreview;
        }

        private void Window_IsVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
        {
            if (!(bool)e.NewValue || _pendingPreview == null)
            {
                return;
            }

            PendingPreview p = _pendingPreview.Value;
            _pendingPreview = null;
            if (p.Gen != _previewGen)
            {
                return; // a newer selection superseded the request while we were not visible
            }

            FlushPendingPreview(p);
        }

        /// <summary>R2-5: ensure + navigate on the now-visible window (the deferred first render).</summary>
        private async void FlushPendingPreview(PendingPreview p)
        {
            await ShowPreviewInWebView(p.Gen, p.NewHtml, p.NewPreview, p.BasePreview);
        }

        /// <summary>
        /// R2-5: EnsureCoreWebView2Async + navigate — the shared tail of <see cref="RefreshPreview"/>
        /// and the deferred flush, in the working browser window's ordering (ShowHtmlInBrowser:
        /// init after the window is live, then navigate).
        /// </summary>
        private async Task ShowPreviewInWebView(int gen, string newHtml, string newPreview, string basePreview)
        {
            if (_previewView == null)
            {
                return;
            }

            if (!_previewBroken && _previewView.CoreWebView2 == null)
            {
                try
                {
                    await _previewView.EnsureCoreWebView2Async();
                }
                catch
                {
                    // Runtime missing — the host keeps a read-only raw view instead.
                    _previewBroken = true;
                    _previewView = null;
                }
            }

            if (gen != _previewGen)
            {
                return;
            }

            if (_previewView == null)
            {
                ShowPreviewFallback(newHtml, newPreview, basePreview);
                return;
            }

            string page = BuildPreviewPage(newHtml, newPreview, basePreview, PreviewCssFiles());

            string tmpFile = null;
            try
            {
                if (_previewTempPage == null)
                {
                    _previewTempPage = Path.Combine(
                        Path.GetTempPath(),
                        "lsbreimportdiff-main-" + Guid.NewGuid().ToString("N") + ".html");
                }

                File.WriteAllText(_previewTempPage, page);
                tmpFile = _previewTempPage;
            }
            catch
            {
                // Temp write failed — the string navigation below is the fallback.
            }

            if (tmpFile != null)
            {
                _previewView.Source = new Uri(tmpFile);
            }
            else
            {
                _previewView.NavigateToString(page);
            }
        }

        /// <summary>
        /// R2-5: the host placeholder for elements with no stored source HTML (the zone stays
        /// visible so the layout is stable; the buttons disable instead).
        /// </summary>
        private void ShowPreviewPlaceholder(string text)
        {
            if (_previewView != null)
            {
                _previewView.Visibility = Visibility.Collapsed;
            }

            previewHost.Children.Clear();
            previewHost.Children.Add(new TextBlock
            {
                Text = text,
                FontSize = 12,
                Foreground = new SolidColorBrush(Color.FromRgb(0x77, 0x77, 0x77)),
                Margin = new Thickness(8),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            });
        }

        /// <summary>
        /// R2-5: WebView2 unavailable (no runtime, or init failed) — the host keeps a
        /// read-only raw-markup view instead (the same fallback the "Open in browser…" window
        /// uses). The raw-debug window keeps working (plain WPF).
        /// </summary>
        private void ShowPreviewFallback(string newHtml, string newPreview, string basePreview)
        {
            previewHost.Children.Clear();

            string text = "WebView2 is unavailable on this machine — raw HTML below.\n\n"
                           + (newHtml == "" ? newPreview : newHtml);
            if (basePreview != "")
            {
                text += "\n\n— BASE (snapshot) —\n\n" + basePreview;
            }

            previewHost.Children.Add(new TextBox
            {
                Text = text,
                IsReadOnly = true,
                AcceptsReturn = true,
                FontFamily = new System.Windows.Media.FontFamily("Consolas"),
                FontSize = 11,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
                BorderThickness = new Thickness(0),
                Background = Brushes.White,
            });
        }

        /// <summary>
        /// R2-5: "View raw (debug)…" — the raw markup of the current selection (the old
        /// bottom-zone raw panes, now a non-modal debug window; plain WPF, so it works even
        /// when the WebView2 runtime is missing).
        /// </summary>
        private void PreviewRaw_Click(object sender, RoutedEventArgs e)
        {
            string newRaw = _previewHtmlNew != "" ? _previewHtmlNew : (_previewStoredNew ?? "");
            string baseRaw = _previewBaseRaw ?? "";
            if (newRaw == "" && baseRaw == "")
            {
                return;
            }

            var w = new Window
            {
                Title = "Source HTML — raw markup (debug)",
                Width = 900,
                Height = 560,
                Owner = this,
                ShowInTaskbar = false,
            };

            var grid = new Grid { Margin = new Thickness(12) };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            var left = new StackPanel();
            left.Children.Add(new TextBlock
            {
                Text = "NEW (this run) — full element markup",
                FontSize = 10,
                FontWeight = FontWeights.Bold,
                Margin = new Thickness(0, 0, 0, 2),
            });
            left.Children.Add(MakeReadOnlyPane(newRaw == "" ? "(no markup stored by the parser)" : newRaw, 420));
            Grid.SetColumn(left, 0);
            grid.Children.Add(left);

            var right = new StackPanel { Margin = new Thickness(6, 0, 0, 0) };
            right.Children.Add(new TextBlock
            {
                Text = "BASE (snapshot) — stored preview",
                FontSize = 10,
                FontWeight = FontWeights.Bold,
                Margin = new Thickness(0, 0, 0, 2),
            });
            right.Children.Add(MakeReadOnlyPane(baseRaw == "" ? "(no preview stored by the parser)" : baseRaw, 420));
            Grid.SetColumn(right, 1);
            grid.Children.Add(right);

            w.Content = grid;
            w.Show();
        }

        /// <summary>
        /// R2-5: "Open in browser…" — the standalone rendered window (ui-improvement item 4),
        /// unchanged from the old bottom-zone button; it renders the same page as the main
        /// display (side-by-side now).
        /// </summary>
        private void PreviewBrowser_Click(object sender, RoutedEventArgs e)
        {
            ShowHtmlInBrowser(_previewHtmlNew ?? "", _previewStoredNew ?? "", _previewBaseRaw ?? "");
        }

        /// <summary>
        /// R2-5: the sidecar CSS copies, cached for the window's lifetime — the preview page
        /// is rebuilt per selection but the stylesheet subresources are the same files, so
        /// copy them once (cleanup happens in <see cref="Preview_Closing"/>).
        /// </summary>
        private List<string> PreviewCssFiles()
        {
            if (_previewCssFiles == null)
            {
                _previewCssFiles = CollectCssFiles();
            }

            return _previewCssFiles;
        }

        /// <summary>R2-5: delete the preview's temp page and CSS copies (best effort).</summary>
        private void Preview_Closing(object sender, System.ComponentModel.CancelEventArgs e)
        {
            try
            {
                if (_previewTempPage != null && File.Exists(_previewTempPage))
                {
                    File.Delete(_previewTempPage);
                }
            }
            catch
            {
                // Best effort.
            }

            if (_previewCssFiles != null)
            {
                foreach (string css in _previewCssFiles)
                {
                    try
                    {
                        if (File.Exists(css))
                        {
                            File.Delete(css);
                        }
                    }
                    catch
                    {
                        // Best effort.
                    }
                }
            }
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

            // R2-5: chunk.Fingerprint (the full fingerprint) has no production writer — the marker
            // carries only the 16-hex src (chunk.SourceFingerprint), and the snapshot stores the
            // full fingerprint. Join on the same src prefix — the generator's join key
            // (ElementFingerprinter.ShortSrc) — so a chunk whose marker id no longer matches the
            // snapshot still finds its stored preview.
            if (match == null && chunk.SourceFingerprint != null && chunk.SourceFingerprint.Length > 0)
            {
                foreach (SnapshotElement se in _snapshot.Elements)
                {
                    if (se == null || se.Fingerprint == null)
                    {
                        continue;
                    }

                    if (se.Fingerprint.Length >= chunk.SourceFingerprint.Length &&
                        string.Equals(
                            se.Fingerprint.Substring(0, chunk.SourceFingerprint.Length),
                            chunk.SourceFingerprint,
                            StringComparison.Ordinal))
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

        /// <summary>
        /// Item 4 (R2-5: side-by-side now): the rendered source-HTML page — the full NEW-side
        /// element HTML and the BASE-side stored preview in two columns, each styled with the
        /// service's sidecar CSS (copied next to the temp page, the wizard's pattern) and with
        /// a raw-markup debug section under <c>&lt;details&gt;</c>. Shared by the main display
        /// (<see cref="RefreshPreview"/>) and the standalone "Open in browser…" window.
        /// </summary>
        private static string BuildPreviewPage(
            string newHtml,
            string newRaw,
            string baseRaw,
            List<string> cssFiles)
        {
            // R2-5: side-by-side NEW | BASE (the main display). The element markup is inlined
            // live — the Import Debugger's precedent (untrusted local HTML in a WebView2 page
            // is an accepted trade-off); the raw-markup debug sections stay escaped under
            // <details> per column.
            var sb = new StringBuilder();
            sb.AppendLine("<!DOCTYPE html>");
            sb.AppendLine("<html><head><meta charset=\"utf-8\">");
            sb.AppendLine("<title>Source HTML — rendered (NEW | BASE)</title>");
            sb.AppendLine("<style>");
            sb.AppendLine("body { font-family: system-ui, sans-serif; margin: 12px; }");
            sb.AppendLine("h2 { font-size: 14px; margin: 0 0 6px 0; }");
            sb.AppendLine(".cols { display: flex; gap: 12px; align-items: flex-start; }");
            sb.AppendLine(".col { flex: 1 1 0; min-width: 0; }");
            sb.AppendLine(".shell { border: 1px solid #bbb; border-radius: 4px; padding: 10px;");
            sb.AppendLine("        max-height: 420px; overflow: auto; background: #fff; }");
            sb.AppendLine("pre { white-space: pre-wrap; word-break: break-word; background: #f6f6f6;");
            sb.AppendLine("     border: 1px solid #ddd; border-radius: 4px; padding: 10px;");
            sb.AppendLine("     font-family: Consolas, monospace; font-size: 12px; }");
            sb.AppendLine("details { margin: 8px 0 16px 0; }");
            sb.AppendLine("summary { cursor: pointer; font-size: 12px; color: #555; }");
            sb.AppendLine(".none { color: #888; }");
            sb.AppendLine("</style>");
            foreach (string css in cssFiles)
            {
                sb.AppendLine("<link rel=\"stylesheet\" href=\""
                    + new Uri(Path.GetFullPath(css)).AbsoluteUri + "\">");
            }
            sb.AppendLine("</head><body>");

            sb.AppendLine("<div class=\"cols\">");

            sb.AppendLine("<div class=\"col\">");
            sb.AppendLine("<h2>NEW (this run) — rendered</h2>");
            if (newHtml == "")
            {
                sb.AppendLine("<p class=\"none\">(no HTML available for this element)</p>");
            }
            else
            {
                sb.AppendLine("<div class=\"shell\">" + newHtml + "</div>");
            }

            if (newRaw != "" && newRaw != newHtml)
            {
                sb.AppendLine("<details><summary>NEW — raw markup (truncated preview as stored)</summary>");
                sb.AppendLine("<pre>" + System.Net.WebUtility.HtmlEncode(newRaw) + "</pre></details>");
            }
            sb.AppendLine("</div>");

            sb.AppendLine("<div class=\"col\">");
            sb.AppendLine("<h2>BASE (snapshot) — rendered</h2>");
            if (baseRaw == "")
            {
                sb.AppendLine("<p class=\"none\">(no preview stored by the parser)</p>");
            }
            else
            {
                sb.AppendLine("<div class=\"shell\">" + baseRaw + "</div>");
            }
            sb.AppendLine("</div>");

            sb.AppendLine("</div>");
            sb.AppendLine("</body></html>");
            return sb.ToString();
        }

        /// <summary>
        /// Item 4: the standalone "Open in browser…" window — the same rendered page as the
        /// main display, in its own WebView2 window (R2-5 kept the window; it now renders
        /// side-by-side like the main display). Navigates a real temp file:// page (a bare
        /// NavigateToString can't load file:// stylesheet subresources reliably); falls back
        /// to NavigateToString if the temp write fails, and to a read-only TextBox if the
        /// WebView2 runtime is missing.
        /// </summary>
        private void ShowHtmlInBrowser(string newHtml, string newRaw, string baseRaw)
        {
            List<string> cssFiles = CollectCssFiles();
            string page = BuildPreviewPage(newHtml, newRaw, baseRaw, cssFiles);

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

            // Item 4: the stylesheet <link>s are file:// subresources of the page — from a real
            // temp page file they resolve (the wizard's approach); a bare NavigateToString can't
            // load them reliably. A failed write just degrades to the string navigation.
            string tmpFile = null;
            try
            {
                tmpFile = Path.Combine(
                    Path.GetTempPath(),
                    "lsbreimportdiff-" + Guid.NewGuid().ToString("N") + ".html");
                File.WriteAllText(tmpFile, page);
            }
            catch
            {
                tmpFile = null;
            }

            List<string> tempFiles = new List<string>();
            if (tmpFile != null)
            {
                tempFiles.Add(tmpFile);
            }
            tempFiles.AddRange(cssFiles);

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

                    // Best effort — the page is closed, so nothing is reading the copies any more.
                    foreach (string f in tempFiles)
                    {
                        try
                        {
                            File.Delete(f);
                        }
                        catch
                        {
                            // Still locked — the OS temp cleanup takes it eventually.
                        }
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
                        if (tmpFile != null)
                        {
                            view.Source = new Uri(tmpFile);
                        }
                        else
                        {
                            view.NavigateToString(page);
                        }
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

        /// <summary>
        /// Item 4: the full NEW-side HTML for the rendered preview — the live element's
        /// <c>OuterHtml</c> when it serializes (the complete element, not the parser's truncated
        /// preview); falls back to the stored preview when it can't.
        /// </summary>
        private static string FullNewHtml(ImportChunk chunk)
        {
            try
            {
                if (chunk.Source != null)
                {
                    string html = chunk.Source.OuterHtml;
                    if (!string.IsNullOrEmpty(html))
                    {
                        return html;
                    }
                }
            }
            catch
            {
                // Serialization can throw on exotic trees — the stored preview is the fallback.
            }

            return chunk.SourceHtmlPreview ?? "";
        }

        /// <summary>
        /// Item 4: collect the Chrome-save sidecar stylesheets (<c>&lt;service&gt;_files/*.css</c>)
        /// for the source file and copy each to a unique temp path — the wizard's pattern
        /// (<c>LSBImportWizardUI.LoadAndBuild</c>): the temp copies sit next to the temp preview
        /// page, so the file:// stylesheet links resolve. Any failure is swallowed: an unstyled
        /// preview is a valid acceptance outcome.
        /// </summary>
        private List<string> CollectCssFiles()
        {
            List<string> cssFiles = new List<string>();

            if (_sourceHtmlPath == null)
            {
                return cssFiles;
            }

            try
            {
                string dir = Path.Combine(
                    Path.GetDirectoryName(_sourceHtmlPath) ?? "",
                    Path.GetFileNameWithoutExtension(_sourceHtmlPath) + "_files");

                if (Directory.Exists(dir))
                {
                    foreach (string file in Directory.GetFiles(dir, "*.css", SearchOption.TopDirectoryOnly))
                    {
                        string tmp = Path.Combine(
                            Path.GetTempPath(),
                            "lsbreimportdiff-" + Guid.NewGuid().ToString("N") + ".css");
                        File.Copy(file, tmp, true);
                        cssFiles.Add(tmp);
                    }
                }
            }
            catch
            {
                // Unreadable folder / locked file — the preview just renders unstyled.
            }

            return cssFiles;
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
            // R2-6: REMOVE is the default only for unedited dropped elements (REMOVED);
            // a user-edited dropped element is a CONFLICT and keeps its KeepCurrent default.
            s.RemoveFromProject = entry.Classification == ChunkClassification.REMOVED;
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

        /// <summary>
        /// The hunks the detail pane currently shows (ui-improvement item 2a): the
        /// context re-diff stored in <see cref="ElementUiState.Hunks"/> when the user picked
        /// a non-default window, otherwise the engine's default-context hunks
        /// (<see cref="EffectiveHunks"/>).
        /// </summary>
        private static List<Hunk> ActiveHunks(ElementDiff entry, ElementUiState s)
        {
            return s != null && s.Hunks != null ? s.Hunks : EffectiveHunks(entry);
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
            // ui-improvement item 2a: the prefill must follow the hunks that are *displayed*
            // (a context re-diff changes hunk boundaries, so the stored HunkAdopt positions
            // only map onto ActiveHunks).
            List<Hunk> hunks = ActiveHunks(entry, s);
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
                    return ChunkDecision.KeepCurrent;

                case ChunkClassification.REMOVED:
                    return ChunkDecision.Delete; // R2-6: unedited removed elements default to REMOVE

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
                        // R2-6: default is REMOVE (Delete); unchecking "Remove from project"
                        // keeps the element as-is.
                        entry.Decision = s == null || s.RemoveFromProject
                            ? ChunkDecision.Delete
                            : ChunkDecision.KeepCurrent;
                        entry.HandMergedText = "";
                        break;

                    case ChunkClassification.CONFLICT:
                    case ChunkClassification.GENERATED_UPDATED:
                        // R2-6: "Remove from project" is a strategy for CONFLICT (a
                        // user-edited element the new service dropped) — it wins over the
                        // content mode and deletes the entry (the engine omits Delete).
                        if (entry.Classification == ChunkClassification.CONFLICT
                            && s != null && s.RemoveFromProject)
                        {
                            entry.Decision = ChunkDecision.Delete;
                            entry.HandMergedText = "";
                            break;
                        }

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
            topPanel.Children.Add(new TextBlock
            {
                Text = text,
                FontSize = bold ? 14 : 12,
                FontWeight = bold ? FontWeights.Bold : FontWeights.Normal,
                Margin = new Thickness(0, 0, 0, bold ? 8 : 2),
                TextWrapping = TextWrapping.Wrap,
            });
        }

        private static void AddDetailMeta(Panel host, string label, string value)
        {
            if (string.IsNullOrEmpty(value))
            {
                return;
            }

            var grid = new Grid { Margin = new Thickness(0, 0, 8, 2) };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(96) });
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

            host.Children.Add(grid);
        }

        private static void AddDetailNote(string text, Panel target)
        {
            target.Children.Add(MakeDetailNote(text));
        }

        /// <summary>
        /// The note border itself (R2-4: exposed so the caller can also position it — e.g.
        /// set a <see cref="Grid.RowProperty"/> on the pane zone, which is now a Grid).
        /// </summary>
        private static Border MakeDetailNote(string text)
        {
            return new Border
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
            };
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
