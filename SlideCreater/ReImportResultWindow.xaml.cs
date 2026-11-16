using LutheRun.ReImport;

using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace SlideCreater
{
    /// <summary>
    /// W5.5 (feature-implementation-plan.md §D6.5 step 6, work item row :486) — the post-merge
    /// report window: the outcome of one <see cref="ReImportApply.ApplyAsync"/> run (status,
    /// blocking errors verbatim, the assets/gate/backup facts, warnings) plus the Undo path
    /// (the captured pre-merge backup). The content is built programmatically — the DTOs are
    /// the source of truth and the layout is fixed, so there are no XAML bindings to keep in
    /// sync (house style: <see cref="LSBImportWizardUI"/> is the other window of this pair).
    /// </summary>
    public partial class ReImportResultWindow : Window
    {
        private readonly ReImportApplyResult _result;
        private readonly ReImportDiffReport _report;
        private readonly Action _onUndo;
        private bool _undoInvoked;

        /// <summary>
        /// Presents one apply result. <paramref name="result"/> is the orchestrator's outcome
        /// (never null); <paramref name="report"/> is the diff the apply was based on (null
        /// only in the NotRun/AbortedMerge paths that never reached a diff); <paramref name="onUndo"/>
        /// is the caller's undo (re-apply the captured backup + bookkeeping) — invoked at most
        /// once, from <see cref="UndoButton"/>, then this window closes.
        /// </summary>
        public ReImportResultWindow(ReImportApplyResult result, ReImportDiffReport report, Action onUndo)
        {
            if (result == null)
            {
                throw new ArgumentNullException(nameof(result));
            }

            _result = result;
            _report = report;
            _onUndo = onUndo;

            InitializeComponent();
            BuildContent();
        }

        private void BuildContent()
        {
            bool succeeded = _result.Succeeded;
            txtStatus.Foreground = new SolidColorBrush(succeeded ? Colors.SeaGreen : Colors.IndianRed);
            txtStatus.Text = FriendlyStatus(_result.Status);

            // Blocking errors verbatim — the orchestrator already flattened each failing
            // step's errors into _result.Errors (gate blocks included).
            if (_result.Errors != null && _result.Errors.Count > 0)
            {
                AddSection("Errors");
                foreach (string error in _result.Errors)
                {
                    AddLine(error);
                }
            }

            // The diff the apply was based on (null when the run failed before the diff).
            if (_report != null)
            {
                AddSection("Elements");
                AddLine(_report.UnchangedCount + " unchanged · " +
                        _report.GeneratedUpdatedCount + " updated · " +
                        _report.UserEditedCount + " edited · " +
                        _report.ConflictCount + " conflicts · " +
                        _report.AddedCount + " added · " +
                        _report.RemovedCount + " removed" +
                        (_report.UserOwnedCount > 0 ? " · " + _report.UserOwnedCount + " user-owned" : ""));
                AddLine("Source HTML: " + (_report.SourceHtmlChanged ? "changed since the import" : "identical to the import"));

                if (_report.OptionsChangedCount > 0)
                {
                    AddSection("Options (" + _report.OptionsChangedCount + " changed)");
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
                            AddLine(line);
                        }
                    }
                }
            }

            // Assets: what the apply step actually did (null when it never ran).
            if (_result.Assets != null)
            {
                AddSection("Assets");
                AddLine(_result.Assets.AddedApplied + " added · " + _result.Assets.ReplacedApplied + " replaced" +
                        (_result.Assets.Orphans != null && _result.Assets.Orphans.Count > 0
                            ? " · " + _result.Assets.Orphans.Count + " orphaned (reported only — not deleted)"
                            : ""));
            }

            // Gate: always rendered when the gate ran.
            //  · passed → the slide count plus the non-blocking diagnostics (Warnings) —
            //    including the demoted pilot "CCU Config doesn't contain" errors;
            //  · blocked + overridden (Succeeded) → the blocking diagnostics verbatim,
            //    marked overridden — they are NOT in the Errors section (the run succeeded,
            //    so Errors is empty by contract);
            //  · blocked + aborted → a one-line note — the blocking diagnostics are already
            //    in the Errors section above (the orchestrator copies them verbatim; no
            //    double listing).
            if (_result.Gate != null)
            {
                AddSection("Compile gate");
                if (_result.Gate.Passed)
                {
                    AddLine("passed — the candidate compiled to " + _result.Gate.SlideCount + " slide" + (_result.Gate.SlideCount == 1 ? "" : "s"));
                    foreach (CompileGateMessage w in _result.Gate.Warnings ?? new List<CompileGateMessage>())
                    {
                        if (w != null)
                        {
                            AddLine("  non-blocking: " + FormatGateDiagnostic(w));
                        }
                    }
                }
                else if (succeeded)
                {
                    AddLine("blocked — " + (_result.Gate.Blocking != null ? _result.Gate.Blocking.Count : 0) +
                            " error(s) — overridden by you; the apply proceeded. Fix the listed errors manually:");
                    foreach (CompileGateMessage m in _result.Gate.Blocking ?? new List<CompileGateMessage>())
                    {
                        if (m != null)
                        {
                            AddLine("  " + FormatGateDiagnostic(m));
                        }
                    }
                }
                else
                {
                    AddLine("blocked — not written (the blocking diagnostics are in the Errors section above)");
                }
            }

            AddSection("Backup");
            if (_result.Backup != null)
            {
                if (_result.BackupZip != null && !string.IsNullOrWhiteSpace(_result.BackupZip.Path))
                {
                    AddLine(_result.BackupZip.Path + "  (replaced image bytes — the only copy in v1)");
                }
                else
                {
                    AddLine("in-memory only (the project is unsaved) — Undo works for this session");
                }
            }
            else
            {
                AddLine("none captured — the run stopped before the backup step, so nothing was applied");
            }

            if (_result.Warnings != null && _result.Warnings.Count > 0)
            {
                AddSection("Warnings");
                foreach (string warning in _result.Warnings)
                {
                    AddLine(warning);
                }
            }

            // Undo is only available when a backup was captured (AbortedMerge/AbortedBackup
            // have none — and nothing was mutated, so there is nothing to undo anyway).
            bool canUndo = _result.Backup != null;
            UndoButton.IsEnabled = canUndo;
            UndoButton.ToolTip = canUndo
                ? "Restore the project to its state before this re-import"
                : "No backup was captured for this run — there is nothing to undo";
        }

        private static string FriendlyStatus(ReImportApplyStatus status)
        {
            switch (status)
            {
                case ReImportApplyStatus.Applied:
                    return "Applied — the merge is in the project";
                case ReImportApplyStatus.AppliedGateOverridden:
                    return "Applied — the merge is in the project (you overrode the compile gate's blocking errors — fix them manually)";
                case ReImportApplyStatus.AbortedMerge:
                    return "Not applied — the merge step failed (nothing was modified)";
                case ReImportApplyStatus.AbortedBackup:
                    return "Not applied — the pre-merge backup could not be captured (nothing was modified)";
                case ReImportApplyStatus.AbortedCompileGate:
                    return "Not applied — the compile gate blocked the merge (no partial writes)";
                case ReImportApplyStatus.AbortedWrite:
                    return "Not applied — the write-back step failed";
                case ReImportApplyStatus.NotRun:
                default:
                    return "Not run";
            }
        }

        /// <summary>
        /// One line per gate diagnostic in the orchestrator's Errors format
        /// (<c>Name: Message — Detail</c>), so the gate section reads like the Errors section.
        /// </summary>
        private static string FormatGateDiagnostic(CompileGateMessage m)
        {
            string line = (m.Name ?? "") + ": " + (m.Message ?? "");
            if (!string.IsNullOrWhiteSpace(m.Detail))
            {
                line += " — " + m.Detail;
            }
            return line;
        }

        private static string FormatValue(object value)
        {
            if (value == null)
            {
                return "(unset)";
            }

            string text = value.ToString();
            return string.IsNullOrEmpty(text) ? "(empty)" : text;
        }

        private void AddSection(string title)
        {
            contentPanel.Children.Add(new TextBlock
            {
                Text = title,
                FontWeight = FontWeights.Bold,
                Margin = new Thickness(0, 12, 0, 2),
            });
        }

        private void AddLine(string text)
        {
            contentPanel.Children.Add(new TextBlock
            {
                Text = text,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 0, 0, 1),
            });
        }

        private void UndoButton_Click(object sender, RoutedEventArgs e)
        {
            if (_undoInvoked)
            {
                return;
            }

            _undoInvoked = true;
            _onUndo?.Invoke();
            Close();
        }

        private void CloseButton_Click(object sender, RoutedEventArgs e)
        {
            Close();
        }
    }
}
