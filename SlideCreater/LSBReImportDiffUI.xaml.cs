using LutheRun.ReImport;

using Microsoft.Web.WebView2.Wpf;

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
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
    /// BASE | CURRENT | NEW diff — each pane is its side's file windowed around the
    /// element's span (R3-1), the span tinted amber, cross-pane scroll sync, ±10
    /// progressive context around the span (R2-4), only the changed characters of a
    /// modified line highlighted (R2-2), tunable diff colors (R3-5) — + the per-hunk /
    /// global adopt-keep-hand-merge decisions
    /// (W5.3), the rendered source-HTML preview — the MAIN display of the element's source
    /// HTML (WebView2, BASE | NEW side-by-side, R2-5/R3-2), with the raw markup demoted to a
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

        private readonly List<ElementDiff> _allEntries = new List<ElementDiff>();
        private List<ElementDiff> _visibleEntries = new List<ElementDiff>();

        // Proposal A (S1/S5): the active group filter (null = show all groups), the collapsed
        // sidebar groups (UNCHANGED starts collapsed), and the status-bar chips to highlight
        // when a filter is active.
        private ChunkClassification? _activeGroupFilter;
        private readonly HashSet<ChunkClassification> _collapsedGroups =
            new HashSet<ChunkClassification> { ChunkClassification.UNCHANGED };
        private readonly Dictionary<ChunkClassification, Border> _groupChips =
            new Dictionary<ChunkClassification, Border>();

        // The last selectable list row — group headers/hint rows are actions, not selections,
        // so a selection landing on one is bounced back here (ElementList_SelectionChanged).
        private int _lastValidSelection = -1;

        // Proposal A (Preview tab): "NEW only" mode — false = the default side-by-side
        // BASE | NEW layout the moment an element is selected.
        private bool _previewNewOnly;

        // S1 enhancement (R43): the sidebar sort mode — false = grouped by classification
        // (the Proposal A default, sticky headers + collapse); true = source order (the
        // report's natural order: new (THEIRS) document order, then REMOVED, then
        // USER_OWNED — i.e. the order the elements appear in the source file).
        private bool _sortSourceOrder;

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
        // across row selection. W5.3: it changes COLORING ONLY — never the hunk list
        // (spec §3.4) — but a user-driven split was made under one reference snapshot, so a
        // reference change invalidates the manual split state.
        private ReferenceSide _referenceSide = ReferenceSide.Base;

        // The live pane grid inside panesHost (item 2b) — replaced in place when the
        // reference changes so the classification notes below it keep their position.
        private FrameworkElement _paneGrid;

        // W5.3: the toolbar toggles for the three-way viewer — intra-line changed-character
        // marks on/off, and the modified hue (purple default / blue). Both re-render the
        // whole panes zone so the legend swatch and button labels stay in sync.
        private bool _charMarks = true;
        private bool _modifiedHueBlue = false;

        // W5.3: the live hunk-card strip inside diffExtrasHost (null when the current
        // classification has no per-hunk cards) — rebuilt in place on every viewer re-render,
        // since a card's hdiff lines are reference-dependent. _hunkCheckboxes mirrors it.
        private StackPanel _hunkCardsHost;

        // R3-5: the open "Colors…" picker window (null when closed) — one at a time; the
        // button re-activates a live picker and builds a fresh one (pre-populated with the
        // current palette) after it has been closed.
        private Window _colorPicker;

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

        /// <summary>
        /// The user's per-element UI state (W5.3). <see cref="HandEdit"/> is <c>null</c> until
        /// the user first produces a hand-merge (the prefill is stored there the moment the
        /// editor is filled — so an empty string is a deliberate, legal merge);
        /// <see cref="HunkAdopt"/> mirrors the hunk-card checkboxes (index = position in the
        /// effective 3-way hunk list); <see cref="Hunks"/> is the derived 2-way hunk list for
        /// that same list (load-bearing for <c>ComposeHandMerged</c>). The W5.3 split/decision
        /// fields: <see cref="ManualHunks"/> is the user-driven sub-hunk list (null = defaults),
        /// stamped with the (reference, context) snapshot it was created under — a reference or
        /// context change re-derives the default hunks; <see cref="HunkDecisions"/> maps each
        /// (sub-)hunk's row span to its adopt/keep decision and survives re-grouping (decisions
        /// are keyed by span, not position); <see cref="OpenStretches"/> holds the expanded "+N"
        /// collapse keys and survives split reset/invalidation.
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

            // W5.3: user-driven hunk splits (spec §3.4) — null list = the default grouping.
            public List<ThreeWayHunk> ManualHunks;
            public ReferenceSide? ManualRef;   // the snapshot key: reference side …
            public int? ManualCtx;             // … and context window the splits were made under

            // W5.3: per-(sub-)hunk decisions, keyed "{FirstRow}-{LastRow}" → adopt NEW?
            // (null until the first decision — undecided cards show the classification default).
            public Dictionary<string, bool> HunkDecisions;

            // W5.3: expanded "+N" collapse keys ("above", "gap{i}", "tail", "below") — survives
            // split reset/invalidation so the view reopens where it was.
            public HashSet<string> OpenStretches = new HashSet<string>();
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

            RefreshList();
        }

        // ── Zone 1: S5 status bar (Proposal A) ───────────────────────────────

        /// <summary>Sidebar group order (S1): conflicts first, unchanged last.</summary>
        static readonly ChunkClassification[] GroupOrder =
        {
            ChunkClassification.CONFLICT,
            ChunkClassification.GENERATED_UPDATED,
            ChunkClassification.USER_EDITED,
            ChunkClassification.ADDED,
            ChunkClassification.REMOVED,
            ChunkClassification.USER_OWNED,
            ChunkClassification.UNCHANGED,
        };

        static string GroupLabel(ChunkClassification cls)
        {
            switch (cls)
            {
                case ChunkClassification.CONFLICT:
                    return "Conflicts";
                case ChunkClassification.GENERATED_UPDATED:
                    return "Updated";
                case ChunkClassification.USER_EDITED:
                    return "Edited";
                case ChunkClassification.ADDED:
                    return "Added";
                case ChunkClassification.REMOVED:
                    return "Removed";
                case ChunkClassification.USER_OWNED:
                    return "User-owned";
                default:
                    return "Unchanged";
            }
        }

        static string GroupSingular(ChunkClassification cls)
        {
            switch (cls)
            {
                case ChunkClassification.CONFLICT:
                    return "Conflict";
                case ChunkClassification.GENERATED_UPDATED:
                    return "Updated";
                case ChunkClassification.USER_EDITED:
                    return "Edited";
                default:
                    return GroupLabel(cls);
            }
        }

        int CountFor(ChunkClassification cls)
        {
            switch (cls)
            {
                case ChunkClassification.CONFLICT:
                    return _report.ConflictCount;
                case ChunkClassification.GENERATED_UPDATED:
                    return _report.GeneratedUpdatedCount;
                case ChunkClassification.USER_EDITED:
                    return _report.UserEditedCount;
                case ChunkClassification.ADDED:
                    return _report.AddedCount;
                case ChunkClassification.REMOVED:
                    return _report.RemovedCount;
                case ChunkClassification.USER_OWNED:
                    return _report.UserOwnedCount;
                default:
                    return _report.UnchangedCount;
            }
        }

        private void BuildSummaryBar()
        {
            int n = _report.UnchangedCount + _report.GeneratedUpdatedCount + _report.UserEditedCount
                   + _report.ConflictCount + _report.AddedCount + _report.RemovedCount
                   + _report.UserOwnedCount;

            txtSummary.Text = n + " elements";

            // S5: one clickable count chip per populated group (in group order) — a chip
            // click toggles the sidebar filter for that group.
            foreach (ChunkClassification cls in GroupOrder)
            {
                int count = CountFor(cls);
                if (count > 0)
                {
                    chipHost.Children.Add(MakeGroupChip(cls, count));
                }
            }

            // S5: ONE muted line combining the source-HTML status and the options delta.
            string optionsPart;
            if (_report.OptionsChangedCount == 0)
            {
                optionsPart = "options: no changes";
            }
            else
            {
                optionsPart = "options: " + _report.OptionsChangedCount + " changed";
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

                        txtOptionsExpanded.Inlines.Add(new System.Windows.Documents.Run("    " + line));
                        txtOptionsExpanded.Inlines.Add(new System.Windows.Documents.LineBreak());
                    }
                }
            }

            string state = _report.SourceHtmlChanged ? "changed since the import" : "identical to the import";
            string merged = "Source HTML " + state;
            if (Sha16(_report.SnapshotSourceHtmlSha256) != "" && Sha16(_report.NewSourceHtmlSha256) != "")
            {
                merged += " (sha " + Sha16(_report.SnapshotSourceHtmlSha256) + "… → " + Sha16(_report.NewSourceHtmlSha256) + "…)";
            }
            merged += " · " + optionsPart;
            txtMerged.Text = merged;

            // Clicking the merged line toggles the expanded option list (only when it exists).
            if (_report.OptionsChangedCount > 0)
            {
                txtMerged.MouseLeftButtonUp += TxtMerged_Click;
            }

            // R2-5: the rendered preview writes a temp page (and cached CSS copies) next to
            // the user's temp folder — clean them up when the window closes.
            Closing += Preview_Closing;
        }

        /// <summary>
        /// S5: one clickable count chip per populated group — "n {label}" in a rounded pill.
        /// A click toggles the sidebar filter for that group (the active chip fills with the
        /// group color); the sidebar's "Showing: X — ✕ all" hint row clears it from the list.
        /// </summary>
        private Border MakeGroupChip(ChunkClassification cls, int count)
        {
            Border chip = new Border
            {
                Background = new SolidColorBrush(Color.FromRgb(0xF2, 0xF2, 0xF2)),
                BorderBrush = BadgeBrush(cls),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(10),
                Padding = new Thickness(8, 2, 8, 2),
                Margin = new Thickness(0, 0, 6, 0),
                Cursor = System.Windows.Input.Cursors.Hand,
                ToolTip = "Show only " + GroupLabel(cls).ToLowerInvariant() + " (click again to clear)",
                Child = new TextBlock
                {
                    Text = count + " " + GroupLabel(cls).ToLowerInvariant(),
                    FontSize = 11,
                    Foreground = new SolidColorBrush(Color.FromRgb(0x40, 0x40, 0x40)),
                },
            };

            chip.MouseLeftButtonUp += delegate
            {
                SetGroupFilter(_activeGroupFilter == cls ? null : cls);
            };

            _groupChips.Add(cls, chip);
            return chip;
        }

        /// <summary>
        /// S1/S5: set (or clear) the active sidebar group filter and refresh the chip
        /// highlights + the list.
        /// </summary>
        private void SetGroupFilter(ChunkClassification? cls)
        {
            _activeGroupFilter = cls;

            foreach (System.Collections.Generic.KeyValuePair<ChunkClassification, Border> kv in _groupChips)
            {
                bool active = cls.HasValue && cls == kv.Key;
                kv.Value.Background = active
                    ? BadgeBrush(kv.Key)
                    : new SolidColorBrush(Color.FromRgb(0xF2, 0xF2, 0xF2));
                TextBlock t = kv.Value.Child as TextBlock;
                if (t != null)
                {
                    t.Foreground = active ? Brushes.White : new SolidColorBrush(Color.FromRgb(0x40, 0x40, 0x40));
                }
            }

            RefreshList();
        }

        /// <summary>
        /// S1 enhancement (R43): switch the sidebar's sort mode — false = grouped by
        /// classification (the Proposal A default: sticky headers + collapse); true =
        /// source order (the report's natural order: new document order, then Removed,
        /// then User-owned). Toggling re-renders the list only — the active group filter
        /// and the per-element decisions are untouched.
        /// </summary>
        private void SetSortMode(bool sourceOrder)
        {
            if (_sortSourceOrder == sourceOrder)
            {
                return;
            }

            _sortSourceOrder = sourceOrder;
            btnSortGrouped.FontWeight = sourceOrder ? FontWeights.Normal : FontWeights.Bold;
            btnSortSource.FontWeight = sourceOrder ? FontWeights.Bold : FontWeights.Normal;
            RefreshList();
        }

        private void SortGrouped_Click(object sender, RoutedEventArgs e)
        {
            SetSortMode(false);
        }

        private void SortSource_Click(object sender, RoutedEventArgs e)
        {
            SetSortMode(true);
        }

        /// <summary>
        /// S5: the merged source/options line is a cursor — clicking it expands (or collapses)
        /// the per-option change list beneath it when options changed.
        /// </summary>
        private void TxtMerged_Click(object sender, System.Windows.Input.MouseButtonEventArgs e)
        {
            if (_report.OptionsChangedCount == 0)
            {
                return;
            }

            txtOptionsExpanded.Visibility = txtOptionsExpanded.Visibility == Visibility.Visible
                ? Visibility.Collapsed
                : Visibility.Visible;
        }

        // ── Zone 2: grouped element list (S1, Proposal A) ────────────────────

        private void ElementList_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            // The list's items are the row UIElements (not ElementDiffs) — map the selected
            // index back to the parallel _visibleEntries list RefreshList populated. Group
            // headers and the "Showing: …" hint row are actions, not rows: their slot in the
            // parallel list is null, and a selection landing there bounces back to the last
            // real row instead of wiping the detail pane.
            int idx = elementList.SelectedIndex;
            if (idx < 0 || idx >= _visibleEntries.Count || _visibleEntries[idx] == null)
            {
                if (_lastValidSelection >= 0 && _lastValidSelection < elementList.Items.Count
                    && _lastValidSelection < _visibleEntries.Count
                    && _visibleEntries[_lastValidSelection] != null)
                {
                    elementList.SelectedIndex = _lastValidSelection; // re-fires → BuildDetail
                }
                else
                {
                    elementList.SelectedItem = null;
                    BuildDetail(null);
                }
                return;
            }

            _lastValidSelection = idx;
            BuildDetail(_visibleEntries[idx]);
        }

        /// <summary>
        /// S1: Alt+Up / Alt+Down jump between decidable elements — CONFLICT,
        /// GENERATED_UPDATED, ADDED and REMOVED (the classes that carry a decision);
        /// UNCHANGED / USER_EDITED / USER_OWNED rows are skipped.
        /// </summary>
        private void ElementList_KeyDown(object sender, System.Windows.Input.KeyEventArgs e)
        {
            if (e.Key != Key.Up && e.Key != Key.Down)
            {
                return;
            }

            bool alt = (System.Windows.Input.Keyboard.Modifiers & System.Windows.Input.ModifierKeys.Alt)
                == System.Windows.Input.ModifierKeys.Alt;
            if (!alt)
            {
                return;
            }

            if (_visibleEntries.Count == 0)
            {
                return;
            }

            int start = _lastValidSelection >= 0 && _lastValidSelection < _visibleEntries.Count
                ? _lastValidSelection
                : -1;

            int next = -1;
            if (e.Key == Key.Up)
            {
                for (int i = start - 1; i >= 0; i--)
                {
                    if (IsDecidable(_visibleEntries[i]))
                    {
                        next = i;
                        break;
                    }
                }

                if (next < 0)
                {
                    for (int i = _visibleEntries.Count - 1; i >= 0; i--)
                    {
                        if (IsDecidable(_visibleEntries[i]))
                        {
                            next = i;
                            break;
                        }
                    }
                }
            }
            else
            {
                for (int i = start + 1; i < _visibleEntries.Count; i++)
                {
                    if (IsDecidable(_visibleEntries[i]))
                    {
                        next = i;
                        break;
                    }
                }

                if (next < 0)
                {
                    for (int i = 0; i < _visibleEntries.Count; i++)
                    {
                        if (IsDecidable(_visibleEntries[i]))
                        {
                            next = i;
                            break;
                        }
                    }
                }
            }

            if (next >= 0)
            {
                elementList.SelectedIndex = next; // SelectionChanged → BuildDetail
            }

            e.Handled = true;
        }

        static bool IsDecidable(ElementDiff entry)
        {
            if (entry == null)
            {
                return false;
            }

            switch (entry.Classification)
            {
                case ChunkClassification.CONFLICT:
                case ChunkClassification.GENERATED_UPDATED:
                case ChunkClassification.ADDED:
                case ChunkClassification.REMOVED:
                    return true;
                default:
                    return false;
            }
        }

        /// <summary>
        /// S1: re-populates the list in the active sort mode. Grouped (the default): one
        /// sticky header per classification (dot + label + count + chevron), then the
        /// group's rows; a collapsed group shows only its header. Source order (R43): every
        /// row in the report's natural order (new document order, then Removed, then
        /// User-owned — the order the elements appear in the source file), no headers. When
        /// a group filter is active (a status-bar chip or a header click), only that
        /// group's rows are shown and a "Showing: X — ✕ all" hint row is prepended (✕
        /// clears the filter). Non-selectable rows (hint/headers) map to nulls in
        /// _visibleEntries so ElementList_SelectionChanged keeps working.
        /// </summary>
        private void RefreshList()
        {
            int total = _allEntries.Count;
            List<ElementDiff> visible = new List<ElementDiff>();

            elementList.Items.Clear();
            _lastValidSelection = -1;

            bool filtered = _activeGroupFilter.HasValue;
            if (filtered)
            {
                elementList.Items.Add(MakeHintRow(_activeGroupFilter.Value));
                visible.Add(null);
            }

            int shown = 0;
            if (_sortSourceOrder)
            {
                // Source order (R43): the report's natural order — new (THEIRS) document
                // order, then REMOVED, then USER_OWNED (the differ's assembly order). No
                // group headers; the active group filter still narrows the rows.
                foreach (ElementDiff entry in _allEntries)
                {
                    if (entry == null || (filtered && entry.Classification != _activeGroupFilter))
                    {
                        continue;
                    }

                    elementList.Items.Add(BuildRow(entry));
                    visible.Add(entry);
                    shown++;
                }
            }
            else
            {
                foreach (ChunkClassification cls in GroupOrder)
                {
                    if (filtered && cls != _activeGroupFilter)
                    {
                        continue; // other groups hidden while a filter is active
                    }

                    List<ElementDiff> rows = new List<ElementDiff>();
                    foreach (ElementDiff entry in _allEntries)
                    {
                        if (entry != null && entry.Classification == cls)
                        {
                            rows.Add(entry);
                        }
                    }

                    if (!filtered && rows.Count == 0)
                    {
                        continue; // unpopulated groups don't earn a header
                    }

                    elementList.Items.Add(MakeGroupHeader(cls, rows.Count, filtered ? false : _collapsedGroups.Contains(cls)));
                    visible.Add(null);

                    bool collapsed = filtered ? false : _collapsedGroups.Contains(cls);
                    if (!collapsed)
                    {
                        foreach (ElementDiff entry in rows)
                        {
                            elementList.Items.Add(BuildRow(entry));
                            visible.Add(entry);
                            shown++;
                        }
                    }
                }
            } // end grouped path (the else of the _sortSourceOrder test above)

            _visibleEntries = visible;
            txtFilterCount.Text = shown + " of " + total + " shown";

            // Keep the review position: if the currently selected element is still visible,
            // re-select it (this is what makes the sort-mode toggle (R43) and a chip-filter
            // round-trip feel like a re-sort, not a reset). Otherwise select the first
            // element row (skipping the non-selectable hint/header rows).
            int target = -1;
            if (_currentEntry != null)
            {
                for (int i = 0; i < visible.Count; i++)
                {
                    if (ReferenceEquals(visible[i], _currentEntry))
                    {
                        target = i;
                        break;
                    }
                }
            }
            if (target < 0)
            {
                for (int i = 0; i < visible.Count; i++)
                {
                    if (visible[i] != null)
                    {
                        target = i;
                        break;
                    }
                }
            }

            if (target >= 0)
            {
                _lastValidSelection = target;
                elementList.SelectedIndex = target;
                // Deterministic: SelectionChanged may not re-fire when the first item's
                // identity is unchanged across a re-population, so drive the detail zone
                // directly (a duplicate BuildDetail is harmless — it rebuilds the panel).
                BuildDetail(visible[target]);
            }
            else
            {
                elementList.SelectedItem = null;
                BuildDetail(null);
            }
        }

        /// <summary>
        /// S1: the "Showing: X — ✕ all" hint row shown at the top of the list while a group
        /// filter is active. The ✕ button clears the filter (chips re-highlight, list re-groups).
        /// </summary>
        private UIElement MakeHintRow(ChunkClassification cls)
        {
            var grid = new Grid { Margin = new Thickness(0, 0, 0, 6) };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            TextBlock label = new TextBlock
            {
                FontSize = 11,
                Foreground = new SolidColorBrush(Color.FromRgb(0x60, 0x60, 0x60)),
                VerticalAlignment = VerticalAlignment.Center,
            };
            label.Inlines.Add(new System.Windows.Documents.Run("Showing: "));
            label.Inlines.Add(new System.Windows.Documents.Run(GroupSingular(cls)) { FontWeight = FontWeights.Bold });
            label.ToolTip = "This list is filtered — click ✕ all to show every group";
            Grid.SetColumn(label, 0);
            grid.Children.Add(label);

            Button clear = new Button
            {
                Content = "✕ all",
                FontSize = 11,
                Padding = new Thickness(6, 1, 6, 1),
                Margin = new Thickness(4, 0, 0, 0),
                VerticalAlignment = VerticalAlignment.Center,
            };
            clear.Click += delegate { SetGroupFilter(null); };
            Grid.SetColumn(clear, 1);
            grid.Children.Add(clear);

            return grid;
        }

        /// <summary>
        /// S1: a sticky group header — dot + singular label + count + chevron. Clicking the
        /// header toggles the group filter (S5 chip behavior from the list side); the chevron
        /// toggles that group's collapse (it stops the click from also filtering).
        /// </summary>
        private UIElement MakeGroupHeader(ChunkClassification cls, int count, bool collapsed)
        {
            var grid = new Grid { Margin = new Thickness(0, 6, 0, 2), Height = 22 };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            Border dot = new Border
            {
                Background = BadgeBrush(cls),
                Width = 8,
                Height = 8,
                CornerRadius = new CornerRadius(4),
                Margin = new Thickness(2, 0, 6, 0),
                VerticalAlignment = VerticalAlignment.Center,
            };
            Grid.SetColumn(dot, 0);
            grid.Children.Add(dot);

            TextBlock label = new TextBlock
            {
                Text = GroupSingular(cls),
                FontSize = 12,
                FontWeight = FontWeights.Bold,
                VerticalAlignment = VerticalAlignment.Center,
            };
            Grid.SetColumn(label, 1);
            grid.Children.Add(label);

            TextBlock countLabel = new TextBlock
            {
                Text = count.ToString(),
                FontSize = 11,
                Foreground = new SolidColorBrush(Color.FromRgb(0x80, 0x80, 0x80)),
                Margin = new Thickness(6, 0, 4, 0),
                VerticalAlignment = VerticalAlignment.Center,
            };
            Grid.SetColumn(countLabel, 2);
            grid.Children.Add(countLabel);

            Button chevron = new Button
            {
                Content = collapsed ? "▶" : "▼",
                FontSize = 9,
                Padding = new Thickness(3, 0, 3, 0),
                Margin = new Thickness(2, 0, 2, 0),
                VerticalAlignment = VerticalAlignment.Center,
                Background = Brushes.Transparent,
                BorderThickness = new Thickness(0),
                Cursor = System.Windows.Input.Cursors.Hand,
                ToolTip = collapsed ? "Expand " + GroupLabel(cls).ToLowerInvariant() : "Collapse " + GroupLabel(cls).ToLowerInvariant(),
            };
            // Collapse toggle only. Swallow the bubbling MouseLeftButtonUp (it fires at the
            // button before the grid's filter-toggle handler sees it) so a chevron click
            // doesn't also toggle the filter.
            chevron.MouseLeftButtonUp += delegate (object s2, System.Windows.Input.MouseButtonEventArgs e2)
            {
                e2.Handled = true;
            };
            chevron.Click += delegate
            {
                if (_collapsedGroups.Contains(cls))
                {
                    _collapsedGroups.Remove(cls);
                }
                else
                {
                    _collapsedGroups.Add(cls);
                }
                RefreshList();
            };
            Grid.SetColumn(chevron, 3);
            grid.Children.Add(chevron);

            // Header click (anywhere but the chevron) toggles the group filter — the S5 chip
            // behavior, reachable from the list side too.
            grid.MouseLeftButtonUp += delegate (object s2, System.Windows.Input.MouseButtonEventArgs e2)
            {
                if (e2.Handled)
                {
                    return;
                }

                SetGroupFilter(_activeGroupFilter == cls ? null : cls);
            };

            return grid;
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

        private UIElement BuildRow(ElementDiff entry)
        {
            ImportChunk chunk = entry.Chunk;
            string typeLabel = chunk != null && !string.IsNullOrEmpty(chunk.Type)
                ? chunk.Type
                : (chunk != null && !string.IsNullOrEmpty(chunk.Id) ? chunk.Id
                : (entry.Classification == ChunkClassification.USER_OWNED ? "user text" : "(region)"));

            // S1 (Proposal A): a two-line card — a 3px accent bar in the classification color,
            // line 1 = name + the default-action pill (right), line 2 = a muted
            // reason/assets/"no html" line. The classification word leaves the row body (the
            // accent bar + the group header carry it); the full metadata demotes to the tooltip.
            var outer = new Grid { Margin = new Thickness(0, 1, 0, 1) };
            outer.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(3) });
            outer.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            Border accent = new Border { Background = BadgeBrush(entry.Classification) };
            Grid.SetColumn(accent, 0);
            outer.Children.Add(accent);

            var inner = new Grid { Margin = new Thickness(6, 1, 2, 1) };
            inner.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            inner.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            inner.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            inner.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            TextBlock name = new TextBlock
            {
                Text = DeriveCaption(chunk),
                FontSize = 13,
                FontWeight = FontWeights.SemiBold,
                TextTrimming = TextTrimming.CharacterEllipsis,
            };
            Grid.SetRow(name, 0);
            Grid.SetColumn(name, 0);
            inner.Children.Add(name);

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

            // The plan §5.2 source-change indicator (✓ same / — user text / ⚙ generator /
            // ✎ source) demotes to the tooltip (S1: the row body is name + pill + sub line).
            if (entry.Classification == ChunkClassification.UNCHANGED)
            {
                meta += "   ·   ✓ same";
            }
            else if (entry.Classification == ChunkClassification.USER_OWNED)
            {
                meta += "   ·   — user text";
            }
            else if (entry.ChangeReason == ThreeWayChunkDiffer.ReasonNoSourceChange)
            {
                meta += "   ·   ⚙ generator";
            }
            else
            {
                meta += "   ·   ✎ source";
            }

            outer.ToolTip = meta;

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
                Margin = new Thickness(8, 0, 0, 0),
            };
            Grid.SetRow(action, 0);
            Grid.SetColumn(action, 1);
            inner.Children.Add(action);

            // S1 line 2: the muted sub line — the change reason + the asset count + "no html"
            // when the parser stored no markup for this element.
            string sub = string.IsNullOrEmpty(entry.ChangeReason) ? "" : entry.ChangeReason;

            int assetCount = CountAssetsFor(entry);
            if (assetCount > 0)
            {
                sub += (sub == "" ? "" : " · ") + assetCount + (assetCount == 1 ? " asset" : " assets");
            }

            if (!HasStoredHtml(entry))
            {
                sub += (sub == "" ? "" : " · ") + "no html";
            }

            if (sub != "")
            {
                TextBlock subLine = new TextBlock
                {
                    Text = sub,
                    FontSize = 11,
                    Foreground = new SolidColorBrush(Color.FromRgb(0x80, 0x80, 0x80)),
                    TextTrimming = TextTrimming.CharacterEllipsis,
                };
                Grid.SetRow(subLine, 1);
                Grid.SetColumn(subLine, 0);
                inner.Children.Add(subLine);
            }

            // The inner grid must sit in column 1 (the Star content column) — WPF's default
            // placement is column 0, which is the 3px accent bar; left unset, the name and
            // sub line were squeezed into the 3px cell and rendered blank.
            Grid.SetColumn(inner, 1);
            outer.Children.Add(inner);
            return outer;
        }

        /// <summary>
        /// S1 row sub line: the distinct assets this element references (the union across
        /// BASE/CURRENT/NEW — the same set the Details tab's asset rows show).
        /// </summary>
        static int CountAssetsFor(ElementDiff entry)
        {
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            AddAssetNames(names, entry.NewText);
            AddAssetNames(names, entry.BaseText);
            AddAssetNames(names, entry.CurrentText);
            return names.Count;
        }

        /// <summary>
        /// S1 row sub line: whether the element has any stored source HTML to render — the
        /// same test RefreshPreview uses for hasAny (full NEW markup, stored NEW preview, or
        /// the BASE markup).
        /// </summary>
        bool HasStoredHtml(ElementDiff entry)
        {
            ImportChunk chunk = entry == null ? null : entry.Chunk;
            if (chunk == null)
            {
                return false;
            }

            string newHtml = FullNewHtml(chunk);
            string newPreview = chunk.SourceHtmlPreview ?? "";
            string basePreview = BasePreviewOf(entry, newHtml);
            return newHtml != "" || newPreview != "" || basePreview != "";
        }

        // ── Zone 3: detail pane (W5.3 3-pane diff + decisions, W5.4 assets + source HTML) ──

        private void BuildDetail(ElementDiff entry)
        {
            // W5.3: leaving an element discards its user-driven split state and per-hunk
            // decisions (the mock's manual snapshot + adopted/rejected sets are per-viewed-
            // element); the expanded "+N" stretches survive so the view reopens where it was.
            if (_currentEntry != null && _currentEntry != entry)
            {
                ElementUiState old;
                if (_uiState.TryGetValue(_currentEntry, out old))
                {
                    old.ManualHunks = null;
                    old.ManualRef = null;
                    old.ManualCtx = null;
                    old.HunkDecisions = null;
                }
            }

            _currentEntry = entry;

            detailHeader.Children.Clear();
            decisionBar.Children.Clear();
            panesHost.Children.Clear();
            _paneGrid = null;
            CloseAssetPreview(); // the old thumbnails are about to be discarded — so is their preview
            diffExtrasHost.Children.Clear();
            detailsPanel.Children.Clear();

            // Rebind the live references (they belong to the pane we are about to build).
            _decisionLabel = null;
            _handMergePanel = null;
            _handMergeEditor = null;
            _hunkCheckboxes = new List<CheckBox>();
            _hunkCardsHost = null;
            _removeConflictCb = null;
            _suppressHunkEvents = true;

            if (entry == null)
            {
                AddDetailLine("No element selected — choose a row from the list.", bold: true);
                AddDetailNote("Select a row to review its three-way diff (BASE | CURRENT | NEW), the " +
                             "per-hunk decisions (conflicts), the asset changes and the rendered " +
                             "source-HTML preview (W5.3 / W5.4, plan §5.2 preview (S2/S4, Proposal A).", detailsPanel);
                RefreshPreview(null);
                return;
            }

            // The state is needed by the header note below — resolve it before building the head,
            // and sync its hunk state to the current (reference, context) snapshot.
            ElementUiState s = StateFor(entry);
            SyncHunkState(entry, s);

            // S2: detail header — name + classification chip + the human reason + the asset
            // count on one line, the warnings (malformed / identity-guess) below it. The
            // 11-field meta grid demotes to the Details tab (detailsPanel).
            var headRow = new Grid { Margin = new Thickness(0, 0, 0, 2) };
            headRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.4, GridUnitType.Star) });
            headRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            headRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(2, GridUnitType.Star) });
            headRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            headRow.Children.Add(new TextBlock
            {
                Text = DeriveCaption(entry.Chunk),
                FontSize = 14,
                FontWeight = FontWeights.Bold,
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis,
            });

            Border chip = new Border
            {
                Background = BadgeBrush(entry.Classification),
                CornerRadius = new CornerRadius(9),
                Padding = new Thickness(8, 2, 8, 2),
                Margin = new Thickness(8, 0, 8, 0),
                VerticalAlignment = VerticalAlignment.Center,
                Child = new TextBlock
                {
                    Text = GroupSingular(entry.Classification),
                    FontSize = 11,
                    FontWeight = FontWeights.Bold,
                    Foreground = Brushes.White,
                },
            };
            Grid.SetColumn(chip, 1);
            headRow.Children.Add(chip);

            TextBlock reasonText = new TextBlock
            {
                Text = entry.ChangeReason != "" ? entry.ChangeReason : NoteFor(entry, s),
                FontSize = 12,
                Foreground = new SolidColorBrush(Color.FromRgb(0x50, 0x50, 0x50)),
                VerticalAlignment = VerticalAlignment.Center,
                TextWrapping = TextWrapping.Wrap,
            };
            Grid.SetColumn(reasonText, 2);
            headRow.Children.Add(reasonText);

            int assets = CountAssetsFor(entry);
            if (assets > 0)
            {
                TextBlock assetLabel = new TextBlock
                {
                    Text = "▣ " + assets + (assets == 1 ? " asset" : " assets"),
                    FontSize = 11,
                    Foreground = new SolidColorBrush(Color.FromRgb(0x50, 0x50, 0x50)),
                    VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(8, 0, 0, 0),
                    ToolTip = "Assets this element references — the Details tab lists them with their status.",
                };
                Grid.SetColumn(assetLabel, 3);
                headRow.Children.Add(assetLabel);
            }

            detailHeader.Children.Add(headRow);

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

            // S2: the meta rows share a 2-column grid, demoted to the Details tab
            // (detailsPanel) — the header keeps only name + chip + reason + assets.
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
                detailsPanel.Children.Add(metaHost);
            }

            // S4: the decision bar — the de-jargoned status first, the per-class buttons
            // after it (the Build*Controls below add them as they run).
            _decisionLabel = new TextBlock
            {
                FontSize = 12,
                FontWeight = FontWeights.Bold,
                Foreground = new SolidColorBrush(Color.FromRgb(0x10, 0x40, 0x80)),
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 10, 0),
                TextWrapping = TextWrapping.Wrap,
            };
            decisionBar.Children.Add(_decisionLabel);
            UpdateDecisionLabel(entry, s);

            BuildPanes(entry);

            // S2: the human note for the classification (the mockup's dnote) sits under the
            // panes; the per-class extras (hunk cards, hand-merge) follow in diffExtrasHost.
            diffExtrasHost.Children.Add(MakeDetailNote(NoteFor(entry, s)));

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
                // UNCHANGED / USER_OWNED: no buttons — the decision bar carries the
                // "display only" status and the note under the panes explains why.
            }

            BuildAssetPanel(entry);
            RefreshPreview(entry);

            _suppressHunkEvents = false;
        }

        /// <summary>
        /// S2: the human reason for a classification (the mockup's noteFor) — shown in the
        /// header when the engine gave no change reason of its own, and always as the note
        /// under the panes.
        /// </summary>
        private string NoteFor(ElementDiff entry, ElementUiState s)
        {
            switch (entry.Classification)
            {
                case ChunkClassification.CONFLICT:
                {
                    int hunks = EffectiveHunks(entry, s).Count;
                    return hunks + (hunks == 1 ? " hunk disagrees" : " hunks disagree")
                           + " — decide per hunk below, then act on the whole element.";
                }

                case ChunkClassification.GENERATED_UPDATED:
                    return "NEW differs from CURRENT — the generator changed this element.";

                case ChunkClassification.USER_EDITED:
                    return "CURRENT holds your edit; NEW (regenerated) would drop it.";

                case ChunkClassification.ADDED:
                    return "New element — not present in BASE or CURRENT.";

                case ChunkClassification.REMOVED:
                    return "Dropped by the new run. The default removes it from the project.";

                case ChunkClassification.USER_OWNED:
                    return "You own this element — the generator never touched it.";

                default:
                    return "Identical across all three runs — nothing to decide.";
            }
        }

        // ── W5.3: panes ───────────────────────────────────────────────────────

        private void BuildPanes(ElementDiff entry)
        {
            // W5.3 (round 4, Style B): the header is the same for every classification — the
            // reference selector (coloring only, spec §3.4), the context combo (re-runs the
            // hunk grouping per render), the changed-chars and modified-hue toggles, the
            // legend and the Colors… button. The body is the kdiff3-style row-triple viewer
            // (MakeThreeWayViewer) — every side renders, even empty ones (gap cells).
            var headerRow = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Margin = new Thickness(0, 4, 0, 4),
            };

            headerRow.Children.Add(new TextBlock
            {
                Text = "Reference:",
                FontSize = 11,
                FontWeight = FontWeights.SemiBold,
                VerticalAlignment = VerticalAlignment.Center,
            });
            headerRow.Children.Add(MakeReferenceCombo());

            // The context window (3 / 5 / 10 / All) — re-runs GroupHunks per render; changing it
            // invalidates the user-driven splits (they were made under the old snapshot).
            headerRow.Children.Add(new TextBlock
            {
                Text = "Context ±:",
                FontSize = 11,
                FontWeight = FontWeights.SemiBold,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(14, 0, 0, 0),
            });
            headerRow.Children.Add(MakeContextCombo());

            var charBtn = new Button
            {
                Content = "changed chars: " + (_charMarks ? "on" : "off"),
                FontSize = 11,
                Padding = new Thickness(8, 2, 8, 2),
                Margin = new Thickness(14, 0, 0, 0),
                VerticalAlignment = VerticalAlignment.Center,
            };
            charBtn.Click += CharMarksToggle_Click;
            headerRow.Children.Add(charBtn);

            var hueBtn = new Button
            {
                Content = "modified: " + (_modifiedHueBlue ? "blue" : "purple"),
                FontSize = 11,
                Padding = new Thickness(8, 2, 8, 2),
                Margin = new Thickness(6, 0, 0, 0),
                VerticalAlignment = VerticalAlignment.Center,
            };
            hueBtn.Click += HueToggle_Click;
            headerRow.Children.Add(hueBtn);

            // The color legend — the modified swatch follows the active hue.
            headerRow.Children.Add(MakeViewerLegend());

            var colorsButton = new Button
            {
                Content = "Colors…",
                FontSize = 11,
                Padding = new Thickness(6, 1, 6, 1),
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(12, 0, 0, 0),
            };
            colorsButton.Click += ColorsButton_Click;
            headerRow.Children.Add(colorsButton);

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
        /// W5.3: (re)builds the three-way viewer for <paramref name="entry"/> against the
        /// current <see cref="_referenceSide"/>, <see cref="_contextLines"/> and split state.
        /// On the first call the grid is inserted after the toolbar header row; on reference/
        /// context/split changes it is replaced in place so the notes below it keep their
        /// position (the hunk cards are re-rendered alongside by <c>RerenderViewer</c>).
        /// </summary>
        private void RebuildPaneGrid(ElementDiff entry)
        {
            FrameworkElement grid = MakeThreeWayViewer(entry);

            int idx = _paneGrid != null ? panesHost.Children.IndexOf(_paneGrid) : -1;
            if (idx >= 0)
            {
                panesHost.Children.RemoveAt(idx);
            }
            Grid.SetRow(grid, 1); // the Star body row — bounded, so the viewer scrolls
            panesHost.Children.Insert(idx >= 0 ? idx : 1, grid);
            _paneGrid = grid;
        }

        /// <summary>W5.3: the side's entire file text, or null when the run has none.</summary>
        private string WholeTextFor(ReferenceSide side)
        {
            var r = _report != null ? _report.Result : null;
            if (r == null)
            {
                return null;
            }
            switch (side)
            {
                case ReferenceSide.Current:
                    return r.CurrentText;
                case ReferenceSide.New:
                    return r.NewText;
                default:
                    return r.BaseText;
            }
        }

        /// <summary>
        /// W5.3: whether the chunk's stored <c>LineStart/LineEnd</c> hint belongs to
        /// <paramref name="side"/>. The hint is a line range in whatever file the chunk was
        /// parsed from, and <see cref="ElementDiff.Chunk"/> carries a different side per entry
        /// type: PAIRED/ADDED carry the NEW-side chunk (hint = NEW lines), REMOVED carries the
        /// BASE chunk (hint = BASE lines), USER_OWNED carries the unmarked CURRENT span (hint =
        /// CURRENT lines). Reusing a hint on another side's file would locate the wrong range.
        /// </summary>
        private static bool StoredHintAppliesTo(ElementDiff entry, ReferenceSide side)
        {
            if (entry.Classification == ChunkClassification.USER_OWNED)
            {
                return side == ReferenceSide.Current;
            }
            if (entry.Classification == ChunkClassification.REMOVED)
            {
                return side == ReferenceSide.Base;
            }
            return side == ReferenceSide.New; // PAIRED / ADDED — the chunk is the NEW-side chunk
        }

        // ── W5.3: reference selector (coloring only — spec §3.4) ───────────────────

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

            ElementDiff entry = _currentEntry;
            ElementUiState s = StateFor(entry);
            // The reference changes coloring only — never the hunk list (spec §3.4). But a
            // user-driven split was made under the old reference snapshot, so it no longer
            // applies; the per-hunk decisions survive (they are keyed by row span).
            s.ManualHunks = null;
            s.ManualRef = null;
            s.ManualCtx = null;

            RerenderViewer(entry); // grid + cards — a card's hdiff lines are ref-dependent
        }

        /// <summary>
        /// W5.3: the toolbar "changed chars" toggle — flips the intra-line character marks on/off
        /// and re-renders the whole panes zone so the button label updates with the grid.
        /// </summary>
        private void CharMarksToggle_Click(object sender, RoutedEventArgs e)
        {
            _charMarks = !_charMarks;
            RebuildPanesZone(_currentEntry);
        }

        /// <summary>
        /// W5.3: the toolbar "modified" hue toggle — switches the modified family between purple
        /// (default) and blue, re-rendering the whole panes zone so the line backgrounds, the
        /// character marks, the legend swatch and the button label all follow.
        /// </summary>
        private void HueToggle_Click(object sender, RoutedEventArgs e)
        {
            _modifiedHueBlue = !_modifiedHueBlue;
            RebuildPanesZone(_currentEntry);
        }

        // W5.3: the Style B palette (the tunable line-background brushes + all locked values)
        // lives in LSBReImportDiffUI.ThreeWay.cs — the "Colors…" picker below tunes exactly the
        // three line backgrounds; the character marks and edges stay at their locked values,
        // and the modified family has two hues (purple default / blue toggle).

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

        // ── R3-5: diff-color picker (W5.3: tunes the Style B line backgrounds) ───────

        /// <summary>
        /// R3-5: the header "Colors…" button. One picker at a time: a live picker is
        /// re-activated in place; a closed one is discarded and a fresh window is built
        /// (pre-populated with the CURRENT palette, which may be user-tuned).
        /// </summary>
        private void ColorsButton_Click(object sender, RoutedEventArgs e)
        {
            if (_colorPicker != null && _colorPicker.IsLoaded)
            {
                _colorPicker.Activate();
                return;
            }

            _colorPicker = null;
            var picker = MakeColorPicker();
            _colorPicker = picker;
            picker.Show();
        }

        /// <summary>
        /// R3-5 (W5.3): the non-modal diff-color picker (house style: <c>Owner = this</c>, one
        /// at a time). Three rows — Added / Modified / Removed — each a swatch (click = focus
        /// and select the hex box) and a hex box taking <c>#RRGGBB</c>. The Modified row tunes
        /// whichever modified hue is active (purple by default, blue when toggled).
        /// <c>Apply</c> validates all three boxes FIRST (invalid input stays quiet — the picker
        /// just stays open, nothing half-applied), then sets the three line-background brushes
        /// and re-renders the whole panes zone in place. The character marks and edges stay at
        /// their locked values. <c>Reset to defaults</c> applies all three defaults (the
        /// modified default of the active hue), re-renders, and closes. No persistence in v1 —
        /// the caption says so.
        /// </summary>
        private Window MakeColorPicker()
        {
            var win = new Window
            {
                Title = "Diff colors",
                Width = 360,
                SizeToContent = SizeToContent.Height,
                ResizeMode = ResizeMode.NoResize,
                WindowStartupLocation = WindowStartupLocation.CenterOwner,
                Owner = this,
                ShowInTaskbar = false,
            };

            var grid = new Grid
            {
                Margin = new Thickness(14, 12, 14, 12),
            };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            for (int i = 0; i < 5; i++)
            {
                grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            }
            grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(12) });
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            var caption = new TextBlock
            {
                Text = "Tints the three diff line backgrounds (the modified row tunes whichever hue is active). The character marks and edges stay at their locked values. Not persisted — the palette resets when this window closes.",
                FontSize = 11,
                TextWrapping = TextWrapping.Wrap,
                Foreground = new SolidColorBrush(Color.FromRgb(0x60, 0x60, 0x60)),
                Margin = new Thickness(0, 0, 0, 10),
            };
            Grid.SetRow(caption, 0);
            grid.Children.Add(caption);

            int row = 1;
            var addedHex = MakeColorRow(grid, row++, "Added", LineAddedBrush);
            var modifiedHex = MakeColorRow(grid, row++, "Modified", ActiveModLineBrush);
            var removedHex = MakeColorRow(grid, row++, "Removed", LineRemovedBrush);

            var buttons = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Right,
            };
            var reset = new Button
            {
                Content = "Reset to defaults",
                FontSize = 11,
                Padding = new Thickness(8, 2, 8, 2),
                Margin = new Thickness(0, 0, 8, 0),
            };
            reset.Click += (s, e) =>
            {
                // The modified default is the one of the ACTIVE hue — resetting while blue is
                // on restores the blue family's default, not the purple one.
                ApplyDiffColors(LineAddedDefault,
                    _modifiedHueBlue ? LineModifiedBlueDefault : LineModifiedPurpleDefault,
                    LineRemovedDefault);
                win.Close();
            };
            var apply = new Button
            {
                Content = "Apply",
                FontSize = 11,
                Padding = new Thickness(10, 2, 10, 2),
                Margin = new Thickness(0, 0, 8, 0),
            };
            apply.Click += (s, e) =>
            {
                Color added, modified, removed;
                if (!TryParseHexColor(addedHex.Text, out added)
                    || !TryParseHexColor(modifiedHex.Text, out modified)
                    || !TryParseHexColor(removedHex.Text, out removed))
                {
                    return; // invalid — the picker stays open; nothing is half-applied
                }
                ApplyDiffColors(added, modified, removed);
                win.Close();
            };
            var cancel = new Button
            {
                Content = "Cancel",
                FontSize = 11,
                Padding = new Thickness(8, 2, 8, 2),
            };
            cancel.Click += (s, e) => win.Close();

            buttons.Children.Add(reset);
            buttons.Children.Add(apply);
            buttons.Children.Add(cancel);
            Grid.SetRow(buttons, row++);
            grid.Children.Add(buttons);

            win.Content = grid;
            win.Closed += (s, e) => _colorPicker = null;
            return win;
        }

        /// <summary>
        /// R3-5: one picker row — the role label, a swatch (click = focus and select the hex
        /// box), and the hex box pre-populated from <paramref name="brush"/>. Returns the hex
        /// box so the Apply handler can read it.
        /// </summary>
        private TextBox MakeColorRow(Grid grid, int row, string label, Brush brush)
        {
            var lab = new TextBlock
            {
                Text = label,
                FontSize = 11,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 4, 10, 4),
            };
            Grid.SetRow(lab, row);
            grid.Children.Add(lab);

            var swatch = new Button
            {
                Background = brush,
                Width = 26,
                Height = 20,
                Padding = new Thickness(0),
                VerticalAlignment = VerticalAlignment.Center,
                BorderBrush = new SolidColorBrush(Color.FromRgb(0xB0, 0xB0, 0xB0)),
            };
            var hex = new TextBox
            {
                Text = BrushToHex(brush),
                FontSize = 11,
                FontFamily = new System.Windows.Media.FontFamily("Consolas"),
                Width = 84,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(8, 4, 0, 4),
            };
            swatch.Click += (s, e) =>
            {
                hex.Focus();
                hex.SelectAll();
            };
            Grid.SetRow(swatch, row);
            grid.Children.Add(swatch);
            Grid.SetRow(hex, row);
            grid.Children.Add(hex);
            return hex;
        }

        /// <summary>R3-5: a brush's color as uppercase <c>#RRGGBB</c> for the hex boxes.</summary>
        private static string BrushToHex(Brush brush)
        {
            var solid = brush as SolidColorBrush;
            Color c = solid != null ? solid.Color : Colors.Black;
            return "#" + c.R.ToString("X2", CultureInfo.InvariantCulture)
                           + c.G.ToString("X2", CultureInfo.InvariantCulture)
                           + c.B.ToString("X2", CultureInfo.InvariantCulture);
        }

        /// <summary>
        /// R3-5: the quiet-rejection hex validation — parses via
        /// <see cref="ColorConverter"/> and reports failure (<c>false</c>) instead of throwing,
        /// so an invalid box leaves the picker open with nothing half-applied.
        /// </summary>
        private static bool TryParseHexColor(string text, out Color color)
        {
            color = Colors.Transparent;
            if (string.IsNullOrWhiteSpace(text))
            {
                return false;
            }
            try
            {
                if (ColorConverter.ConvertFromString(text.Trim()) is Color parsed)
                {
                    color = parsed;
                    return true;
                }
                return false;
            }
            catch (FormatException)
            {
                return false;
            }
            catch (ArgumentException)
            {
                return false;
            }
        }

        /// <summary>
        /// R3-5 (W5.3): applies the chosen palette — the three line-background brushes (the
        /// modified one written to whichever hue is active), then re-renders the whole panes
        /// zone in place so the viewer and its legend update together.
        /// </summary>
        private void ApplyDiffColors(Color added, Color modified, Color removed)
        {
            LineAddedBrush.Color = added;
            ActiveModLineBrush.Color = modified;
            LineRemovedBrush.Color = removed;
            RebuildPanesZone(_currentEntry);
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
            // W5.3 (round 4): the per-(sub-)hunk decision cards live in diffExtrasHost after
            // the note — one card per effective 3-way hunk, in hunk order; RebuildHunkCards
            // fills them alongside the viewer and re-fills them on every viewer re-render.
            diffExtrasHost.Children.Add(MakeDetailNote(
                "Per-hunk decisions — tick \"adopt NEW for this hunk\" on each hunk you want from the new run. " +
                "All on → Adopt NEW · all off → Keep Current · mixed → Hand-merge (pre-filled below)."));

            _hunkCardsHost = new StackPanel { Margin = new Thickness(0, 8, 0, 0) };
            diffExtrasHost.Children.Add(_hunkCardsHost);
            RebuildHunkCards(entry, s);

            // S4: the decision bar — [Adopt NEW] [Keep current] [Hand-merge…] plus the R2-6
            // "Remove from project" checkbox (a user-edited element the new service dropped
            // — the acceptance is keep / remove / hand-merge). Picking any content mode
            // unchecks it (SetMode clears the flag).
            var row = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                VerticalAlignment = VerticalAlignment.Center,
            };
            row.Children.Add(MakeDecisionButton("Adopt NEW", delegate { SetMode(entry, s, DecisionMode.AdoptNew); }, primary: true));
            row.Children.Add(MakeDecisionButton("Keep current", delegate { SetMode(entry, s, DecisionMode.KeepCurrent); }));
            row.Children.Add(MakeDecisionButton("Hand-merge…", delegate { SetMode(entry, s, DecisionMode.HandMerged); }));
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
            decisionBar.Children.Add(row);

            // The per-hunk cards and the hand-merge editor live in the Diff tab (S4).
            _handMergePanel = BuildHandMergePanel(entry, s);
            diffExtrasHost.Children.Add(_handMergePanel);
            UpdateDecisionLabel(entry, s);
            _handMergePanel.Visibility = s.Mode == DecisionMode.HandMerged ? Visibility.Visible : Visibility.Collapsed;
        }

        /// <summary>
        /// W5.3 (round 4): one decision card was toggled — writes the element's stored
        /// decision for that hunk's row span (<see cref="ElementUiState.HunkDecisions"/>),
        /// re-syncs the derived state, and re-derives the whole-element mode from the
        /// all/mixed/none mapping (all on → Adopt NEW · mixed → Hand-merge · none → Keep
        /// Current). The guard bails on programmatic checkbox sets (<see cref=
        /// "_suppressHunkEvents"/>) and on stale cards whose element is no longer current.
        /// </summary>
        private void OnHunkToggled(ElementDiff entry, ElementUiState s, string key, bool adopt)
        {
            if (_suppressHunkEvents || _currentEntry != entry)
            {
                return;
            }

            if (s.HunkDecisions == null)
            {
                s.HunkDecisions = new Dictionary<string, bool>();
            }
            s.HunkDecisions[key] = adopt;

            SyncHunkState(entry, s); // HunkAdopt + the 2-way Hunks from the stored decisions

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

        // ── W5.3: context-window combo (viewer toolbar) ────────────────────────

        /// <summary>
        /// Builds the "context ±" combo (3 / 5 / 10 / All) for the viewer toolbar. The current
        /// selection is restored from <see cref="_contextLines"/>; the handler is wired AFTER
        /// the selection so the restore cannot re-enter (and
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

            foreach (string item in new[] { "3", "5", "10", "All" })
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
        /// Re-runs the hunk grouping with the picked context window and rebuilds the detail.
        /// The user-driven splits were made under the old (reference, context) snapshot, so they
        /// are invalidated — but the per-hunk decisions SURVIVE: they are keyed by row span, not
        /// position, so a span that still exists keeps its decision (the mock's behavior). The
        /// hand-merge prefill was composed from the old hunks, so it is dropped and re-composed
        /// the next time Hand-merge is requested. Finally, when the user has made at least one
        /// explicit decision, the element mode is re-derived from the surviving decisions (all →
        /// Adopt NEW · mixed → Hand-merge · none → Keep Current); a fresh element stays Auto
        /// ("none yet").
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

            // The context changes hunk boundaries — invalidate the user-driven splits (they were
            // made under the old snapshot). Decisions survive (keyed by row span), but the
            // hand-merge prefill was composed from the old hunks.
            s.ManualHunks = null;
            s.ManualRef = null;
            s.ManualCtx = null;
            s.HandEdit = null;

            _suppressContextEvent = true;
            BuildDetail(entry);
            _suppressContextEvent = false;

            // Re-derive the element mode from the surviving decisions (the mock re-derives on
            // every render) — only when the user has made at least one explicit decision.
            if (s.HunkDecisions != null && s.HunkDecisions.Count > 0)
            {
                bool all = true;
                bool any = false;
                foreach (bool b in s.HunkAdopt)
                {
                    if (b)
                    {
                        any = true;
                    }
                    else
                    {
                        all = false;
                    }
                }

                DecisionMode m = all ? DecisionMode.AdoptNew : any ? DecisionMode.HandMerged : DecisionMode.KeepCurrent;
                SetMode(entry, s, m, prefillHandEdit: m == DecisionMode.HandMerged);
            }
        }

        // ── W5.3: GENERATED_UPDATED controls ──────────────────────────────────

        private void BuildGeneratedControls(ElementDiff entry, ElementUiState s)
        {
            // W5.3 (round 4): per-(sub-)hunk decision cards for GENERATED_UPDATED too — adopt NEW
            // is the default per hunk; unticking a hunk keeps its current text (mixed → Hand-merge).
            diffExtrasHost.Children.Add(MakeDetailNote(
                "Per-hunk decisions — the new run's changes are adopted by default. Untick a hunk to keep its current text."));

            _hunkCardsHost = new StackPanel { Margin = new Thickness(0, 8, 0, 0) };
            diffExtrasHost.Children.Add(_hunkCardsHost);
            RebuildHunkCards(entry, s);

            // S4: [Adopt NEW] [Keep current] [Hand-merge…] in the decision bar; the hand-merge
            // editor (pre-filled with NEW on demand) lives in the Diff tab.
            var row = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                VerticalAlignment = VerticalAlignment.Center,
            };
            row.Children.Add(MakeDecisionButton("Adopt NEW", delegate { SetMode(entry, s, DecisionMode.AdoptNew); }, primary: true));
            row.Children.Add(MakeDecisionButton("Keep current", delegate { SetMode(entry, s, DecisionMode.KeepCurrent); }));
            row.Children.Add(MakeDecisionButton("Hand-merge…", delegate { SetMode(entry, s, DecisionMode.HandMerged); }));
            decisionBar.Children.Add(row);

            _handMergePanel = BuildHandMergePanel(entry, s);
            diffExtrasHost.Children.Add(_handMergePanel);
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
            // S4: [Add to project] [Exclude] — a button pair wired to the same AddToProject
            // state the old checkbox drove (MaterializeDecisions reads it).
            var row = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                VerticalAlignment = VerticalAlignment.Center,
            };
            row.Children.Add(MakeDecisionButton("Add to project", delegate
            {
                s.AddToProject = true;
                UpdateDecisionLabel(entry, s);
            }, primary: true));
            row.Children.Add(MakeDecisionButton("Exclude", delegate
            {
                s.AddToProject = false;
                UpdateDecisionLabel(entry, s);
            }));
            decisionBar.Children.Add(row);
        }

        private void BuildRemovedControl(ElementDiff entry, ElementUiState s)
        {
            // S4: [Remove from project] [Keep in project] — the same RemoveFromProject state
            // the old checkbox drove (R2-6: removed elements leave the project by default).
            var row = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                VerticalAlignment = VerticalAlignment.Center,
            };
            row.Children.Add(MakeDecisionButton("Remove from project", delegate
            {
                s.RemoveFromProject = true;
                UpdateDecisionLabel(entry, s);
            }, primary: true));
            row.Children.Add(MakeDecisionButton("Keep in project", delegate
            {
                s.RemoveFromProject = false;
                UpdateDecisionLabel(entry, s);
            }));
            decisionBar.Children.Add(row);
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
                try
                {
                    for (int i = 0; i < _hunkCheckboxes.Count; i++)
                    {
                        _hunkCheckboxes[i].IsChecked = allAdopt;
                    }

                    // The whole-element choice becomes an explicit decision on EVERY effective hunk —
                    // so the mode survives a later re-grouping (context change) and can be restored.
                    List<ThreeWayHunk> eff = EffectiveHunks(entry, s);
                    if (s.HunkDecisions == null)
                    {
                        s.HunkDecisions = new Dictionary<string, bool>();
                    }
                    for (int i = 0; i < eff.Count; i++)
                    {
                        s.HunkDecisions[HunkKey(eff[i])] = allAdopt;
                    }
                }
                finally
                {
                    _suppressHunkEvents = false;
                }

                SyncHunkState(entry, s); // HunkAdopt + the 2-way Hunks from the decisions just written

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

            // S4: de-jargoned status — the mockup's defaultDecision / decisionFor strings.
            ChunkClassification cls = entry.Classification;
            string text;
            if (cls == ChunkClassification.ADDED)
            {
                text = s.AddToProject
                    ? "Default: ADD to project — change with the buttons"
                    : "Decision: EXCLUDE — the element will not be added";
            }
            else if (cls == ChunkClassification.REMOVED)
            {
                text = s.RemoveFromProject
                    ? "Default: REMOVE from project — change with the buttons"
                    : "Decision: KEEP in project";
            }
            else if (cls == ChunkClassification.UNCHANGED)
            {
                text = "Decision: none — display only";
            }
            else if (cls == ChunkClassification.USER_OWNED)
            {
                text = "Decision: none — your element, display only";
            }
            else if (cls == ChunkClassification.USER_EDITED)
            {
                text = "Decision: keep your edit (the new run made no change here) — display only";
            }
            else if (cls == ChunkClassification.CONFLICT && s.RemoveFromProject)
            {
                // R2-6: the "Remove from project" checkbox wins over the content mode.
                text = "Decision: REMOVE from project";
            }
            else
            {
                switch (s.Mode)
                {
                    case DecisionMode.AdoptNew:
                        text = "Decision: ADOPT NEW — applied to this element";
                        break;

                    case DecisionMode.KeepCurrent:
                        text = "Decision: KEEP CURRENT — new changes discarded";
                        break;

                    case DecisionMode.HandMerged:
                        text = "Decision: HAND-MERGED — the text you edited is used verbatim";
                        break;

                    default:
                        text = cls == ChunkClassification.CONFLICT
                            ? "Decision: none yet — tick the hunks, or pick an action"
                            : "Default: Adopt NEW — change with the buttons";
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

        /// <summary>
        /// A decision-bar button (S4). <paramref name="primary"/> renders the class's
        /// default action filled with the classification-neutral blue (white text).
        /// </summary>
        private static Button MakeDecisionButton(string text, Action onClick, bool primary = false)
        {
            var b = new Button
            {
                Content = text,
                Padding = new Thickness(10, 4, 10, 4),
                Margin = new Thickness(0, 0, 6, 0),
                FontSize = 11,
            };
            if (primary)
            {
                b.Background = new SolidColorBrush(Color.FromRgb(0x1E, 0x66, 0xC7));
                b.Foreground = Brushes.White;
                b.BorderBrush = new SolidColorBrush(Color.FromRgb(0x16, 0x4E, 0xA0));
                b.FontWeight = FontWeights.SemiBold;
            }
            b.Click += delegate { onClick(); };
            return b;
        }

        /// <summary>
        /// Adds a titled section to the Diff tab's extras zone (below the panes).
        /// <paramref name="trailing"/> (optional, ui-improvement item 2a) sits on the title
        /// row, right-aligned — the context combo lives there for the CONFLICT sections.
        /// </summary>
        private void AddDetailSection(string title, string note, FrameworkElement trailing = null)
        {
            if (trailing == null)
            {
                diffExtrasHost.Children.Add(new TextBlock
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
                diffExtrasHost.Children.Add(row);
            }
            if (note != null && note != "")
            {
                diffExtrasHost.Children.Add(new TextBlock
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
            detailHeader.Children.Add(new Border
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
                // S3: no assets → no section, no sentence (the header's "▣ N assets"
                // simply does not show).
                return;
            }

            detailsPanel.Children.Add(new TextBlock
            {
                Text = rows.Count + (rows.Count == 1 ? " asset" : " assets") + " referenced by this element:",
                FontSize = 12,
                FontWeight = FontWeights.Bold,
                Margin = new Thickness(0, 10, 0, 2),
                TextWrapping = TextWrapping.Wrap,
            });

            foreach (AssetRowInfo row in rows)
            {
                detailsPanel.Children.Add(MakeAssetRow(row));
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
        /// R2-5: the rendered source-HTML preview (BASE | NEW side-by-side, R3-2) — the main display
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
            // R5-1: the BASE column shows the FULL source markup (not the snapshot's 4 KB-truncated
            // stored preview) when the source file is unchanged; when it changed, the differ's
            // stored base markup (element.BaseSourceHtml) stands — see BasePreviewOf.
            string basePreview = BasePreviewOf(entry, newHtml);

            // Back the zone's two buttons for this selection (the raw-debug window prefers the
            // full markup when it serializes; the browser window renders the same page as the
            // main display, full BASE markup included).
            _previewHtmlNew = newHtml;
            _previewStoredNew = newPreview;
            _previewBaseRaw = basePreview;

            bool hasAny = newHtml != "" || newPreview != "" || basePreview != "";

            btnPreviewRaw.IsEnabled = hasAny;
            btnPreviewBrowser.IsEnabled = hasAny;

            if (!hasAny)
            {
                _pendingPreview = null;
                // S3: no stored HTML → the Preview tab has nothing to render, so hide it
                // entirely (a later element WITH html re-shows it below); if it is the tab
                // on show, switch back to the Diff tab first.
                if (ReferenceEquals(mainTabs.SelectedItem, tabPreview))
                {
                    mainTabs.SelectedItem = tabDiff;
                }
                tabPreview.Visibility = Visibility.Collapsed;
                return;
            }

            tabPreview.Visibility = Visibility.Visible;
            txtPreviewTitle.Text = _previewNewOnly
                ? "Source HTML — rendered (NEW only)"
                : "Source HTML — rendered (BASE | NEW)";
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

            string page = BuildPreviewPage(
                newHtml, newPreview, basePreview, PreviewCssFiles(), PreviewSourceDir(), _previewNewOnly);

            // R3-3: a FRESH temp page per navigation (new GUID per call, the ShowHtmlInBrowser
            // pattern). The old scheme rewrote one stable file and re-navigated to the same URI,
            // which WebView2 treats as a no-op (or serves from session cache) — so the pane kept
            // showing the first element's content. A new URI per selection forces a real load.
            string previous = _previewTempPage;
            _previewTempPage = null;

            string tmpFile = null;
            try
            {
                _previewTempPage = Path.Combine(
                    Path.GetTempPath(),
                    "lsbreimportdiff-main-" + Guid.NewGuid().ToString("N") + ".html");
                File.WriteAllText(_previewTempPage, page);
                tmpFile = _previewTempPage;
            }
            catch
            {
                // Temp write failed — keep the previous page (if any) for cleanup and use the
                // string navigation below as the fallback.
                _previewTempPage = previous;
            }

            if (tmpFile != null)
            {
                // The superseded page is no longer navigable — delete it best-effort.
                if (previous != null)
                {
                    try
                    {
                        File.Delete(previous);
                    }
                    catch
                    {
                        // Still locked — the OS temp cleanup takes it eventually.
                    }
                }

                _previewView.Source = new Uri(tmpFile);
            }
            else
            {
                _previewView.NavigateToString(page);
            }
        }

        /// <summary>
        /// R2-5: WebView2 unavailable (no runtime, or init failed) — the host keeps a
        /// read-only raw-markup view instead (the same fallback the "Open in browser…" window
        /// uses). The raw-debug window keeps working (plain WPF).
        /// </summary>
        private void ShowPreviewFallback(string newHtml, string newPreview, string basePreview)
        {
            previewHost.Children.Clear();

            // R3-2: BASE section first, then NEW (the page-builder order), each with a header.
            string text = "WebView2 is unavailable on this machine — raw HTML below.\n\n";
            if (basePreview != "")
            {
                text += "— BASE (snapshot) —\n\n" + basePreview + "\n\n";
            }

            text += "— NEW (this run) —\n\n" + (newHtml == "" ? newPreview : newHtml);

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

            // R3-2: left = BASE raw, right = NEW raw (the preview order).
            var left = new StackPanel();
            left.Children.Add(new TextBlock
            {
                Text = "BASE — source markup (full when the source is unchanged)",
                FontSize = 10,
                FontWeight = FontWeights.Bold,
                Margin = new Thickness(0, 0, 0, 2),
            });
            left.Children.Add(MakeReadOnlyPane(baseRaw == "" ? "(no preview stored by the parser)" : baseRaw, 420));
            Grid.SetColumn(left, 0);
            grid.Children.Add(left);

            var right = new StackPanel { Margin = new Thickness(6, 0, 0, 0) };
            right.Children.Add(new TextBlock
            {
                Text = "NEW (this run) — full element markup",
                FontSize = 10,
                FontWeight = FontWeights.Bold,
                Margin = new Thickness(0, 0, 0, 2),
            });
            right.Children.Add(MakeReadOnlyPane(newRaw == "" ? "(no markup stored by the parser)" : newRaw, 420));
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
        /// S3: "BASE | NEW" — the side-by-side render (the default mode when a page loads).
        /// </summary>
        private void PreviewSbs_Click(object sender, RoutedEventArgs e)
        {
            SetPreviewMode(newOnly: false);
        }

        /// <summary>
        /// S3: "NEW only" — the NEW column alone, at full width.
        /// </summary>
        private void PreviewNewOnly_Click(object sender, RoutedEventArgs e)
        {
            SetPreviewMode(newOnly: true);
        }

        /// <summary>
        /// S3: switch the render mode and re-render the current selection (the mode is
        /// remembered for the window's lifetime and also applies to the "Open in browser…"
        /// page). The active mode's button renders bold.
        /// </summary>
        private void SetPreviewMode(bool newOnly)
        {
            if (_previewNewOnly == newOnly)
            {
                return;
            }

            _previewNewOnly = newOnly;
            btnPreviewSbs.FontWeight = newOnly ? FontWeights.Normal : FontWeights.Bold;
            btnPreviewNewOnly.FontWeight = newOnly ? FontWeights.Bold : FontWeights.Normal;

            if (_currentEntry != null)
            {
                RefreshPreview(_currentEntry);
            }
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

        /// <summary>
        /// R4-1: the directory the source HTML lives in — the base for resolving the
        /// element's relative asset references (<see cref="HtmlAssetRefs.RewriteLocalRefs"/>);
        /// the Chrome-save <c>&lt;service&gt;_files</c> sidecar is expected there. Null when the
        /// source file is unknown (the refs are then left alone).
        /// </summary>
        private string PreviewSourceDir()
        {
            if (_sourceHtmlPath == null)
            {
                return null;
            }

            try
            {
                return Path.GetDirectoryName(_sourceHtmlPath);
            }
            catch
            {
                return null;
            }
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

        /// <summary>
        /// R5-1 (revised): the BASE-side source markup for the rendered preview. When the source
        /// HTML is unchanged between the snapshot and this run (the common re-import case), the
        /// BASE and NEW were generated from the same markup, so the full live markup
        /// (<paramref name="newHtml"/>, <see cref="FullNewHtml"/>) is the correct BASE preview.
        /// When the source changed — or there is no live markup (a removed element) — the
        /// snapshot's stored BASE markup stands, taken from
        /// <see cref="ElementDiff.BaseSourceHtml"/> (the differ's resolution against the BASE
        /// chunk's snapshot element, FULL markup, or the 4 KB <c>PreviewHtml</c> for snapshots
        /// written before the full-markup field existed). That is the element's FULL source outer
        /// HTML — so a hymn with images or a long reading renders complete in the BASE column,
        /// not cut off at <c>ImportSnapshotBuilder.PreviewHtmlMaxChars</c> — even for elements
        /// whose fingerprint changed (a hymn number change), where a chunk-keyed lookup misses.
        /// </summary>
        private string BasePreviewOf(ElementDiff entry, string newHtml)
        {
            if (entry?.Chunk == null)
            {
                return "";
            }

            // R5-1: source file unchanged between the snapshot and this run — BASE and NEW were
            // generated from the same markup, so the full live markup IS the correct BASE preview.
            if (_report != null && !_report.SourceHtmlChanged && newHtml != "")
            {
                return newHtml;
            }

            // The differ resolved this element's snapshot entry against the BASE chunk and stored
            // its FULL base markup — authoritative when the source changed (a changed hymn number,
            // an edited reading), exactly the cases where the entry's own chunk (the THEIRS copy)
            // no longer matches any snapshot element by fingerprint.
            if (!string.IsNullOrEmpty(entry.BaseSourceHtml))
            {
                return entry.BaseSourceHtml;
            }

            return LookupBasePreview(entry.Chunk);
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

            // Prefer the element's FULL source markup; fall back to the 4 KB preview for snapshots
            // written before the full-markup field existed (FullHtml decodes empty there).
            string full = match.SourceHtml.FullHtml;
            if (!string.IsNullOrEmpty(full))
            {
                return full;
            }

            return match.SourceHtml.PreviewHtml ?? "";
        }

        /// <summary>
        /// Item 4 (R2-5: side-by-side now; R3-2: BASE first): the rendered source-HTML page —
        /// the BASE-side stored preview and the full NEW-side element HTML in two columns
        /// (BASE left, NEW right), each styled with the
        /// service's sidecar CSS (copied next to the temp page, the wizard's pattern) and with
        /// a raw-markup debug section under <c>&lt;details&gt;</c>. R4-1: the columns' relative
        /// image/asset refs (<c>src</c>/<c>srcset</c>/<c>url()</c>) are resolved against
        /// <paramref name="sourceDir"/> (the source file's directory) by the engine's
        /// <see cref="HtmlAssetRefs.RewriteLocalRefs"/> when the file exists on disk. Shared by
        /// the main display (<see cref="RefreshPreview"/>) and the standalone "Open in browser…"
        /// window.
        /// </summary>
        private static string BuildPreviewPage(
            string newHtml,
            string newRaw,
            string baseRaw,
            List<string> cssFiles,
            string sourceDir,
            bool newOnly)
        {
            // R2-5/R3-2: side-by-side BASE | NEW is the default (S3); NEW-only hides the BASE
            // column and gives NEW the full width. The element markup is inlined live — the
            // Import Debugger's precedent (untrusted local HTML in a WebView2 page is an
            // accepted trade-off); the raw-markup debug section stays escaped under <details>.
            //
            // R4-1: resolve the columns' relative asset refs (src / srcset / url()) against
            // the source directory (both columns inherit it — the in-app pane and the browser
            // window share this builder) via the engine's HtmlAssetRefs; a ref whose file is
            // missing is left alone (today's broken image). The <details> dedupe check runs on
            // the PRE-rewrite strings so a rewrite can never turn a duplicate section visible.
            bool rawDetailsVisible = newRaw != "" && newRaw != newHtml;
            newHtml = HtmlAssetRefs.RewriteLocalRefs(newHtml, sourceDir);
            baseRaw = HtmlAssetRefs.RewriteLocalRefs(baseRaw, sourceDir);

            var sb = new StringBuilder();
            sb.AppendLine("<!DOCTYPE html>");
            sb.AppendLine("<html><head><meta charset=\"utf-8\">");
            sb.AppendLine("<title>Source HTML — rendered" + (newOnly ? " (NEW only)" : " (BASE | NEW)") + "</title>");
            sb.AppendLine("<style>");
            // S3: full-height render (no more 420px shell cap) — the WebView2 host and the
            // browser window fill their space, and the page fills the viewport.
            sb.AppendLine("html, body { height: 100%; }");
            sb.AppendLine("body { font-family: system-ui, sans-serif; margin: 12px; }");
            sb.AppendLine("h2 { font-size: 14px; margin: 0 0 6px 0; }");
            sb.AppendLine(".cols { display: flex; gap: 12px; align-items: stretch; height: calc(100vh - 24px); }");
            sb.AppendLine(".col { flex: 1 1 0; min-width: 0; display: flex; flex-direction: column; }");
            sb.AppendLine(".shell { border: 1px solid #bbb; border-radius: 4px; padding: 10px;");
            sb.AppendLine("        background: #fff; overflow: auto; flex: 1 1 0; min-height: 120px; }");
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

            if (!newOnly)
            {
                // R3-2: BASE column first (left).
                sb.AppendLine("<div class=\"col\">");
                sb.AppendLine("<h2>BASE — rendered (full source when the source is unchanged)</h2>");
                if (baseRaw == "")
                {
                    sb.AppendLine("<p class=\"none\">(no preview stored by the parser)</p>");
                }
                else
                {
                    sb.AppendLine("<div class=\"shell\">" + baseRaw + "</div>");
                }
                sb.AppendLine("</div>");
            }

            // NEW column (right in side-by-side, full width in NEW-only mode).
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

            if (rawDetailsVisible)
            {
                sb.AppendLine("<details><summary>NEW — raw markup (truncated preview as stored)</summary>");
                sb.AppendLine("<pre>" + System.Net.WebUtility.HtmlEncode(newRaw) + "</pre></details>");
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
            string page = BuildPreviewPage(newHtml, newRaw, baseRaw, cssFiles, PreviewSourceDir(), _previewNewOnly);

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
        /// Item 4: the full NEW-side HTML for the rendered preview — the captured full markup
        /// (<see cref="ImportChunk.SourceHtml"/>: the untruncated source outer HTML the bridge
        /// captured, the exact string the differ's "source changed?" test compares against the
        /// snapshot's stored markup). For multi-source elements — the CopyTitle titlepage
        /// consolidates the date caption, the occasion caption and the acknowledgments into ONE
        /// element whose <see cref="ImportChunk.Source"/> is only the FIRST of its three source
        /// DOM nodes — that markup carries ALL the sources, so the NEW column shows the whole
        /// titlepage (matching the BASE column's stored markup), not just the first block.
        /// Falls back to the live element's <c>OuterHtml</c>, then the stored 4 KB preview.
        /// </summary>
        private static string FullNewHtml(ImportChunk chunk)
        {
            // The captured full markup is the single source of truth: byte-consistent with the
            // differ's comparison (ThreeWayChunkDiffer.ComputeReason reads chunk.SourceHtml) and,
            // for multi-source elements, the concatenation of ALL their source DOM nodes —
            // chunk.Source is a single node (the first), so its OuterHtml would drop the rest
            // (the titlepage regression: NEW showed only the first of the three blocks).
            if (!string.IsNullOrEmpty(chunk.SourceHtml))
            {
                return chunk.SourceHtml;
            }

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
        /// page, so the file:// stylesheet links resolve. R4-2: a stylesheet whose <c>url(…)</c>
        /// refs (background images, fonts) are relative to this sidecar folder is rewritten
        /// against it (the engine's <see cref="HtmlAssetRefs.RewriteLocalRefs"/>) so the temp
        /// copy can resolve them; when nothing resolves — or the read fails — the plain copy
        /// stands. Any failure is swallowed: an unstyled preview is a valid acceptance outcome.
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

                        // R4-2: the stylesheet's url(…) refs (background images, fonts) are
                        // relative to this sidecar folder — rewrite the ones that resolve on
                        // disk so the temp copy can load them. Any read/rewrite/write failure
                        // keeps the plain copy; an unstyled preview is a valid outcome.
                        try
                        {
                            string cssText = File.ReadAllText(file);
                            if (cssText.Contains("url(", StringComparison.Ordinal))
                            {
                                string rewritten = HtmlAssetRefs.RewriteLocalRefs(cssText, dir);
                                if (rewritten != cssText)
                                {
                                    File.WriteAllText(tmp, rewritten);
                                }
                            }
                        }
                        catch
                        {
                            // Locked/unreadable CSS — the plain copy stands.
                        }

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
            // W5.3: HunkAdopt is sized by SyncHunkState (from the effective 3-way hunk list),
            // not here — the old default-context sizing went with the 2-way re-diff.
            // R2-6: REMOVE is the default only for unedited dropped elements (REMOVED);
            // a user-edited dropped element is a CONFLICT and keeps its KeepCurrent default.
            s.RemoveFromProject = entry.Classification == ChunkClassification.REMOVED;
            _uiState[entry] = s;
            return s;
        }

        /// <summary>
        /// W5.3: the fallback 2-way hunk list for an element with no derived list — the old
        /// default-context behavior (the engine's stored hunks, or one pseudo-hunk over the whole
        /// body when the texts differ). Only reached through <see cref="ActiveHunks"/> when a
        /// state carries none.
        /// </summary>
        private static List<Hunk> FallbackTwoWayHunks(ElementDiff entry)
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
        /// The 2-way hunks the detail pane currently shows: the list derived from the effective
        /// 3-way hunks in <see cref="ElementUiState.Hunks"/> (synced by SyncHunkState on every
        /// BuildDetail / viewer re-render), falling back to <see cref="FallbackTwoWayHunks"/>
        /// when a state carries none.
        /// </summary>
        private static List<Hunk> ActiveHunks(ElementDiff entry, ElementUiState s)
        {
            return s != null && s.Hunks != null ? s.Hunks : FallbackTwoWayHunks(entry);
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
            detailHeader.Children.Add(new TextBlock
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
