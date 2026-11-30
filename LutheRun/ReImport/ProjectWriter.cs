using System;
using System.Collections.Generic;

using Xenon.SlideAssembly;

namespace LutheRun.ReImport
{
    /// <summary>
    /// The outcome of one re-import write (plan §D6.5 step 5). This class is never the source
    /// of an exception: every failure mode is a populated <see cref="Errors"/> list with
    /// <see cref="Succeeded"/> = false and NO mutation of the project (house style, plan §3 —
    /// cf. <see cref="MergeResult"/> and <see cref="CompileGateResult"/>).
    /// </summary>
    public class ProjectWriteResult
    {
        /// <summary>True when the merged text was written into the project (main or extra file).</summary>
        public bool Succeeded { get; set; }

        /// <summary>
        /// The file the write targeted: <see cref="ReImportTargets.MainFile"/> for the main file
        /// (the app's canonical name), or the ExtraSourceFiles key exactly as given.
        /// </summary>
        public string Target { get; set; } = "";

        /// <summary>
        /// The target file's text BEFORE this write — the input to W4.3's pre-merge backup
        /// (plan §D6.5 step 4: "capture a pre-merge backup (target file text + …) … just before
        /// applying"). "" when the target did not previously exist (a new extra file) or the
        /// write failed before capture.
        /// </summary>
        public string PreviousText { get; set; } = "";

        /// <summary>
        /// True when the write created a previously absent ExtraSourceFiles entry. Main writes
        /// are never "new" (SourceCode always exists); a false value on a successful extra write
        /// means an existing entry was REPLACED (the W4.2 replace semantics).
        /// </summary>
        public bool CreatedNewFile { get; set; }

        /// <summary>
        /// True when the batch write path (reimport-multifile.plan.md D6) skipped the file
        /// because its merged text equals the project's CURRENT text — only files whose
        /// outcome differs from CURRENT are written, so unchanged files are never touched
        /// (plan §D6: "only files whose outcome differs from CURRENT are written").
        /// <see cref="Succeeded"/> is still true: the file is in the post-write state either way.
        /// Always false for the single-file <see cref="ProjectWriter.Write"/> path (it always
        /// writes, preserving its byte-identical behavior).
        /// </summary>
        public bool SkippedUnchanged { get; set; }

        /// <summary>Errors that prevented the write (surface, never throw — plan §D4.5 style).</summary>
        public List<string> Errors { get; set; } = new List<string>();

        /// <summary>Non-fatal notes the UI may surface (kept for DTO symmetry with <see cref="MergeResult"/>).</summary>
        public List<string> Warnings { get; set; } = new List<string>();
    }

    /// <summary>
    /// The outcome of a WHOLE-FILE-SET re-import write (reimport-multifile.plan.md D6 — the
    /// multi-file generalization of <see cref="ProjectWriteResult"/>). Aggregate
    /// <see cref="Succeeded"/>/<see cref="Errors"/> plus one <see cref="ProjectWriteResult"/>
    /// PER WRITTEN FILE (<see cref="Files"/> — each carries its own <see cref="ProjectWriteResult.PreviousText"/>,
    /// so W4.3's backup and the UI's per-file summary both work) and the names actually
    /// removed from <c>ExtraSourceFiles</c> (<see cref="Deleted"/>). Same never-throw contract:
    /// a failed batch is a populated result with <see cref="Succeeded"/> = false.
    /// </summary>
    public class ProjectBatchWriteResult
    {
        /// <summary>True when every requested write and deletion was applied (or skipped as unchanged).</summary>
        public bool Succeeded { get; set; }

        /// <summary>Errors that prevented the batch (or part of it) from being applied (surface, never throw).</summary>
        public List<string> Errors { get; set; } = new List<string>();

        /// <summary>
        /// One result PER FILE in <paramref name="mergedFiles"/> (the batch entry point's input),
        /// in Ordinal key order — the main file under <see cref="ReImportTargets.MainFile"/>
        /// and each aux file under its own key. A file whose merged text equals the project's
        /// current text is <see cref="ProjectWriteResult.SkippedUnchanged"/> (not written).
        /// </summary>
        public List<ProjectWriteResult> Files { get; set; } = new List<ProjectWriteResult>();

        /// <summary>
        /// The ExtraSourceFiles keys actually REMOVED by the batch (a key that was already
        /// absent is not listed — nothing was deleted). The main file is never deletable.
        /// </summary>
        public List<string> Deleted { get; set; } = new List<string>();
    }

    /// <summary>
    /// The re-import write path (feature-implementation-plan.md §D6.5 step 5; work item W4.2) —
    /// the UI-free function that applies a merged text to the live <see cref="Project"/>.
    /// <para>
    /// Replace semantics: the merged text REPLACES the target file's current content — main
    /// target → <c>project.SourceCode</c>; extra target → <c>project.ExtraSourceFiles[key]</c>,
    /// creating the entry when it is absent (<see cref="ProjectWriteResult.CreatedNewFile"/>).
    /// This is deliberately NOT the skip-if-exists <c>AddXenonFileToProj</c>
    /// (SlideCreater\MainWindow.xaml.cs:2433): that guard exists so "Add New Xenon File" does not
    /// clobber an existing file, and reusing it here would silently no-op the re-import on any
    /// target that already exists (plan §D6.5 step 5: "new code path that replaces existing
    /// entries — do not reuse the skip-if-exists AddXenonFileToProj").
    /// </para>
    /// <para>
    /// The write is a plain in-memory assignment of the SAME string reference the caller passed
    /// (no copy — the byte-exactness the merge built is preserved, and the reference identity is
    /// asserted by the tests); persistence to disk is TrustySave's job on save. The app's
    /// bookkeeping the engine must not own (plan :472 "SlideCreater glue") is added by
    /// SlideCreater\MainWindow's <c>ApplyReImportToProject</c>: <c>MarkDirty()</c> +
    /// <c>RefreshAllTextViews()</c>.
    /// </para>
    /// <para>
    /// Never throws: bad input (null project, empty text, a null <c>ExtraSourceFiles</c>) degrades
    /// to a failed <see cref="ProjectWriteResult"/> with NO mutation — the project is left
    /// byte-identical, so a failed write is safe to retry or roll back (plan §D6.5 step 4).
    /// </para>
    /// <para>
    /// Whole-file-set (reimport-multifile.plan.md D6): <see cref="WriteBatch"/> applies a
    /// multi-file apply — every merged file written (REPLACE semantics, the same reference),
    /// every decided deletion removed — and skips files whose merged text equals the project's
    /// current text (only files whose outcome differs from CURRENT are written, so unchanged
    /// files keep their existing string reference — the byte-exactness rail).
    /// </para>
    /// </summary>
    public static class ProjectWriter
    {
        /// <summary>
        /// Writes <paramref name="mergedText"/> to <paramref name="targetFile"/> (the main file
        /// when null/blank or "main.xenon" — <see cref="ReImportTargets"/> — otherwise an
        /// ExtraSourceFiles key), REPLACING the target's current content.
        /// Never throws — see <see cref="ProjectWriteResult"/>.
        /// </summary>
        public static ProjectWriteResult Write(Project project, string targetFile, string mergedText)
        {
            var result = new ProjectWriteResult
            {
                Target = ReImportTargets.IsMain(targetFile) ? ReImportTargets.MainFile : (targetFile ?? ""),
            };

            // --- Input guards (never throw — the apply flow reads Succeeded, not exceptions). ---
            if (project == null)
            {
                result.Errors.Add(
                    "no project to write into — the live project is missing (plan §D6.5 step 5); nothing was written");
                return result;
            }

            if (string.IsNullOrWhiteSpace(mergedText))
            {
                result.Errors.Add(
                    "empty merged text — there is nothing to write (plan §D6.5 step 5; the compile gate rejects this too, G7); nothing was written");
                return result;
            }

            try
            {
                if (ReImportTargets.IsMain(targetFile))
                {
                    // Main target: replace SourceCode verbatim (the same reference — byte-exact).
                    result.PreviousText = project.SourceCode ?? "";
                    project.SourceCode = mergedText;
                }
                else
                {
                    // Extra target: replace ExtraSourceFiles[key] — creating the entry when absent.
                    if (project.ExtraSourceFiles == null)
                    {
                        // A null ExtraSourceFiles is an inconsistent project state: TrustySave always
                        // initializes it (Xenon\SaveLoad\TrustySave.cs:71) and the Project ctor's
                        // property initializer does too (Project.cs:36). Failing cleanly (and
                        // surfacing the state) beats silently inventing a dictionary the app's save
                        // path (TrustySave.cs:563) would then iterate.
                        result.Errors.Add(
                            targetFile + ": project.ExtraSourceFiles is null — an inconsistent project state " +
                            "(TrustySave always initializes it, Xenon\\SaveLoad\\TrustySave.cs:71); nothing was written");
                        return result;
                    }

                    bool exists = project.ExtraSourceFiles.ContainsKey(targetFile);
                    result.PreviousText = exists ? (project.ExtraSourceFiles[targetFile] ?? "") : "";
                    result.CreatedNewFile = !exists;
                    project.ExtraSourceFiles[targetFile] = mergedText;
                }

                result.Succeeded = true;
            }
            catch (Exception ex)
            {
                // The assignments are plain POCO writes (they cannot realistically throw), but the
                // never-throw contract holds regardless: any escape becomes a failed result, not
                // an exception across the engine boundary (cf. CompileGate's compile-path catch).
                result.Errors.Add(
                    result.Target + ": the write failed with " + ex.GetType().Name + " — " + ex.Message);
            }

            return result;
        }

        /// <summary>
        /// Applies a WHOLE-FILE-SET apply (reimport-multifile.plan.md D6) to the live
        /// <see cref="Project"/>: <paramref name="mergedFiles"/> maps every file the apply writes
        /// to its merged text (the main file under a key that is null/blank or exactly
        /// "main.xenon" — <see cref="ReImportTargets"/> → <c>SourceCode</c>; each aux file under
        /// its <c>ExtraSourceFiles</c> key, REPLACE semantics) and <paramref name="deletedFiles"/>
        /// names the <c>ExtraSourceFiles</c> keys to REMOVE (the main file is never deletable —
        /// a main key is ignored).
        /// <para>
        /// Skip-if-unchanged (plan §D6: "only files whose outcome differs from CURRENT are
        /// written"): a file whose merged text equals the project's current text for that file
        /// is NOT written — its result carries
        /// <see cref="ProjectWriteResult.SkippedUnchanged"/> = true, and the file's
        /// <c>SourceCode</c>/<c>ExtraSourceFiles</c> entry keeps its EXISTING string reference
        /// (byte-identical, no copy, no reference churn). An empty aux text IS a legal write
        /// (the user emptied the file) — unlike the single-file <see cref="Write"/> guard, which
        /// exists to protect the main file (the compile gate blocks an empty main text anyway,
        /// G7).
        /// </para>
        /// <para>
        /// Never throws — see <see cref="ProjectBatchWriteResult"/>. A batch-level guard failure
        /// (null project, a null <c>ExtraSourceFiles</c> while a non-main file is written or a
        /// key deleted) writes NOTHING; a per-file failure aborts the remainder but leaves the
        /// files already written (rollback is the backup's job, plan §D6.5 step 4).
        /// </para>
        /// </summary>
        public static ProjectBatchWriteResult WriteBatch(
            Project project,
            IReadOnlyDictionary<string, string> mergedFiles,
            IEnumerable<string> deletedFiles)
        {
            var batch = new ProjectBatchWriteResult();

            // --- Input guards (never throw — the apply flow reads Succeeded, not exceptions). ---
            if (project == null)
            {
                batch.Errors.Add(
                    "no project to write into — the live project is missing (plan §D6.5 step 5); nothing was written");
                return batch;
            }

            if (mergedFiles == null)
            {
                mergedFiles = new Dictionary<string, string>(StringComparer.Ordinal);
            }

            // Deterministic order (the input dictionary's order is unspecified): Ordinal keys.
            var ordered = new List<KeyValuePair<string, string>>(mergedFiles.Count);
            foreach (KeyValuePair<string, string> entry in mergedFiles)
            {
                ordered.Add(entry);
            }
            ordered.Sort((a, b) => string.CompareOrdinal(a.Key, b.Key));

            bool touchesExtras = false;
            foreach (KeyValuePair<string, string> entry in ordered)
            {
                if (!ReImportTargets.IsMain(entry.Key))
                {
                    touchesExtras = true;
                    break;
                }
            }

            if (deletedFiles != null)
            {
                foreach (string name in deletedFiles)
                {
                    if (!string.IsNullOrEmpty(name) && !ReImportTargets.IsMain(name))
                    {
                        touchesExtras = true;
                        break;
                    }
                }
            }

            if (touchesExtras && project.ExtraSourceFiles == null)
            {
                // The single-file guard, generalized: a null ExtraSourceFiles is an inconsistent
                // project state (TrustySave always initializes it, Xenon\SaveLoad\TrustySave.cs:71
                // and Project.cs:36) — fail cleanly instead of silently inventing a dictionary
                // the app's save path (TrustySave.cs:563) would then iterate.
                batch.Errors.Add(
                    "batch: project.ExtraSourceFiles is null — an inconsistent project state " +
                    "(TrustySave always initializes it, Xenon\\SaveLoad\\TrustySave.cs:71); nothing was written");
                return batch;
            }

            bool aborted = false;
            foreach (KeyValuePair<string, string> entry in ordered)
            {
                bool isMain = ReImportTargets.IsMain(entry.Key);
                string target = isMain ? ReImportTargets.MainFile : entry.Key;
                string newText = entry.Value ?? "";

                // The single-file guard, generalized for the main file only: an empty main text
                // is the G7 case the compile gate already blocks; failing here (and writing
                // NOTHING in the batch) mirrors the single-file contract. An empty AUX text is
                // a legal write — the merge materialized it deliberately (plan §D6.1).
                if (isMain && string.IsNullOrWhiteSpace(newText))
                {
                    batch.Errors.Add(
                        target + ": empty merged text — there is nothing to write (plan §D6.5 step 5; the compile gate rejects this too, G7); nothing was written");
                    batch.Succeeded = false;
                    aborted = true;
                    break;
                }

                string current = isMain
                    ? (project.SourceCode ?? "")
                    : (project.ExtraSourceFiles != null && project.ExtraSourceFiles.TryGetValue(entry.Key, out string existing)
                        ? (existing ?? "")
                        : "");

                var file = new ProjectWriteResult
                {
                    Target = target,
                    PreviousText = current,
                };
                batch.Files.Add(file);

                try
                {
                    if (newText == current)
                    {
                        // Skip-if-unchanged (plan §D6): the file is already in its post-write
                        // state — leave its existing string reference in place (no copy, no
                        // reference churn). Recorded as a success: the outcome is identical.
                        file.SkippedUnchanged = true;
                        file.Succeeded = true;
                        continue;
                    }

                    if (isMain)
                    {
                        project.SourceCode = newText; // same reference — byte-exact (Write semantics)
                    }
                    else
                    {
                        // Replace semantics (Write): capture existence BEFORE the assignment.
                        file.CreatedNewFile = !project.ExtraSourceFiles.ContainsKey(entry.Key);
                        project.ExtraSourceFiles[entry.Key] = newText;
                    }

                    file.Succeeded = true;
                }
                catch (Exception ex)
                {
                    // The assignments are plain POCO writes (they cannot realistically throw), but
                    // the never-throw contract holds regardless: any escape becomes a failed
                    // result, not an exception across the engine boundary (cf. Write's catch).
                    file.Succeeded = false;
                    file.Errors.Add(
                        target + ": the write failed with " + ex.GetType().Name + " — " + ex.Message);
                    batch.Errors.Add(file.Errors[0]);
                    aborted = true;
                    break;
                }
            }

            if (aborted)
            {
                batch.Succeeded = false;
                return batch;
            }

            // --- Deletions (after the writes — the merge materializes each aux entry exactly
            //     once, so a name is never both written and deleted). ---
            var seen = new HashSet<string>(StringComparer.Ordinal);
            if (deletedFiles != null)
            {
                foreach (string name in deletedFiles)
                {
                    if (string.IsNullOrEmpty(name) || !seen.Add(name))
                    {
                        continue;
                    }

                    if (ReImportTargets.IsMain(name))
                    {
                        continue; // the main file is never deletable (plan §D6.5)
                    }

                    if (project.ExtraSourceFiles != null && project.ExtraSourceFiles.Remove(name))
                    {
                        batch.Deleted.Add(name);
                    }
                }
            }

            batch.Succeeded = true;
            return batch;
        }
    }
}
