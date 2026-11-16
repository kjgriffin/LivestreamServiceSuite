using LutheRun.ReImport;

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace SlideCreater
{
    /// <summary>
    /// W5.2 (feature-implementation-plan.md :483, spec §5.2) — the re-import diff window
    /// shell: the summary bar (element counts + options delta + source-HTML identity), the
    /// element list (one row per aligned element/region in new order — status badge,
    /// caption, source-change indicator ✎/⚙/✓ — with the plan's filter set), the
    /// four-button row (<c>Apply defaults…</c> · <c>Apply selection…</c> ·
    /// <c>Export report (HTML)</c> · <c>Cancel</c>), and the detail zone as a
    /// read-only placeholder (the 3-pane synced diff + hunk decisions are W5.3, the
    /// asset panel is W5.4).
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
        private bool _applyInvoked;
        private bool _suppressFilterEvent;

        private readonly List<ElementDiff> _allEntries = new List<ElementDiff>();
        private List<ElementDiff> _visibleEntries = new List<ElementDiff>();

        /// <summary>
        /// Presents one diff report for review. <paramref name="report"/> is the
        /// engine's assembled three-way diff (never null); <paramref name="onApplyDefaults"/>
        /// is the caller's apply flow (the two-step confirm + <see cref="ReImportApply.ApplyAsync"/>
        /// + bookkeeping + result window) — invoked at most once, from
        /// <see cref="ApplyDefaultsButton"/>, and this window closes right after.
        /// </summary>
        public LSBReImportDiffUI(ReImportDiffReport report, Action onApplyDefaults)
        {
            if (report == null)
            {
                throw new ArgumentNullException(nameof(report));
            }

            _report = report;
            _onApplyDefaults = onApplyDefaults;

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

            ApplySelectionButton.IsEnabled = false;
            ApplySelectionButton.ToolTip =
                "Per-element decisions arrive with W5.3 — v1 applies the classification defaults for every element";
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

        // ── Zone 3: detail placeholder (W5.3 / W5.4 arrive later) ──────────────

        private void BuildDetail(ElementDiff entry)
        {
            detailPanel.Children.Clear();

            if (entry == null)
            {
                AddDetailLine("No element selected — choose a row from the list.", bold: true);
                AddDetailNote("The per-element diff (3-pane BASE | CURRENT | NEW with synced scroll and " +
                             "hunk adopt/keep decisions) arrives with W5.3; the asset delta panel with W5.4 " +
                             "(plan §5.2 zone 3). v1 (W5.2) reviews the list and applies the classification " +
                             "defaults.");
                return;
            }

            AddDetailLine(entry.Classification.ToString(), bold: true);

            ImportChunk chunk = entry.Chunk;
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
                if (chunk.SourceHtmlPreview != "")
                {
                    AddDetailMeta("source HTML preview", chunk.SourceHtmlPreview);
                }
            }

            if (entry.IdentityGuess)
            {
                AddDetailMeta("identity", "resolved by the fallback alignment (identity guess)");
            }

            if (entry.ChangeReason != "")
            {
                AddDetailMeta("change reason", entry.ChangeReason);
            }

            AddDetailMeta("hunks", entry.Hunks != null ? entry.Hunks.Count.ToString(CultureInfo.InvariantCulture) : "0");
            AddDetailMeta("decision (v1 default)", entry.Decision.ToString());

            AddDetailNote("This is the W5.2 review shell — the 3-pane diff view, hunk-level decisions " +
                         "and the asset thumbnails for this element arrive with W5.3 / W5.4 (plan §5.2 zone 3). " +
                         "Until then, v1 applies the classification defaults for every element.");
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

            // Hand back to the caller's two-step confirm + apply flow (plan §5.3: Apply is
            // two-step; this window closes first, then the caller's dialogs run).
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

            sb.Append("<div class=\"note\">v1 (W5.2) review shell — per-element diff panes and hunk decisions arrive with W5.3; the asset panel with W5.4 (plan §5.2). Applying defaults goes through the two-step confirm (Apply… → Confirm merge); this report is read-only.</div>");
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
