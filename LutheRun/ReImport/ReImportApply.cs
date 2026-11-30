using System;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace LutheRun.ReImport
{
    /// <summary>
    /// Outcome of one <see cref="ReImportApply.ApplyAsync"/> run. The orchestrator is
    /// never-throw by design: every failure mode is captured here instead of raised
    /// (spec D6), so callers can branch on <see cref="Status"/> and surface the
    /// blocking <see cref="Errors"/> verbatim.
    /// </summary>
    public enum ReImportApplyStatus
    {
        /// <summary>
        /// Apply was not started: the project was null.
        /// </summary>
        NotRun,

        /// <summary>
        /// The merge step failed (null report, or <see cref="MergeRunner.Merge"/>
        /// reported a failure). Nothing downstream ran.
        /// </summary>
        AbortedMerge,

        /// <summary>
        /// The merge succeeded but the pre-import backup could not be captured.
        /// The in-memory backup is the undo path, so nothing was applied
        /// (spec R9: no partial apply without a recoverable pre-image).
        /// </summary>
        AbortedBackup,

        /// <summary>
        /// Merge and backup succeeded but the compile gate blocked. No text was written
        /// (the gate runs before the write — R9 "no partial writes"). <see cref="CompileGate"/>
        /// compiles a fresh candidate and never mutates the live project, but the asset-apply
        /// step (which precedes the gate so the gate's candidate sees the applied assets) may
        /// have mutated <c>project.Assets</c> — the captured <see cref="ReImportApplyResult.Backup"/>
        /// is the rollback path (the glue re-applies it via <c>PreImportBackupCodec.Restore</c> /
        /// MainWindow's <c>RestorePreImportState</c>).
        /// </summary>
        AbortedCompileGate,

        /// <summary>
        /// Everything upstream succeeded but the in-memory write-back failed (or the
        /// targetFile guard fired before any step ran). The captured
        /// <see cref="ReImportApplyResult.Backup"/> remains available for undo.
        /// </summary>
        AbortedWrite,

        /// <summary>
        /// Full success: merged text and (optionally) staged assets are in the
        /// in-memory project. The backup zip (when a project path was supplied) is
        /// on disk; the post-merge snapshot is recorded IN MEMORY (the project's
        /// <c>ExtraMetadata</c> — <c>xtra/lsbimport.json</c> / <c>xtra/lsbimport-base.xenon</c>),
        /// not on disk. Saving to disk is TrustySave's job (spec D6 step 4).
        /// </summary>
        Applied,

        /// <summary>
        /// Full success AFTER the user overrode a blocking compile gate: the
        /// <see cref="ReImportApplyResult.Gate"/> blocked, the caller's
        /// <c>confirmOverride</c> callback returned <c>true</c>, and the SAME run
        /// continued to the write + snapshot steps (no re-run — re-running would
        /// re-capture the backup AFTER the asset mutation and re-hit the
        /// duplicate-asset guard). <see cref="ReImportApplyResult.Errors"/> stays
        /// empty (the contract: empty iff the run succeeded); the blocking
        /// diagnostics the user accepted remain in
        /// <see cref="ReImportApplyResult.Gate"/>.Blocking, and a note is added to
        /// <see cref="ReImportApplyResult.Warnings"/>. The captured
        /// <see cref="ReImportApplyResult.Backup"/> is the undo path either way.
        /// </summary>
        AppliedGateOverridden,
    }

    /// <summary>
    /// Result of <see cref="ReImportApply.ApplyAsync"/>: the end-to-end
    /// merge → backup → asset-apply → gate → write → snapshot pipeline (spec D6,
    /// R8, R9). Non-blocking degradation is reported in <see cref="Warnings"/>;
    /// only blocking failures land in <see cref="Errors"/>.
    /// </summary>
    public class ReImportApplyResult
    {
        /// <summary>
        /// Terminal status of the run.
        /// </summary>
        public ReImportApplyStatus Status { get; set; } = ReImportApplyStatus.NotRun;

        /// <summary>
        /// <c>true</c> iff <see cref="Status"/> is <see cref="ReImportApplyStatus.Applied"/>
        /// or <see cref="ReImportApplyStatus.AppliedGateOverridden"/> (a gate block the
        /// user explicitly overrode is still a successful apply — the user fixes the
        /// remaining issues manually).
        /// </summary>
        public bool Succeeded => Status == ReImportApplyStatus.Applied
            || Status == ReImportApplyStatus.AppliedGateOverridden;

        /// <summary>
        /// Blocking failures, verbatim from the failing step. Always non-empty when
        /// <see cref="Succeeded"/> is false, always empty when it is true.
        /// </summary>
        public List<string> Errors { get; set; } = new List<string>();

        /// <summary>
        /// Non-blocking issues: asset-apply degradations (spec R8), a missing
        /// backup zip, snapshot failures, and similar. Never affects
        /// <see cref="Succeeded"/>. Carries the gate-override note when
        /// <see cref="Status"/> is <see cref="ReImportApplyStatus.AppliedGateOverridden"/>
        /// (the blocking diagnostics themselves stay in <see cref="Gate"/>.Blocking).
        /// </summary>
        public List<string> Warnings { get; set; } = new List<string>();

        /// <summary>
        /// Merge step output; <c>null</c> when the merge never ran (null report).
        /// </summary>
        public MergeResult Merge { get; set; }

        /// <summary>
        /// The captured pre-import backup. Non-null whenever a backup was
        /// attempted; the SlideCreater glue stores this as the undo path
        /// (<c>_lastPreImportBackup</c>) before the gate runs.
        /// </summary>
        public PreImportBackup Backup { get; set; }

        /// <summary>
        /// Backup zip write result. Non-null whenever a backup was captured: a real
        /// <see cref="PreImportBackupWriteResult"/> when a project path was supplied
        /// (see <see cref="PreImportBackupWriteResult.Succeeded"/> /
        /// <see cref="PreImportBackupWriteResult.Path"/>), or a synthesized
        /// <c>{Succeeded = true, Path = ""}</c> for an unsaved project (zip skipped —
        /// the in-memory backup is the undo path; see <see cref="Warnings"/>).
        /// <c>null</c> only when no backup was captured at all.
        /// </summary>
        public PreImportBackupWriteResult BackupZip { get; set; }

        /// <summary>
        /// Compile-gate outcome. <c>null</c> when the gate never ran; when it ran
        /// and blocked, <see cref="CompileGateResult.Blocking"/> carries the verbatim
        /// compiler errors (spec D6 step 5).
        /// </summary>
        public CompileGateResult Gate { get; set; }

        /// <summary>
        /// In-memory write-back outcome. <c>null</c> when the write never ran. When the write
        /// ran, this is the MAIN file's per-file entry (the single-file contract, unchanged —
        /// <see cref="ProjectWriteResult.Target"/> normalized exactly as the old single-target
        /// write); the whole batch lives in <see cref="WriteBatch"/>.
        /// </summary>
        public ProjectWriteResult Write { get; set; }

        /// <summary>
        /// The whole-file-set write outcome (reimport-multifile.plan.md D6): one entry per
        /// file written (main + aux, in Ordinal key order), the aux files actually removed
        /// from <c>ExtraSourceFiles</c> (<see cref="ProjectBatchWriteResult.Deleted"/>), and
        /// the aggregate <see cref="ProjectBatchWriteResult.Succeeded"/> /
        /// <see cref="ProjectBatchWriteResult.Errors"/>. <c>null</c> when the write never ran.
        /// </summary>
        public ProjectBatchWriteResult WriteBatch { get; set; }

        /// <summary>
        /// Per-asset apply outcome. <c>null</c> when no assets were applied.
        /// Per-asset errors are degradations (spec R8) and surface in
        /// <see cref="Warnings"/>, never in <see cref="Errors"/>.
        /// </summary>
        public AssetApplyResult Assets { get; set; }

        /// <summary>
        /// Post-merge snapshot outcome. <c>null</c> when the snapshot step was
        /// never reached; a failed snapshot is a warning, not a failure (spec R9
        /// step 6: "degrade: report, never fail").
        /// </summary>
        public PostMergeSnapshotResult Snapshot { get; set; }
    }

    /// <summary>
    /// UI-free apply orchestrator for the re-import flow (spec D6, work item W5.5).
    /// Takes an accepted <see cref="ReImportDiffReport"/> and drives the full
    /// apply pipeline against the in-memory <see cref="Xenon.SlideAssembly.Project"/>.
    ///
    /// <para>
    /// Sequence (load-bearing):
    /// </para>
    /// <list type="number">
    /// <item>Merge — <see cref="MergeRunner.Merge"/> builds the merged source text.</item>
    /// <item>Backup — <see cref="PreImportBackupCodec.Capture"/> snapshots the
    /// pre-apply state (in-memory) and writes the zip to
    /// <c>{projectFilePath}.prereimport-backup.zip</c> when a path is supplied.
    /// Capture MUST run before asset apply because the zip carries the
    /// replaced-asset BYTES, which <see cref="AssetApplier"/> overwrites in place.</item>
    /// <item>Asset apply — <see cref="AssetApplier.Apply"/> mutates the live project's
    /// asset store (degradation per spec R8, never aborts). Applied BEFORE the gate
    /// because the gate candidate clones the live project's assets; assets applied
    /// after the gate would be missing from the gated build.</item>
    /// <item>Gate — <see cref="CompileGate.RunAsync"/> compiles a fresh candidate carrying
    /// the whole file set (the main file + applied aux files, decided deletions applied) + the
    /// applied assets; blocks on Error diagnostics (the live project is not mutated by the gate;
    /// the captured backup is the rollback path, R9). A block is
    /// fatal UNLESS the caller's <c>confirmOverride</c> callback (see
    /// <see cref="ApplyAsync"/>) returns <c>true</c> — then the SAME run continues to the
    /// write step and the result is <see cref="ReImportApplyStatus.AppliedGateOverridden"/>
    /// (never a re-run: a re-run would re-capture the backup AFTER the asset mutation and
    /// re-hit the duplicate-asset guard).</item>
    /// <item>Write — <see cref="ProjectWriter.WriteBatch"/> writes the whole file set into
    /// the in-memory project — main + applied aux files (REPLACE semantics), decided deletions
    /// removed, unchanged files skipped (reimport-multifile.plan.md D6; a single-file apply is
    /// byte-identical to the old single-target write).</item>
    /// <item>Snapshot — <see cref="PostMergeSnapshot.Write"/> records the post-merge
    /// state (degrades to a warning on failure).</item>
    /// </list>
    /// </summary>
    public static class ReImportApply
    {
        /// <summary>
        /// Runs the full apply pipeline. Never throws: every failure is captured in
        /// the returned <see cref="ReImportApplyResult"/>.
        /// </summary>
        /// <param name="project">
        /// The in-memory project to apply into. May be null — in that case the
        /// result is <see cref="ReImportApplyStatus.NotRun"/> and no step ran.
        /// </param>
        /// <param name="report">
        /// The accepted diff report (from the Phase-1 re-import scan). May be null —
        /// in that case the result is <see cref="ReImportApplyStatus.AbortedMerge"/>.
        /// </param>
        /// <param name="targetFile">
        /// The AUTHORITATIVE MAIN WRITE KEY: the merge's main text is gated and written under
        /// this file — <see cref="ReImportTargets.MainFile"/> for the main .xenon body, or an
        /// extra-source key (e.g. a hymn .xenon) from <c>Project.ExtraSourceFiles</c>. In a
        /// multi-file apply (reimport-multifile.plan.md D6) the merge's aux files are
        /// additionally gated and written under their own names, with its deletions applied.
        /// Null/blank is treated as a blocking guard failure
        /// (<see cref="ReImportApplyStatus.AbortedWrite"/>).
        /// </param>
        /// <param name="appVersion">
        /// The SlideCreater version string recorded in the post-merge snapshot
        /// header (spec R9). May be null/blank — the snapshot records it as empty.
        /// </param>
        /// <param name="projectFilePath">
        /// Optional on-disk project path. Used ONLY to derive the backup zip path
        /// (<c>projectFilePath + ".prereimport-backup.zip"</c>); null/blank means
        /// "unsaved project" — the zip write is skipped and a warning is raised
        /// (the in-memory backup still serves the undo path). Never read or written.
        /// </param>
        /// <param name="progress">
        /// Optional progress callback forwarded to the gate (0–100).
        /// </param>
        /// <param name="confirmOverride">
        /// Optional gate-override callback. Consulted ONLY when the gate blocked
        /// (a null gate, or a gate with a non-empty <c>Blocking</c> list): the caller
        /// is given the blocking <see cref="CompileGateResult"/> and may ask the user
        /// whether to force the apply anyway (the user fixes the remaining issues
        /// manually). Return <c>true</c> to continue THIS run to the write + snapshot
        /// steps (<see cref="ReImportApplyStatus.AppliedGateOverridden"/>);
        /// <c>null</c>, <c>false</c>, or a throwing callback all abort with
        /// <see cref="ReImportApplyStatus.AbortedCompileGate"/> exactly as before
        /// (the callback never throws across the engine boundary). When the gate
        /// passes, the callback is not consulted at all.
        /// </param>
        /// <returns>
        /// A fully populated <see cref="ReImportApplyResult"/>; never null.
        /// </returns>
        public static async Task<ReImportApplyResult> ApplyAsync(
            Xenon.SlideAssembly.Project project,
            ReImportDiffReport report,
            string targetFile,
            string appVersion,
            string projectFilePath = null,
            IProgress<int> progress = null,
            Func<CompileGateResult, bool> confirmOverride = null)
        {
            var result = new ReImportApplyResult();

            // ── Guard: project must be present ────────────────────────────────
            if (project == null)
            {
                result.Status = ReImportApplyStatus.NotRun;
                result.Errors.Add("project is null");
                return result;
            }

            // ── Guard: report must be present ──────────────────────────────────
            if (report == null)
            {
                result.Status = ReImportApplyStatus.AbortedMerge;
                result.Errors.Add("report is null");
                return result;
            }

            // ── Guard: targetFile must be non-blank ────────────────────────────
            if (string.IsNullOrWhiteSpace(targetFile))
            {
                result.Status = ReImportApplyStatus.AbortedWrite;
                result.Errors.Add("targetFile is null or blank");
                return result;
            }

            // ── Step 1: Merge ─────────────────────────────────────────────────
            MergeResult merge;
            try
            {
                merge = MergeRunner.Merge(report);
            }
            catch (Exception ex)
            {
                // MergeRunner.Merge is contractually never-throw, but we guard
                // defensively so the "never throws" contract holds end-to-end.
                result.Status = ReImportApplyStatus.AbortedMerge;
                result.Errors.Add("merge threw: " + ex.Message);
                return result;
            }

            result.Merge = merge;

            if (merge == null || !merge.Succeeded)
            {
                result.Status = ReImportApplyStatus.AbortedMerge;
                if (merge != null && merge.Errors != null)
                    result.Errors.AddRange(merge.Errors);
                else
                    result.Errors.Add("merge returned null or failed");
                return result;
            }

            // ── Step 2: Backup ────────────────────────────────────────────────
            PreImportBackup backup;
            try
            {
                backup = PreImportBackupCodec.Capture(project, targetFile);
            }
            catch (Exception ex)
            {
                // Capture threw — we cannot proceed without a recoverable
                // pre-image (spec R9).
                result.Status = ReImportApplyStatus.AbortedBackup;
                result.Errors.Add("backup capture threw: " + ex.Message);
                return result;
            }

            result.Backup = backup;

            if (backup == null)
            {
                result.Status = ReImportApplyStatus.AbortedBackup;
                result.Errors.Add("backup capture returned null");
                return result;
            }

            // ── Step 2b: Backup zip (degradation — warn, never fail) ─────────
            if (!string.IsNullOrWhiteSpace(projectFilePath))
            {
                try
                {
                    var zipPath = PreImportBackupCodec.BackupPathFor(projectFilePath);
                    var zipResult = PreImportBackupCodec.WriteToZip(backup, zipPath);
                    result.BackupZip = zipResult;

                    if (zipResult == null || !zipResult.Succeeded)
                    {
                        var msg = zipResult != null
                            ? string.Join("; ", zipResult.Errors ?? new List<string>())
                            : "WriteToZip returned null";
                        result.Warnings.Add("backup zip write failed: " + msg);
                    }
                }
                catch (Exception ex)
                {
                    // WriteToZip is contractually never-throw; guard anyway.
                    result.Warnings.Add("backup zip write threw: " + ex.Message);
                }
            }
            else
            {
                // Unsaved project: no zip, but the in-memory backup is the undo path.
                result.BackupZip = new PreImportBackupWriteResult { Succeeded = true, Path = "" };
                result.Warnings.Add("project is unsaved; backup zip skipped (in-memory backup retained)");
            }

            // ── Step 3: Asset apply (degradation per spec R8 — never aborts) ──
            var staged = report.Result != null ? report.Result.StagedAssets : null;
            var assetsResult = AssetApplier.Apply(project, report.Assets, staged);
            result.Assets = assetsResult;

            if (assetsResult != null && !assetsResult.Succeeded)
            {
                if (assetsResult.Errors != null)
                {
                    foreach (var e in assetsResult.Errors)
                        result.Warnings.Add("asset: " + e);
                }
            }

            // ── Step 4: Gate ──────────────────────────────────────────────────
            // Whole-file-set gate (reimport-multifile.plan.md D6): the candidate is the EXACT
            // post-write state — the main file under this apply's authoritative write key
            // (targetFile — the old single-target contract), every aux file the merge
            // materialized under its own name, and the merge's deletions applied. A single-file
            // apply (no aux entries, no deletions) is EXACTLY the old single-target candidate,
            // so the single-file gate behavior is unchanged.
            var mergedFiles = new Dictionary<string, string>(StringComparer.Ordinal);
            mergedFiles[targetFile] = merge.MergedText;
            if (merge.MergedFiles != null)
            {
                foreach (KeyValuePair<string, string> file in merge.MergedFiles)
                {
                    // The main entry is already mapped onto the authoritative write key above;
                    // everything else is an aux file the apply writes (plan §D6.1).
                    if (ReImportTargets.IsMain(file.Key)
                        || string.Equals(file.Key, targetFile, StringComparison.Ordinal))
                    {
                        continue;
                    }

                    mergedFiles[file.Key] = file.Value ?? "";
                }
            }

            CompileGateResult gate;
            try
            {
                gate = await CompileGate.RunAsync(project, mergedFiles, merge.DeletedFiles, progress).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                result.Status = ReImportApplyStatus.AbortedCompileGate;
                result.Errors.Add("gate threw: " + ex.Message);
                return result;
            }

            result.Gate = gate;

            // The gate blocked (or never ran): consult the optional override callback — a
            // true answer continues THIS run (NOT a re-run: re-running would re-capture the
            // backup AFTER the asset mutation and re-hit the duplicate-asset guard); null,
            // false or a throwing callback aborts exactly as before.
            bool gateBlockedOverridden = false;
            if (gate == null || !gate.Passed)
            {
                bool overrideAccepted = false;
                if (gate != null && confirmOverride != null)
                {
                    try
                    {
                        overrideAccepted = confirmOverride(gate);
                    }
                    catch (Exception ex)
                    {
                        // A callback fault is a "no override", never a throw (house style:
                        // the orchestrator's never-throw contract holds end-to-end).
                        result.Warnings.Add("override callback threw; treated as no override: " + ex.Message);
                    }
                }

                if (!overrideAccepted)
                {
                    result.Status = ReImportApplyStatus.AbortedCompileGate;
                    if (gate != null && gate.Blocking != null)
                    {
                        foreach (var m in gate.Blocking)
                        {
                            // One human-readable line per blocking diagnostic: name + message,
                            // with the position/generator detail appended when present.
                            var line = (m.Name ?? "") + ": " + (m.Message ?? "");
                            if (!string.IsNullOrWhiteSpace(m.Detail))
                                line += " — " + m.Detail;
                            result.Errors.Add(line);
                        }
                    }
                    else
                    {
                        result.Errors.Add("gate returned null or failed");
                    }
                    return result;
                }

                // Override accepted: the blocking diagnostics stay in result.Gate.Blocking
                // (the result window renders them verbatim), a note lands in Warnings, and
                // the SAME run continues to the write step — the captured backup (OLD asset
                // bytes, captured pre-asset-apply) remains the undo path either way.
                gateBlockedOverridden = true;
                result.Warnings.Add("compile gate blocked (" + gate.Blocking.Count + " blocking diagnostic" +
                    (gate.Blocking.Count == 1 ? "" : "s") + "); the apply proceeded by user override — fix the listed diagnostics manually");
            }

            // ── Step 5: Write ─────────────────────────────────────────────────
            // Whole-file-set write (reimport-multifile.plan.md D6): the main file under the
            // authoritative write key, every applied aux file under its own name (REPLACE
            // semantics, the same string reference), decided deletions removed, and files
            // whose merged text equals the project's current text SKIPPED (never written —
            // the byte-exactness rail). A single-file apply is byte-identical to the old
            // single-target ProjectWriter.Write (main write: same guard, same replacement).
            ProjectBatchWriteResult batch;
            try
            {
                batch = ProjectWriter.WriteBatch(project, mergedFiles, merge.DeletedFiles);
            }
            catch (Exception ex)
            {
                result.Status = ReImportApplyStatus.AbortedWrite;
                result.Errors.Add("write threw: " + ex.Message);
                return result;
            }

            result.WriteBatch = batch;

            // The single-file contract surface: the MAIN file's per-file entry (its Target is
            // normalized to ReImportTargets.MainFile exactly as the old single-target write).
            string mainTarget = ReImportTargets.IsMain(targetFile) ? ReImportTargets.MainFile : targetFile;
            if (batch != null && batch.Files != null)
            {
                foreach (ProjectWriteResult file in batch.Files)
                {
                    if (file != null && string.Equals(file.Target, mainTarget, StringComparison.Ordinal))
                    {
                        result.Write = file;
                        break;
                    }
                }
            }

            if (batch == null || !batch.Succeeded)
            {
                result.Status = ReImportApplyStatus.AbortedWrite;
                if (batch != null && batch.Errors != null)
                    result.Errors.AddRange(batch.Errors);
                else
                    result.Errors.Add("write returned null or failed");
                return result;
            }

            // ── Step 6: Snapshot (degradation — warn, never fail) ─────────────
            PostMergeSnapshotResult snap;
            try
            {
                snap = PostMergeSnapshot.Write(project, merge, report.Result, targetFile, appVersion);
            }
            catch (Exception ex)
            {
                result.Warnings.Add("snapshot threw: " + ex.Message);
                snap = null;
            }

            result.Snapshot = snap;

            if (snap != null && !snap.Succeeded)
            {
                if (snap.Errors != null)
                {
                    foreach (var e in snap.Errors)
                        result.Warnings.Add("snapshot: " + e);
                }
                else
                {
                    result.Warnings.Add("snapshot failed");
                }
            }

            // ── Done ──────────────────────────────────────────────────────────
            result.Status = gateBlockedOverridden
                ? ReImportApplyStatus.AppliedGateOverridden
                : ReImportApplyStatus.Applied;
            return result;
        }
    }
}
