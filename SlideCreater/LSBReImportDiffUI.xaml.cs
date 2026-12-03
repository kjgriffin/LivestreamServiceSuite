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
using System.Windows.Data;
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
        // R2-6: the CONFLICT pane's "Remove from project" checkbox — one detail pane at a
        // time, reassigned on every BuildDetail like the other live references.
        private CheckBox _removeConflictCb;
        // Round 6 F4: the decision bar's ↺ Reset ghost button — visible only while the current
        // element is dirty (IsDirty); visibility refreshed from UpdateDecisionLabel and
        // RerenderViewer, which every state-change path funnels through.
        private Button _resetBtn;

        // ui-improvement item 2a: the context window behind the currently displayed hunk cards.
        // LineDiff.DefaultContext (3) = the engine's own hunks; anything else re-runs
        // LineDiff.Diff over (CurrentText, NewText) with that window.
        // "All" maps to 1_000_000 (int.MaxValue overflows `re + context` inside BuildHunks).
        private const int AllContextLines = 1_000_000;
        private int _contextLines = LineDiff.DefaultContext;
        private ElementDiff _currentEntry;

        // ui-improvement item 2b: the reference side each pane's lines are colored against
        // (BASE / CURRENT / NEW). Window-level, like _contextLines, so the choice persists
        // across row selection. W5.3: it changes COLORING ONLY — never the hunk list
        // (spec §3.4) — but a user-driven split was made under one reference snapshot, so a
        // reference change invalidates the manual split state. Round 6 F3 (SPEC CHANGE): the
        // default is CURRENT — the project's own text is what you are deciding against, so it
        // starts as the REF badge; everything else derives from this initializer alone.
        private ReferenceSide _referenceSide = ReferenceSide.Current;

        // The live pane grid inside panesHost (item 2b) — replaced in place when the
        // reference changes so the classification notes below it keep their position.
        private FrameworkElement _paneGrid;

        // The toolbar's [Reset] / [Whole file] context controls — rebuilt in place by
        // RefreshContextControls on RerenderViewer paths (per-stretch ±10 stepping changes
        // StretchRevealed without a full BuildDetail, so the buttons' enabled state would
        // otherwise stay stale).
        private StackPanel _contextControls;

        // Round 5 Phase D (Q1 Variant A): the body row of panesHost — [3-pane viewer * | drag
        // handle auto | MERGE RESULT fixed width]. Persistent across re-renders (the viewer is
        // swapped in place inside it); rebuilt when RebuildPanesZone / BuildDetail clear
        // panesHost. _mergePaneWidth survives entry switches so the user's resize sticks;
        // the merge pane itself lives in LSBReImportDiffUI.MergePane.cs.
        private Grid _bodyRow;
        private ColumnDefinition _mergeCol;
        private double _mergePaneWidth = 340;

        // W5.3: the toolbar toggles for the three-way viewer — intra-line changed-character
        // marks on/off, and the modified hue (purple default / blue). Both re-render the
        // whole panes zone so the legend swatch and button labels stay in sync.
        private bool _charMarks = true;
        private bool _modifiedHueBlue = false;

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

        // Round 6 F6: the Details-tab asset table's sort state — window-level like
        // _contextLines / _referenceSide, so the chosen column and direction persist across
        // element switches. Default view = grouped by action (Dropped first), name ascending
        // within a group; clicking a header makes it active (ascending) or flips its direction.
        private AssetSortKey _assetSortKey = AssetSortKey.Action;
        private bool _assetSortAsc = true;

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

        /// <summary>
        /// The decision mode for one element (W5.3). Round 5 keeps only the derived outcomes
        /// materialization consumes (Phase E): per-hunk version picks (<see cref="ElementUiState.HunkPicks"/>)
        /// are the source of truth, and [Adopt NEW] / [Keep current] set these as bulk picks (D5).
        /// </summary>
        private enum DecisionMode
        {
            /// <summary>No override — the classification default applies.</summary>
            Auto,
            AdoptNew,
            KeepCurrent,
        }

        /// <summary>ui-improvement item 2b: which side a pane's lines are diffed against.</summary>
        private enum ReferenceSide
        {
            Base,
            Current,
            New,
        }

        /// <summary>
        /// The user's per-element UI state (W5.3, round 5 Phase A). The W5.3 split fields:
        /// <see cref="ManualHunks"/> is the user-driven sub-hunk list (null = defaults), stamped
        /// with the (reference, context) snapshot it was created under — a reference or context
        /// change re-derives the default hunks; <see cref="StretchRevealed"/> holds each hidden
        /// run's revealed line count (the per-stretch ±10 stepping) and survives split
        /// reset/invalidation. Round 5 decision state:
        /// <see cref="HunkPicks"/> maps each (sub-)hunk's row span to its version pick and
        /// survives re-grouping (picks are keyed by span, not position); a hunk with no explicit
        /// pick shows its classification default (CONFLICT unresolved / GENERATED_UPDATED
        /// implicit NEW). <see cref="HunkLineEdits"/> maps aligned-row index → the user's merge-
        /// display text for that row (Phase D writes it; changing a hunk's pick clears the rows
        /// inside it — D14).
        /// </summary>
        private class ElementUiState
        {
            public DecisionMode Mode = DecisionMode.Auto;
            // R2-6: the "Remove from project" strategy — the UI mirror of the engine's
            // Delete decision. Default is per classification (set in StateFor): REMOVED
            // (unedited dropped) starts checked (REMOVE is the engine default); CONFLICT
            // (user-edited dropped) starts unchecked (KeepCurrent is the default — the user
            // picks the strategy: keep / adopt / remove).
            public bool RemoveFromProject;
            public bool AddToProject = true;

            // W5.3: user-driven hunk splits (spec §3.4) — null list = the default grouping.
            public List<ThreeWayHunk> ManualHunks;
            public ReferenceSide? ManualRef;   // the snapshot key: reference side …
            public int? ManualCtx;             // … and context window the splits were made under

            // Round 5 (Phase A): per-(sub-)hunk version picks, keyed "{FirstRow}-{LastRow}" →
            // the picked version. Null until the first pick — unpicked hunks show their
            // classification default. D3: splitting inherits an explicit parent pick into both
            // sub-hunks; a hunk at its default starts undecided after a split.
            public Dictionary<string, HunkPick> HunkPicks;

            // Round 5 (Phase A): merge-display line edits — aligned-row index → user text
            // (may span multiple lines). Written by the merge pane (Phase D); a hunk's pick
            // change clears every row inside it (D14), clearing to unresolved keeps them.
            public Dictionary<int, string> HunkLineEdits = new Dictionary<int, string>();

            // W5.3 / per-stretch ±10: hidden-run key ("above", "gap{i}", "tail", "below") → how
            // many lines of that run are revealed from its top (0 = collapsed; >= the run's
            // length = fully open). Survives split reset/invalidation so the view reopens where
            // it was. The collapse bar steps this by ±10 instead of revealing the whole run at
            // once.
            public Dictionary<string, int> StretchRevealed = new Dictionary<string, int>();

            /// <summary>The revealed count for a stretch, clamped to the run's length (stale values from other contexts/splits never over-reveal).</summary>
            public int RevealedFor(string key, int total)
            {
                int v;
                if (!StretchRevealed.TryGetValue(key, out v))
                {
                    return 0;
                }

                return Math.Min(Math.Max(v, 0), total);
            }

            /// <summary>
            /// Round 6 F4: true when any decision field differs from fresh defaults (see
            /// StateFor for the per-classification RemoveFromProject default) — i.e. this element
            /// carries user decisions worth showing a ↺ Reset button for. StretchRevealed is
            /// deliberately NOT dirty state: it only positions the view, never what [Apply
            /// selection…] materializes.
            /// </summary>
            public bool IsDirty(ElementDiff entry)
            {
                return Mode != DecisionMode.Auto
                    || RemoveFromProject != (entry.Classification == ChunkClassification.REMOVED)
                    || !AddToProject
                    || ManualHunks != null
                    || (HunkPicks != null && HunkPicks.Count > 0)
                    || HunkLineEdits.Count > 0;
            }

            /// <summary>
            /// Round 6 F4: restore every field to fresh defaults — the same values StateFor gives
            /// a first-seen element (RemoveFromProject per classification, R2-6). Other elements'
            /// state is untouched.
            /// </summary>
            public void ResetToDefaults(ChunkClassification cls)
            {
                Mode = DecisionMode.Auto;
                RemoveFromProject = cls == ChunkClassification.REMOVED;
                AddToProject = true;
                ManualHunks = null;
                ManualRef = null;
                ManualCtx = null;
                HunkPicks = null;
                HunkLineEdits.Clear();
                StretchRevealed.Clear();
            }
        }

        /// <summary>Round 6 F6: what happened to an asset between BASE/CURRENT and NEW.</summary>
        private enum AssetAction
        {
            Added,
            Dropped,
            Replaced,
            Unchanged,
        }

        /// <summary>One asset row in the per-element asset panel (W5.4; Round 6 F6: action + reason).</summary>
        private class AssetRowInfo
        {
            public AssetRowInfo(string name, AssetAction action, string reason)
            {
                Name = name;
                Action = action;
                Reason = reason; // the long reason for the row tooltip ("" when none — Unchanged)
            }

            public string Name { get; }
            public AssetAction Action { get; }
            public string Reason { get; }

            /// <summary>Round 6 F6: default sort rank — Dropped first (the risky ones), then Added, Replaced, Unchanged.</summary>
            public int Rank
            {
                get
                {
                    switch (Action)
                    {
                        case AssetAction.Dropped: return 0;
                        case AssetAction.Added: return 1;
                        case AssetAction.Replaced: return 2;
                        default: return 3; // Unchanged
                    }
                }
            }

            /// <summary>The short label for the Action cell (F6).</summary>
            public string Label
            {
                get
                {
                    switch (Action)
                    {
                        case AssetAction.Dropped: return "Dropped";
                        case AssetAction.Added: return "Added";
                        case AssetAction.Replaced: return "Replaced";
                        default: return "Unchanged";
                    }
                }
            }
        }

        /// <summary>Round 6 F6: the Details-tab asset table's sortable column.</summary>
        private enum AssetSortKey
        {
            Action,
            Name,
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

            // element-tracking-v2.plan.md §D8: the tracking-degraded banner — visible only when a
            // unit's BASE↔CURRENT mapping ran in positional-alignment mode (the line-LCS cap was
            // exceeded); keep-current is forced as every default.
            bool degraded = _report.Reanchor != null &&
                _report.Reanchor.Units.Any(u => u != null && u.TrackingDegraded);
            if (degraded)
            {
                txtTrackingBanner.Text = "⚠ tracking degraded — the file is too large for exact line mapping; " +
                                         "positions are approximate and keep-current is forced as every default";
                txtTrackingBanner.Visibility = Visibility.Visible;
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
                // group headers; a file separator marks where one source file's rows end and
                // another's begin (reimport-multifile.plan.md D2); the active group filter
                // still narrows the rows.
                string lastFile = null;
                foreach (ElementDiff entry in _allEntries)
                {
                    if (entry == null || (filtered && entry.Classification != _activeGroupFilter))
                    {
                        continue;
                    }

                    string file = entry.FileName ?? "";
                    if (lastFile != null && !string.IsNullOrEmpty(file) &&
                        !string.Equals(file, lastFile, StringComparison.Ordinal))
                    {
                        elementList.Items.Add(MakeFileHeader(file));
                        visible.Add(null); // non-selectable — like group headers
                    }

                    lastFile = file;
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

        /// <summary>
        /// Source-order file separator (reimport-multifile.plan.md D2): shown when the visible rows
        /// cross from one source file to another — the main target's elements first, then each aux
        /// file. Non-selectable: its slot in _visibleEntries is null, like group headers. The FIRST
        /// file earns no header (a single-file project looks exactly as before this change).
        /// </summary>
        private UIElement MakeFileHeader(string fileName)
        {
            var bar = new Border
            {
                Background = new SolidColorBrush(SeparatorBg),
                Height = 18,
                Margin = new Thickness(0, 5, 0, 2),
            };

            bar.Child = new TextBlock
            {
                Text = fileName.ToUpperInvariant(),
                FontSize = 9.5,
                FontWeight = FontWeights.Bold,
                Foreground = new SolidColorBrush(SeparatorLabel),
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(8, 0, 0, 0),
            };

            return bar;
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
                Text = RowTitle(entry),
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

            // element-tracking-v2.plan.md §D4/§D7: the re-anchor status badges.
            if (entry.Relocated)
            {
                meta += " · moved in your project";
            }

            if (entry.TrackingDegraded)
            {
                meta += " · tracking degraded";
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
            // Round 6 F4 (SPEC CHANGE — supersedes W5.3's discard-on-leave): selections persist per
            // window session, keyed by element, so a user can work through many elements and then
            // [Apply selection…] once. Re-entry restores everything from _uiState[entry]: manual
            // splits via the snapshot check (ThreeWay.cs), hunk-header picks (span-keyed) and the
            // merge pane — no other wiring needed. Reference / context changes still invalidate
            // the CURRENT entry's splits as today (snapshot semantics unchanged).
            _currentEntry = entry;

            detailHeader.Children.Clear();
            decisionBar.Children.Clear();
            panesHost.Children.Clear();
            _paneGrid = null;
            _bodyRow = null; // Phase D: the body row (viewer + merge pane) is rebuilt by BuildPanes
            CloseAssetPreview(); // the old thumbnails are about to be discarded — so is their preview
            diffExtrasHost.Children.Clear();
            detailsPanel.Children.Clear();

            // Rebind the live references (they belong to the pane we are about to build).
            _decisionLabel = null;
            _removeConflictCb = null;
            _resetBtn = null;

            if (entry == null)
            {
                AddDetailLine("No element selected — choose a row from the list.", bold: true);
                AddDetailNote("Select a row to review its three-way diff (BASE | CURRENT | NEW), the " +
                             "per-hunk decisions (conflicts), the asset changes and the rendered " +
                             "source-HTML preview (W5.3 / W5.4, plan §5.2 preview (S2/S4, Proposal A).", detailsPanel);
                RefreshPreview(null);
                return;
            }

            // The state is needed by the header note below — resolve it before building the head.
            ElementUiState s = StateFor(entry);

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
                Text = RowTitle(entry),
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

            // element-tracking-v2.plan.md §D4/§D7/§D8: the re-anchor status chips.
            if (entry.Relocated)
            {
                AddDetailChip("moved in your project — identity resolved by the relocation fallback; " +
                              "never auto-adopted on the guess alone (plan §D8)");
            }

            if (entry.TrackingDegraded)
            {
                AddDetailChip("tracking degraded — positional alignment only (the file exceeded the exact-mapping cap); " +
                              "keep-current is forced as the default (plan §D8)");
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
            // panes; the per-class decision controls follow in diffExtrasHost / decisionBar.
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

                case ChunkClassification.USER_EDITED:
                    BuildUserEditedControls(entry, s);
                    break;
                // UNCHANGED / USER_OWNED: no buttons — the decision bar carries the
                // "display only" status and the note under the panes explains why.
            }

            // Round 6 F4: ↺ Reset — a ghost button after the per-classification control rows,
            // visible ONLY while this element is dirty (IsDirty). UNCHANGED / USER_OWNED have no
            // buttons of their own, so for those it sits next to the status label. Click restores
            // fresh defaults and rebuilds in place; other elements' state is untouched.
            _resetBtn = MakeGhostButton("↺ Reset");
            _resetBtn.ToolTip = "Reset this element — clear picks, splits and edits back to defaults.";
            _resetBtn.Margin = new Thickness(10, 0, 0, 0);
            _resetBtn.Visibility = s.IsDirty(entry) ? Visibility.Visible : Visibility.Collapsed;
            _resetBtn.Click += delegate { s.ResetToDefaults(entry.Classification); BuildDetail(entry); };
            decisionBar.Children.Add(_resetBtn);

            BuildAssetPanel(entry);
            RefreshPreview(entry);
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
                           + " — pick a version per hunk from its header, or act on the whole element.";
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

            // The context window — Round 6 F1, simplified: just [Reset] / [Whole file] (the ±10
            // stepping moved onto each collapse bar); changing it invalidates the user-driven
            // splits (they were made under the old snapshot).
            headerRow.Children.Add(new TextBlock
            {
                Text = "Context",
                FontSize = 11,
                FontWeight = FontWeights.SemiBold,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(14, 0, 0, 0),
            });
            _contextControls = MakeContextControls();
            headerRow.Children.Add(_contextControls);

            // Round 6 F5: flat chrome (the template picks up the button's own Padding).
            var charBtn = new Button
            {
                Content = "changed chars: " + (_charMarks ? "on" : "off"),
                FontSize = 11,
                Foreground = new SolidColorBrush(Color.FromRgb(0x37, 0x41, 0x51)),
                Padding = new Thickness(8, 2, 8, 2),
                Margin = new Thickness(14, 0, 0, 0),
                VerticalAlignment = VerticalAlignment.Center,
                Template = MakeFlatButtonTemplate(FlatBg, FlatHover, FlatPressed, false),
            };
            charBtn.Click += CharMarksToggle_Click;
            headerRow.Children.Add(charBtn);

            var hueBtn = new Button
            {
                Content = "modified: " + (_modifiedHueBlue ? "blue" : "purple"),
                FontSize = 11,
                Foreground = new SolidColorBrush(Color.FromRgb(0x37, 0x41, 0x51)),
                Padding = new Thickness(8, 2, 8, 2),
                Margin = new Thickness(6, 0, 0, 0),
                VerticalAlignment = VerticalAlignment.Center,
                Template = MakeFlatButtonTemplate(FlatBg, FlatHover, FlatPressed, false),
            };
            hueBtn.Click += HueToggle_Click;
            headerRow.Children.Add(hueBtn);

            // The color legend — the modified swatch follows the active hue.
            headerRow.Children.Add(MakeViewerLegend());

            var colorsButton = new Button
            {
                Content = "Colors…",
                FontSize = 11,
                Foreground = new SolidColorBrush(Color.FromRgb(0x37, 0x41, 0x51)),
                Padding = new Thickness(6, 1, 6, 1),
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(12, 0, 0, 0),
                Template = MakeFlatButtonTemplate(FlatBg, FlatHover, FlatPressed, false),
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
        /// W5.3 / round 5 Phase D (Q1 Variant A): (re)builds the three-way viewer for
        /// <paramref name="entry"/> against the current <see cref="_referenceSide"/>,
        /// <see cref="_contextLines"/> and split state, alongside the live MERGE RESULT pane.
        /// The body row is [viewer * | drag handle auto | merge pane fixed width] — the viewer
        /// is replaced in place so the notes below keep their position (the hunk cards are
        /// re-rendered alongside by <c>RerenderViewer</c>); the merge pane mirrors every render.
        /// </summary>
        private void RebuildPaneGrid(ElementDiff entry)
        {
            if (_bodyRow == null || _bodyRow.Parent != panesHost)
            {
                BuildBodyRow();
            }

            FrameworkElement grid = MakeThreeWayViewer(entry);
            int idx = _paneGrid != null ? _bodyRow.Children.IndexOf(_paneGrid) : -1;
            if (idx >= 0)
            {
                _bodyRow.Children.RemoveAt(idx);
            }
            Grid.SetColumn(grid, 0); // column 0 — the viewer slot
            _bodyRow.Children.Insert(0, grid);
            _paneGrid = grid;

            RebuildMergePane(entry); // Phase D: the merge pane mirrors every viewer re-render
        }

        /// <summary>
        /// Round 5 Phase D (Q1 Variant A): builds the persistent body row of panesHost —
        /// [3-pane viewer * | drag handle auto | MERGE RESULT fixed width]. The merge pane is an
        /// independent full-height right-side pane with its own ScrollViewer; the handle resizes
        /// it in place (min ~260px, max 70% of the host) so the content — and any live edit's
        /// caret — survives. Rebuilt whenever <c>RebuildPanesZone</c>/<c>BuildDetail</c> clear
        /// panesHost; <see cref="_mergePaneWidth"/> persists across entry switches.
        /// </summary>
        private void BuildBodyRow()
        {
            _bodyRow = new Grid();
            _bodyRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) }); // viewer
            var colHandle = new ColumnDefinition { Width = GridLength.Auto };
            _mergeCol = new ColumnDefinition { Width = new GridLength(_mergePaneWidth) };
            _bodyRow.ColumnDefinitions.Add(colHandle);
            _bodyRow.ColumnDefinitions.Add(_mergeCol);

            // The drag handle — resizes the merge pane's column in place (no rebuild).
            var handle = new Border
            {
                Width = 5,
                Background = new SolidColorBrush(Color.FromRgb(0xE6, 0xE8, 0xEB)),
                Cursor = Cursors.SizeWE,
                ToolTip = "Drag to resize the merge panel",
            };
            handle.MouseLeftButtonDown += delegate(object o, MouseButtonEventArgs e)
            {
                handle.CaptureMouse();
                handle.MouseMove += MergeHandleMouseMove;
                handle.MouseLeftButtonUp += MergeHandleMouseUp;
            };
            Grid.SetColumn(handle, 1);
            _bodyRow.Children.Add(handle);

            // The merge pane host — RebuildMergePane fills it (header + legend + line list).
            var mergeHost = new Border
            {
                Background = Brushes.White,
            };
            Grid.SetColumn(mergeHost, 2);
            _bodyRow.Children.Add(mergeHost);
            _mergeHost = mergeHost; // the merge-pane partial (LSBReImportDiffUI.MergePane.cs) fills it

            Grid.SetRow(_bodyRow, 1); // the Star body row of panesHost — bounded, so both sides scroll
            int idx = panesHost.Children.Count > 1 ? 1 : panesHost.Children.Count;
            panesHost.Children.Insert(idx, _bodyRow);
        }

        /// <summary>Phase D drag-resize: the merge pane's width is the host width minus the cursor's x.</summary>
        private void MergeHandleMouseMove(object sender, MouseEventArgs e)
        {
            if (panesHost.ActualWidth <= 0)
            {
                return; // not laid out yet — nothing to measure against
            }

            Point p = e.GetPosition(panesHost);
            double w = panesHost.ActualWidth - p.X;
            const double minW = 260; // the pane stays usable
            double maxW = panesHost.ActualWidth * 0.7; // never squeeze the viewer below 30%
            if (w < minW)
            {
                w = minW;
            }
            if (maxW > minW && w > maxW)
            {
                w = maxW;
            }

            _mergePaneWidth = w;
            _mergeCol.Width = new GridLength(w); // in place — the pane's content and caret survive
        }

        private void MergeHandleMouseUp(object sender, MouseButtonEventArgs e)
        {
            var handle = (Border)sender;
            handle.ReleaseMouseCapture();
            handle.MouseMove -= MergeHandleMouseMove;
            handle.MouseLeftButtonUp -= MergeHandleMouseUp;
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
                // Round 6 F5: flat chrome (white rounded box + plain white popup).
                Template = MakeFlatComboTemplate(),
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

        // ── Round 5: CONFLICT — bulk-pick actions + remove-from-project ─────────

        private void BuildConflictControls(ElementDiff entry, ElementUiState s)
        {
            // Round 5: per-hunk version picks live in the hunk headers (Phase C, R5-2); the decision
            // bar's bulk actions pick a version for every effective hunk at once (D5). Unresolved
            // hunks keep their current text on apply.
            diffExtrasHost.Children.Add(MakeDetailNote(
                "Pick a version per hunk from its header, or use the bulk actions below to set every hunk at once. " +
                "Unresolved hunks keep their current text."));

            // S4: the decision bar — [Adopt NEW] / [Keep current] as BULK PICKS (D5) plus the R2-6
            // "Remove from project" checkbox (a user-edited element the new service dropped —
            // it wins over the content picks). Picking a content mode unchecks it.
            var row = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                VerticalAlignment = VerticalAlignment.Center,
            };
            row.Children.Add(MakeDecisionButton("Adopt NEW", delegate { SetMode(entry, s, DecisionMode.AdoptNew); }, primary: true));
            row.Children.Add(MakeDecisionButton("Keep current", delegate { SetMode(entry, s, DecisionMode.KeepCurrent); }));
            _removeConflictCb = new CheckBox
            {
                Content = "Remove from project",
                IsChecked = s.RemoveFromProject,
                FontSize = 11,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(10, 0, 0, 0),
                ToolTip = "Delete this element from the project — it will not be in the merged output.",
                // Round 6 F5: flat chrome (rounded square that fills primary blue when checked).
                Template = MakeFlatCheckTemplate(),
            };
            // Phase D (R5-3): the pane content flips too — every line becomes a struck ghost when
            // "Remove from project" wins over the picks, and re-derives from them when cancelled.
            _removeConflictCb.Checked += delegate { s.RemoveFromProject = true; UpdateDecisionLabel(entry, s); RebuildMergePane(entry); };
            _removeConflictCb.Unchecked += delegate { s.RemoveFromProject = false; UpdateDecisionLabel(entry, s); RebuildMergePane(entry); };
            row.Children.Add(_removeConflictCb);
            decisionBar.Children.Add(row);

            UpdateDecisionLabel(entry, s);
        }

        // ── W5.3 / Round 6 F1: context-window controls (viewer toolbar) ───────────

        /// <summary>
        /// Builds the context controls for the viewer toolbar (Round 6 F1, simplified): just
        /// [Reset] and [Whole file]. The fine-grained ±10 stepping moved onto each collapse bar
        /// (per-stretch), so the global bar only restores the default window or reveals everything.
        /// Both funnel through SetContext, which invalidates the user-driven splits (they were
        /// made under the old snapshot) and rebuilds in place — so the controls are re-created
        /// with fresh enabled state on every render.
        /// </summary>
        private StackPanel MakeContextControls()
        {
            var host = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(8, 0, 0, 0),
            };

            // [Reset] — back to the default ±3 window and every hidden stretch collapsed.
            ElementDiff cur = _currentEntry;
            bool hasReveals = cur != null && StateFor(cur).StretchRevealed.Count > 0;
            var resetBtn = MakeFlatButton("Reset");
            resetBtn.ToolTip = "Restore the default context (±3 lines) and collapse every hidden stretch";
            resetBtn.IsEnabled = _contextLines != LineDiff.DefaultContext || hasReveals;
            resetBtn.Click += delegate { ResetContext(); };
            host.Children.Add(resetBtn);

            // [Whole file] — show every line of both files at once.
            var wholeBtn = MakeFlatButton("Whole file");
            wholeBtn.ToolTip = "Show the whole file (no context window)";
            wholeBtn.IsEnabled = _contextLines != AllContextLines;
            wholeBtn.Margin = new Thickness(3, 0, 0, 0);
            wholeBtn.Click += delegate { SetContext(AllContextLines); };
            host.Children.Add(wholeBtn);

            return host;
        }

        /// <summary>
        /// Rebuilds the toolbar's [Reset] / [Whole file] controls in place with fresh enabled state.
        /// RerenderViewer paths — per-stretch ±10 stepping, splits — change StretchRevealed without
        /// a full BuildDetail, so the buttons' IsEnabled (computed at build time) would otherwise stay
        /// stale: after revealing lines from the default window, [Reset] must become clickable.
        /// </summary>
        private void RefreshContextControls()
        {
            if (_contextControls == null || _contextControls.Parent == null)
            {
                return;
            }

            Panel parent = _contextControls.Parent as Panel;
            if (parent == null)
            {
                return;
            }

            int idx = parent.Children.IndexOf(_contextControls);
            var fresh = MakeContextControls();
            parent.Children.RemoveAt(idx);
            parent.Children.Insert(idx, fresh);
            _contextControls = fresh;
        }

        /// <summary>
        /// The context bar's [Reset]: collapses every hidden stretch of the current element and
        /// restores the default ±<see cref="LineDiff.DefaultContext"/> window (SetContext does the
        /// split invalidation + in-place rebuild).
        /// </summary>
        private void ResetContext()
        {
            ElementDiff entry = _currentEntry;
            if (entry != null)
            {
                StateFor(entry).StretchRevealed.Clear();
            }

            SetContext(LineDiff.DefaultContext);
        }

        /// <summary>
        /// W5.3 / Round 6 F1: applies a context window — sets <see cref="_contextLines"/>,
        /// invalidates the current entry's manual-split snapshot (the splits were made under the
        /// old (reference, context) pair), and rebuilds the detail in place. The per-hunk picks
        /// SURVIVE: they are keyed by row span, not position, so a span that still exists keeps
        /// its pick; the element mode is an explicit whole-element choice from the bulk actions
        /// and persists across re-grouping. The toolbar's [Reset] / [Whole file] are the only
        /// writers — default window or whole-file; finer stepping lives on each collapse bar.
        /// The window-level value persists across element switches (as today).
        /// </summary>
        private void SetContext(int ctx)
        {
            if (ctx < LineDiff.DefaultContext)
            {
                ctx = LineDiff.DefaultContext;
            }

            _contextLines = ctx;

            ElementDiff entry = _currentEntry;
            if (entry == null)
            {
                return;
            }

            ElementUiState s = StateFor(entry);

            // The context changes hunk boundaries — invalidate the user-driven splits (they were
            // made under the old snapshot). Picks survive (keyed by row span), and the element
            // mode persists as an explicit whole-element choice.
            s.ManualHunks = null;
            s.ManualRef = null;
            s.ManualCtx = null;

            BuildDetail(entry);
        }

        // ── W5.3: GENERATED_UPDATED controls ──────────────────────────────────

        private void BuildGeneratedControls(ElementDiff entry, ElementUiState s)
        {
            // Round 5: the new run's changes are adopted by default per hunk (D4); the bulk actions
            // below pick a version for every effective hunk at once, and per-hunk picks land in the
            // hunk headers' segmented controls (Phase C, R5-2).
            diffExtrasHost.Children.Add(MakeDetailNote(
                "The new run's changes are adopted by default. Use the bulk actions below to set every hunk at once, or pick a version per hunk from its header."));

            var row = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                VerticalAlignment = VerticalAlignment.Center,
            };
            row.Children.Add(MakeDecisionButton("Adopt NEW", delegate { SetMode(entry, s, DecisionMode.AdoptNew); }, primary: true));
            row.Children.Add(MakeDecisionButton("Keep current", delegate { SetMode(entry, s, DecisionMode.KeepCurrent); }));
            decisionBar.Children.Add(row);

            UpdateDecisionLabel(entry, s);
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
            // Phase D (R5-3): the pane content flips with the state — struck-through ghosts when
            // excluded, live NEW lines when added — so each click re-renders just that pane.
            row.Children.Add(MakeDecisionButton("Add to project", delegate
            {
                s.AddToProject = true;
                UpdateDecisionLabel(entry, s);
                RebuildMergePane(entry);
            }, primary: true));
            row.Children.Add(MakeDecisionButton("Exclude", delegate
            {
                s.AddToProject = false;
                UpdateDecisionLabel(entry, s);
                RebuildMergePane(entry);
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
            // Phase D (R5-3): the pane content flips with the state — amber CURRENT lines while
            // kept, struck-through ghosts once removed — so each click re-renders just that pane.
            row.Children.Add(MakeDecisionButton("Remove from project", delegate
            {
                s.RemoveFromProject = true;
                UpdateDecisionLabel(entry, s);
                RebuildMergePane(entry);
            }, primary: true));
            row.Children.Add(MakeDecisionButton("Keep in project", delegate
            {
                s.RemoveFromProject = false;
                UpdateDecisionLabel(entry, s);
                RebuildMergePane(entry);
            }));
            decisionBar.Children.Add(row);
        }

        // ── Round 5 Phase D: USER_EDITED controls ─────────────────────────────

        private void BuildUserEditedControls(ElementDiff entry, ElementUiState s)
        {
            // R5-3: [Keep your edit] / [Adopt NEW] — a whole-element mode (the class is not
            // decidable: no per-hunk picks). Keeping keeps CURRENT's text (your edit); adopting
            // takes the regenerated NEW and drops it. The MERGE RESULT pane mirrors the choice,
            // so each click re-renders just that pane — the three-way viewer never changes.
            var row = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                VerticalAlignment = VerticalAlignment.Center,
            };
            row.Children.Add(MakeDecisionButton("Keep your edit", delegate
            {
                s.Mode = DecisionMode.KeepCurrent;
                UpdateDecisionLabel(entry, s);
                RebuildMergePane(entry); // the pane shows your CURRENT text — changed lines in amber
            }, primary: true));
            row.Children.Add(MakeDecisionButton("Adopt NEW", delegate
            {
                s.Mode = DecisionMode.AdoptNew;
                UpdateDecisionLabel(entry, s);
                RebuildMergePane(entry); // the pane flips to the regenerated NEW text (violet)
            }));
            decisionBar.Children.Add(row);

            UpdateDecisionLabel(entry, s);
        }

        // ── W5.3: shared decision plumbing ────────────────────────────────────

        /// <summary>
        /// The decision bar's whole-element action (round 5, D5): a BULK PICK — every effective
        /// hunk gets the picked version, keyed by row span so it survives re-grouping. Also sets
        /// the derived mode materialization consumes and cancels "Remove from project" (R2-6).
        /// Phase C: bulk picks clear line edits per hunk like a single pick does (D14), and the
        /// viewer re-renders so each header's segmented control + status pill reflect the new state.
        /// </summary>
        private void SetMode(ElementDiff entry, ElementUiState s, DecisionMode mode)
        {
            s.Mode = mode;

            // R2-6: picking a content strategy cancels "Remove from project" — the user is
            // deciding how to keep the element. (Unchecking fires the handler, which
            // clears the flag and refreshes the decision label.)
            if (s.RemoveFromProject && _removeConflictCb != null)
            {
                _removeConflictCb.IsChecked = false;
            }

            HunkPick pick = mode == DecisionMode.AdoptNew ? HunkPick.New : HunkPick.Current;
            List<ThreeWayHunk> eff = EffectiveHunks(entry, s);
            if (s.HunkPicks == null)
            {
                s.HunkPicks = new Dictionary<string, HunkPick>();
            }

            for (int i = 0; i < eff.Count; i++)
            {
                s.HunkPicks[MergeProductComposer.HunkSpanKey(eff[i])] = pick;
                ClearEditsInSpan(s, eff[i]); // D14: bulk picks clear line edits per hunk too
            }

            UpdateDecisionLabel(entry, s);
            RerenderViewer(_currentEntry); // the headers' pick controls + pills reflect the new state
        }

        private void UpdateDecisionLabel(ElementDiff entry, ElementUiState s)
        {
            if (_decisionLabel == null)
            {
                return;
            }

            // S4: de-jargoned status — the mockup's defaultDecision / decisionFor strings. The
            // initializer is a fallback for any classification without an explicit branch (none today).
            ChunkClassification cls = entry.Classification;
            string text = "Decision: none";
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
                // Round 5 Phase D (R5-3): the mode is a real decision now — [Keep your edit] /
                // [Adopt NEW] in the decision bar.
                text = s.Mode == DecisionMode.AdoptNew
                    ? "Decision: ADOPT NEW — your edit is dropped"
                    : "Default: KEEP your edit — the new run's change is ignored";
            }
            else if (cls == ChunkClassification.CONFLICT && s.RemoveFromProject)
            {
                // R2-6: the "Remove from project" checkbox wins over the content mode.
                text = "Decision: REMOVE from project";
            }
            else if (MergeProductComposer.IsDecidable(cls))
            {
                // Round 5 Phase C (D6): per-hunk picks are the source of truth, so the label reports
                // their live state — not a whole-element mode. The mockup's decision-bar strings.
                int unres = UnresolvedLineCount(entry, s);
                if (unres > 0)
                {
                    text = "⚡ " + unres + " unresolved line" + (unres > 1 ? "s" : "")
                         + " — pick a version per hunk, or edit the merge result directly";
                }
                else if (cls == ChunkClassification.CONFLICT)
                {
                    text = "✓ All lines resolved — the merge result is final";
                }
                else
                {
                    text = "✓ Adopting NEW by default — flip any hunk to BASE / CUR as needed";
                }
            }

            _decisionLabel.Text = text;

            // Phase D (R5-3): the merge-pane badge tracks this same live state — patched in place,
            // so a line edit's caret survives. PatchMergeBadge never calls back here.
            PatchMergeBadge(entry, s);

            // Round 6 F4: mode / remove-toggle / pick changes all funnel through here — refresh
            // the ↺ Reset button's visibility (visible only while dirty).
            UpdateResetVisibility();
        }

        /// <summary>
        /// Round 6 F4: shows/hides the decision bar's ↺ Reset button for the CURRENT element —
        /// visible only while its state is dirty (<see cref="ElementUiState.IsDirty"/>). Called
        /// from every state-change path via UpdateDecisionLabel (mode, remove-toggle, picks,
        /// merge-line edits) and RerenderViewer (splits, collapse toggles); a no-op before the
        /// first BuildDetail or while no element is selected.
        /// </summary>
        private void UpdateResetVisibility()
        {
            if (_resetBtn == null || _currentEntry == null)
            {
                return;
            }

            ElementUiState s = StateFor(_currentEntry);
            _resetBtn.Visibility = s.IsDirty(_currentEntry) ? Visibility.Visible : Visibility.Collapsed;
        }

        // ── Round 6 F5: flat control palette + factories (replaces the default WPF chrome) ──
        // The XAML-declared buttons (bottom bar, Order row, Preview tab) use the matching styles
        // in Window.Resources; programmatic ones go through the factories below.

        private static readonly Color FlatBg = Color.FromRgb(0xFF, 0xFF, 0xFF);
        private static readonly Color FlatBorder = Color.FromRgb(0xCB, 0xD5, 0xE1);
        private static readonly Color FlatHover = Color.FromRgb(0xF0, 0xF4, 0xF8);
        private static readonly Color FlatPressed = Color.FromRgb(0xE2, 0xE8, 0xF0);
        private static readonly Color PrimaryBg = Color.FromRgb(0x1E, 0x66, 0xC7);
        private static readonly Color PrimaryHover = Color.FromRgb(0x1A, 0x5C, 0xB0);
        private static readonly Color PrimaryPressed = Color.FromRgb(0x17, 0x4F, 0x9E);
        private static readonly Color GhostFg = Color.FromRgb(0x6B, 0x72, 0x80);

        /// <summary>
        /// Round 6 F5: the flat button template — a rounded border + centered content with hover /
        /// pressed triggers (the default WPF chrome is gone). <paramref name="borderless"/> draws
        /// no border at all (ghost buttons).
        /// </summary>
        private static ControlTemplate MakeFlatButtonTemplate(Color bg, Color? hover, Color? pressed, bool borderless)
        {
            var template = new ControlTemplate(typeof(Button));

            var bd = new FrameworkElementFactory(typeof(Border), "bd");
            bd.SetValue(Border.CornerRadiusProperty, new CornerRadius(5));
            bd.SetValue(Border.BorderThicknessProperty, new Thickness(1));
            bd.SetValue(Border.BackgroundProperty, new SolidColorBrush(bg));
            bd.SetValue(Border.BorderBrushProperty, borderless ? Brushes.Transparent : new SolidColorBrush(FlatBorder));
            // Per-button padding flows through the template (toolbar toggles keep their own).
            // TemplateBindingExpression is internal to WPF — a TemplatedParent binding is the
            // code-behind equivalent of {TemplateBinding Padding}.
            bd.SetBinding(Border.PaddingProperty, new Binding("Padding")
            {
                RelativeSource = new RelativeSource(RelativeSourceMode.TemplatedParent),
            });

            var cp = new FrameworkElementFactory(typeof(ContentPresenter));
            cp.SetValue(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Center);
            cp.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
            bd.AppendChild(cp);
            template.VisualTree = bd;

            if (hover.HasValue)
            {
                var t = new Trigger { Property = UIElement.IsMouseOverProperty, Value = true };
                t.Setters.Add(new Setter(Border.BackgroundProperty, new SolidColorBrush(hover.Value), "bd"));
                template.Triggers.Add(t);
            }

            if (pressed.HasValue)
            {
                var t = new Trigger { Property = ButtonBase.IsPressedProperty, Value = true };
                t.Setters.Add(new Setter(Border.BackgroundProperty, new SolidColorBrush(pressed.Value), "bd"));
                template.Triggers.Add(t);
            }

            return template;
        }

        /// <summary>Round 6 F5: a flat button — white background, #CBD5E1 border, rounded corners, font 11.</summary>
        private static Button MakeFlatButton(string text)
        {
            var b = new Button
            {
                Content = text,
                FontSize = 11,
                Padding = new Thickness(8, 4, 8, 4),
                Foreground = new SolidColorBrush(Color.FromRgb(0x37, 0x41, 0x51)),
                Template = MakeFlatButtonTemplate(FlatBg, FlatHover, FlatPressed, false),
            };
            return b;
        }

        /// <summary>Round 6 F5: the primary action button — #1E66C7 fill, white text.</summary>
        private static Button MakePrimaryButton(string text)
        {
            var b = new Button
            {
                Content = text,
                FontSize = 11,
                Padding = new Thickness(8, 4, 8, 4),
                FontWeight = FontWeights.SemiBold,
                Foreground = Brushes.White,
                Template = MakeFlatButtonTemplate(PrimaryBg, PrimaryHover, PrimaryPressed, true),
            };
            return b;
        }

        /// <summary>Round 6 F5: a ghost button — transparent background, muted text, hover fill.</summary>
        private static Button MakeGhostButton(string text)
        {
            var b = new Button
            {
                Content = text,
                FontSize = 11,
                Padding = new Thickness(8, 4, 8, 4),
                Foreground = new SolidColorBrush(GhostFg),
                Template = MakeFlatButtonTemplate(Colors.Transparent, FlatHover, FlatPressed, true),
            };
            return b;
        }

        /// <summary>
        /// Round 6 F5: a flat CheckBox template — a rounded square that fills with the primary
        /// blue and shows a white check when checked (the default WPF chrome is gone).
        /// </summary>
        private static ControlTemplate MakeFlatCheckTemplate()
        {
            var template = new ControlTemplate(typeof(CheckBox));

            var sp = new FrameworkElementFactory(typeof(StackPanel));
            sp.SetValue(StackPanel.OrientationProperty, Orientation.Horizontal);

            var box = new FrameworkElementFactory(typeof(Border), "box");
            box.SetValue(FrameworkElement.WidthProperty, 13.0);
            box.SetValue(FrameworkElement.HeightProperty, 13.0);
            box.SetValue(Border.CornerRadiusProperty, new CornerRadius(3));
            box.SetValue(Border.BorderThicknessProperty, new Thickness(1));
            box.SetValue(Border.BackgroundProperty, Brushes.White);
            box.SetValue(Border.BorderBrushProperty, new SolidColorBrush(FlatBorder));

            var check = new FrameworkElementFactory(typeof(TextBlock), "check");
            check.SetValue(TextBlock.TextProperty, "✓");
            check.SetValue(TextBlock.FontSizeProperty, 9.0);
            check.SetValue(TextBlock.ForegroundProperty, Brushes.White);
            check.SetValue(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Center);
            check.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
            check.SetValue(UIElement.VisibilityProperty, Visibility.Collapsed);
            box.AppendChild(check);

            var label = new FrameworkElementFactory(typeof(ContentPresenter));
            label.SetValue(FrameworkElement.MarginProperty, new Thickness(6, 0, 0, 0));
            label.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
            sp.AppendChild(box);
            sp.AppendChild(label);

            template.VisualTree = sp;

            var checkedT = new Trigger { Property = CheckBox.IsCheckedProperty, Value = true };
            checkedT.Setters.Add(new Setter(Border.BackgroundProperty, new SolidColorBrush(PrimaryBg), "box"));
            checkedT.Setters.Add(new Setter(Border.BorderBrushProperty, new SolidColorBrush(PrimaryBg), "box"));
            checkedT.Setters.Add(new Setter(UIElement.VisibilityProperty, Visibility.Visible, "check"));
            template.Triggers.Add(checkedT);

            return template;
        }

        /// <summary>
        /// Round 6 F5: a flat ComboBox template — white rounded selection box with a "▾" glyph and
        /// a plain white popup (the default WPF chrome is gone). The two-way toggle binding plus
        /// the named PART_Popup are all the control needs from its template.
        /// </summary>
        private static ControlTemplate MakeFlatComboTemplate()
        {
            var template = new ControlTemplate(typeof(ComboBox));

            var grid = new FrameworkElementFactory(typeof(Grid));

            var bd = new FrameworkElementFactory(typeof(Border), "bd");
            bd.SetValue(Border.CornerRadiusProperty, new CornerRadius(5));
            bd.SetValue(Border.BorderThicknessProperty, new Thickness(1));
            bd.SetValue(Border.BackgroundProperty, Brushes.White);
            bd.SetValue(Border.BorderBrushProperty, new SolidColorBrush(FlatBorder));

            var arrow = new FrameworkElementFactory(typeof(TextBlock));
            arrow.SetValue(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Right);
            arrow.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
            arrow.SetValue(FrameworkElement.MarginProperty, new Thickness(0, 0, 8, 0));
            arrow.SetValue(TextBlock.TextProperty, "▾");
            arrow.SetValue(TextBlock.FontSizeProperty, 10.0);
            arrow.SetValue(TextBlock.ForegroundProperty, new SolidColorBrush(GhostFg));
            // NOTE: the arrow is NOT a child of bd — a Border is a Decorator and accepts exactly
            // one child (the content presenter). It is appended to the outer grid below as an
            // overlay sibling instead.

            var cp = new FrameworkElementFactory(typeof(ContentPresenter));
            cp.SetValue(FrameworkElement.MarginProperty, new Thickness(8, 0, 24, 0));
            cp.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
            // TemplatedParent binding = the code-behind equivalent of {TemplateBinding SelectionBoxItem}.
            cp.SetBinding(ContentControl.ContentProperty, new Binding("SelectionBoxItem")
            {
                RelativeSource = new RelativeSource(RelativeSourceMode.TemplatedParent),
            });
            bd.AppendChild(cp);

            // The whole header toggles the drop-down — an invisible (transparent) toggle button
            // over the border so clicks anywhere on it open/close the list.
            var tTemplate = new ControlTemplate(typeof(ToggleButton));
            var tBd = new FrameworkElementFactory(typeof(Border));
            tBd.SetValue(Border.BackgroundProperty, Brushes.Transparent); // transparent still hit-tests
            tTemplate.VisualTree = tBd;

            var toggle = new FrameworkElementFactory(typeof(ToggleButton), "toggle");
            toggle.SetValue(FrameworkElement.FocusableProperty, false);
            toggle.SetValue(Control.TemplateProperty, tTemplate);
            var openBinding = new Binding("IsDropDownOpen")
            {
                Mode = BindingMode.TwoWay,
                RelativeSource = new RelativeSource(RelativeSourceMode.TemplatedParent),
            };
            toggle.SetBinding(ToggleButton.IsCheckedProperty, openBinding);

            grid.AppendChild(bd);
            // The arrow overlays the box (appended after bd so it renders on top of it): right-
            // aligned in the shared cell, cp's 24px right margin reserves its space.
            grid.AppendChild(arrow);
            grid.AppendChild(toggle);

            var popup = new FrameworkElementFactory(typeof(Popup), "PART_Popup");
            popup.SetValue(Popup.PlacementProperty, PlacementMode.Bottom);
            // TemplatedParent binding = the code-behind equivalent of {TemplateBinding IsDropDownOpen}.
            popup.SetBinding(Popup.IsOpenProperty, new Binding("IsDropDownOpen")
            {
                RelativeSource = new RelativeSource(RelativeSourceMode.TemplatedParent),
            });
            var popBd = new FrameworkElementFactory(typeof(Border));
            popBd.SetValue(Border.BackgroundProperty, Brushes.White);
            popBd.SetValue(Border.BorderBrushProperty, new SolidColorBrush(FlatBorder));
            popBd.SetValue(Border.BorderThicknessProperty, new Thickness(1));
            var items = new FrameworkElementFactory(typeof(ItemsPresenter));
            items.SetValue(FrameworkElement.MarginProperty, new Thickness(2));
            popBd.AppendChild(items);
            popup.AppendChild(popBd);
            grid.AppendChild(popup);

            template.VisualTree = grid;
            return template;
        }

        /// <summary>
        /// A decision-bar button (S4). Round 6 F5: built on the flat / primary factories —
        /// <paramref name="primary"/> renders the class's default action filled with the
        /// classification-neutral blue (white text).
        /// </summary>
        private static Button MakeDecisionButton(string text, Action onClick, bool primary = false)
        {
            var b = primary ? MakePrimaryButton(text) : MakeFlatButton(text);
            b.Margin = new Thickness(0, 0, 6, 0);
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
                if (newNames.Contains(name))
                {
                    AssetAction action = AssetActionFor(name);
                    rows.Add(new AssetRowInfo(name, action, ReasonFor(action)));
                }
                else
                {
                    rows.Add(new AssetRowInfo(name, AssetAction.Dropped, "no longer referenced"));
                }
            }

            foreach (string name in newNames)
            {
                if (!oldNames.Contains(name))
                {
                    rows.Add(new AssetRowInfo(name, AssetAction.Added, "new asset"));
                }
            }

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

            // Round 6 F6: a table-like list — [icon ~48px | Name (star) | Action ~170px] with
            // clickable Name / Action headers (clicking makes the column active or flips its
            // direction; ▲/▼ on the active header). Re-sorting rebuilds the rows in place (no
            // data binding, house style); the sort state is window-level so it persists across
            // element switches. Default view: grouped by action — Dropped first.
            var headerGrid = new Grid { Margin = new Thickness(0, 6, 0, 0) };
            headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(48) });
            headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(170) });

            var nameHdr = MakeAssetHeader("Name");
            Grid.SetColumn(nameHdr, 1);
            headerGrid.Children.Add(nameHdr);

            var actionHdr = MakeAssetHeader("Action");
            Grid.SetColumn(actionHdr, 2);
            headerGrid.Children.Add(actionHdr);

            detailsPanel.Children.Add(headerGrid);

            var rowHost = new StackPanel();
            detailsPanel.Children.Add(rowHost);

            nameHdr.Click += delegate { ToggleAssetSort(AssetSortKey.Name, rows, rowHost, nameHdr, actionHdr); };
            actionHdr.Click += delegate { ToggleAssetSort(AssetSortKey.Action, rows, rowHost, nameHdr, actionHdr); };

            ApplyAssetSort(rows, rowHost, nameHdr, actionHdr); // initial render (default: Dropped first)
        }

        /// <summary>Round 6 F6: a clickable asset-table column header — ghost chrome, bold label.</summary>
        private static Button MakeAssetHeader(string label)
        {
            var b = new Button
            {
                Content = label,
                FontSize = 11,
                FontWeight = FontWeights.SemiBold,
                Foreground = new SolidColorBrush(Color.FromRgb(0x37, 0x41, 0x51)),
                Template = MakeFlatButtonTemplate(Colors.Transparent, FlatHover, FlatPressed, true),
                Padding = new Thickness(6, 2, 6, 2),
            };
            return b;
        }

        /// <summary>
        /// Round 6 F6: header click — makes the column active (ascending) or flips its direction
        /// when it is already active, then re-sorts and rebuilds the rows in place.
        /// </summary>
        private void ToggleAssetSort(AssetSortKey key, List<AssetRowInfo> rows, Panel rowHost, Button nameHdr, Button actionHdr)
        {
            if (_assetSortKey == key)
            {
                _assetSortAsc = !_assetSortAsc; // re-click flips the direction
            }
            else
            {
                _assetSortKey = key;
                _assetSortAsc = true; // first click on a column: ascending (A→Z / Dropped-first)
            }

            ApplyAssetSort(rows, rowHost, nameHdr, actionHdr);
        }

        /// <summary>Round 6 F6: sorts the rows by the current window-level key/direction and rebuilds them in place.</summary>
        private void ApplyAssetSort(List<AssetRowInfo> rows, Panel rowHost, Button nameHdr, Button actionHdr)
        {
            rows.Sort(delegate (AssetRowInfo a, AssetRowInfo b)
            {
                return CompareAssetRows(a, b);
            });

            rowHost.Children.Clear();
            foreach (AssetRowInfo row in rows)
            {
                rowHost.Children.Add(MakeAssetRow(row));
            }

            UpdateAssetHeaderArrows(nameHdr, actionHdr);
        }

        /// <summary>Round 6 F6: the ▲/▼ marker on the active asset-table header (the inactive one stays bare).</summary>
        private void UpdateAssetHeaderArrows(Button nameHdr, Button actionHdr)
        {
            nameHdr.Content = _assetSortKey == AssetSortKey.Name ? "Name " + (_assetSortAsc ? "▼" : "▲") : "Name";
            actionHdr.Content = _assetSortKey == AssetSortKey.Action ? "Action " + (_assetSortAsc ? "▼" : "▲") : "Action";
        }

        /// <summary>
        /// Round 6 F6: the row comparator — Name is case-insensitive; Action groups by rank
        /// (Dropped → Added → Replaced → Unchanged) with name ascending within a group.
        /// </summary>
        private int CompareAssetRows(AssetRowInfo a, AssetRowInfo b)
        {
            if (_assetSortKey == AssetSortKey.Name)
            {
                int cmp = string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase);
                return _assetSortAsc ? cmp : -cmp;
            }

            // Action: rank first (Dropped → Added → Replaced → Unchanged), name ascending within a group.
            int rankCmp = a.Rank - b.Rank;
            if (rankCmp != 0)
            {
                return _assetSortAsc ? rankCmp : -rankCmp;
            }

            return string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase);
        }

        private static void AddAssetNames(HashSet<string> set, string text)
        {
            // Same extractor the engine's asset delta uses (AssetDeltaResolver) — pure, never throws.
            foreach (string name in AssetDeltaResolver.ExtractAssetNames(text))
            {
                set.Add(name);
            }
        }

        /// <summary>Round 6 F6: the engine-report action for an asset present on both sides.</summary>
        private AssetAction AssetActionFor(string name)
        {
            if (InReplaced(name))
            {
                return AssetAction.Replaced;
            }

            if (InAdded(name))
            {
                return AssetAction.Added;
            }

            return AssetAction.Unchanged;
        }

        /// <summary>Round 6 F6: the long reason for a row tooltip ("" when none — Unchanged).</summary>
        private static string ReasonFor(AssetAction action)
        {
            switch (action)
            {
                case AssetAction.Dropped: return "no longer referenced";
                case AssetAction.Added: return "new asset";
                case AssetAction.Replaced: return "content changed";
                default: return ""; // Unchanged
            }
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
            // Round 6 F6: [icon ~48px | name (star) | action ~170px] — the long reason moved to
            // a row tooltip; the Action cell shows the short label in its StatusBrush color.
            var grid = new Grid { Margin = new Thickness(0, 2, 0, 2) };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(48) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(170) });

            if (info.Reason.Length > 0)
            {
                grid.ToolTip = info.Reason; // "no longer referenced" / "new asset" / "content changed"
            }

            var thumb = new Border
            {
                Width = 28,
                Height = 28,
                BorderBrush = new SolidColorBrush(Color.FromRgb(0xC0, 0xC0, 0xC0)),
                BorderThickness = new Thickness(1),
                Background = new SolidColorBrush(Color.FromRgb(0xF0, 0xF0, 0xF0)),
                VerticalAlignment = VerticalAlignment.Center,
            };

            ImageSource src = ThumbImageFor(info.Name, info.Action);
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

            // Round 6 F6: the short action label (Added / Dropped / Replaced / Unchanged) in its
            // StatusBrush color — bold so it reads at a glance down the Action column.
            var action = new TextBlock
            {
                Text = info.Label,
                FontSize = 11,
                FontWeight = FontWeights.Bold,
                Foreground = StatusBrush(info.Action),
                Margin = new Thickness(8, 0, 0, 0),
                VerticalAlignment = VerticalAlignment.Center,
            };
            Grid.SetColumn(action, 2);
            grid.Children.Add(action);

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

        private ImageSource ThumbImageFor(string name, AssetAction action)
        {
            // Added / replaced assets: the staged bitmap from this run (System.Drawing.Bitmap →
            // WPF BitmapImage via the house GraphicsHelper converter — fully qualified so the
            // System.Windows.Media.Color import stays unambiguous).
            if ((action == AssetAction.Added || action == AssetAction.Replaced)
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

        /// <summary>Round 6 F6: the asset action's color (unchanged from W5.4's status mapping).</summary>
        private static Brush StatusBrush(AssetAction action)
        {
            switch (action)
            {
                case AssetAction.Dropped: return new SolidColorBrush(Color.FromRgb(0xC0, 0x30, 0x30));
                case AssetAction.Replaced: return new SolidColorBrush(Color.FromRgb(0xB0, 0x60, 0x00));
                case AssetAction.Added: return new SolidColorBrush(Color.FromRgb(0x20, 0x70, 0x20));
                default: return new SolidColorBrush(Color.FromRgb(0x60, 0x60, 0x60)); // Unchanged
            }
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
            if (_snapshot == null || _snapshot.TrackedUnits == null)
            {
                return "";
            }

            // Id first (exact), then fingerprint (the deterministic cross-run identity). Only the v2
            // element units carry stored source markup.
            TrackedUnit match = null;
            if (chunk.Id != null)
            {
                foreach (TrackedUnit unit in _snapshot.TrackedUnits)
                {
                    if (unit != null && unit.Kind == TrackedUnit.KindElement && string.Equals(unit.Id, chunk.Id, StringComparison.Ordinal))
                    {
                        match = unit;
                        break;
                    }
                }
            }

            // R2-5: join on the same src prefix — the generator's join key
            // (ElementFingerprinter.ShortSrc) — so a chunk whose id no longer matches the snapshot
            // still finds its stored preview. The stored fingerprint may be full-length (fresh
            // import) or 16-hex (post-merge); compare against its leading src prefix.
            if (match == null && chunk.SourceFingerprint != null && chunk.SourceFingerprint.Length > 0)
            {
                foreach (TrackedUnit unit in _snapshot.TrackedUnits)
                {
                    if (unit == null || unit.Kind != TrackedUnit.KindElement || unit.Fingerprint == null)
                    {
                        continue;
                    }

                    if (unit.Fingerprint.Length >= chunk.SourceFingerprint.Length &&
                        string.Equals(
                            unit.Fingerprint.Substring(0, chunk.SourceFingerprint.Length),
                            chunk.SourceFingerprint,
                            StringComparison.Ordinal))
                    {
                        match = unit;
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
            // R2-6: REMOVE is the default only for unedited dropped elements (REMOVED);
            // a user-edited dropped element is a CONFLICT and keeps its KeepCurrent default.
            s.RemoveFromProject = entry.Classification == ChunkClassification.REMOVED;
            _uiState[entry] = s;
            return s;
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

                        // Round 5 (Phase A): the derived mode stands in for materialization — full
                        // picks+edits derivation (D7, via ComposeMergeProduct) lands in Phase E.
                        entry.Decision = s == null || s.Mode == DecisionMode.Auto
                            ? DefaultDecisionFor(entry.Classification)
                            : s.Mode == DecisionMode.AdoptNew
                                ? ChunkDecision.AdoptNew
                                : ChunkDecision.KeepCurrent;
                        entry.HandMergedText = "";
                        break;

                    case ChunkClassification.USER_EDITED:
                        // Round 5 Phase D (R5-3): the element's decision is its mode — keep your
                        // edit by default; [Adopt NEW] drops it and takes the regenerated text.
                        entry.Decision = s != null && s.Mode == DecisionMode.AdoptNew
                            ? ChunkDecision.AdoptNew
                            : ChunkDecision.KeepCurrent; // DefaultDecisionFor(USER_EDITED)
                        entry.HandMergedText = "";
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
        /// <c>Chunk.Id</c> (sys-region units carry no <c>Type</c>, so <c>sys:header</c>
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

        /// <summary>
        /// The row's display name: whole-file aux rows are identified by their FILE NAME — the file
        /// IS the diff unit (reimport-multifile.plan.md D2/Q1), so the first line of its content is
        /// a worse identity than the name itself. Element rows keep the first-line caption.
        /// </summary>
        static string RowTitle(ElementDiff entry)
        {
            ImportChunk chunk = entry != null ? entry.Chunk : null;
            if (chunk != null && chunk.Type == "auxfile" && !string.IsNullOrEmpty(entry.FileName))
            {
                return entry.FileName;
            }

            return DeriveCaption(chunk);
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
