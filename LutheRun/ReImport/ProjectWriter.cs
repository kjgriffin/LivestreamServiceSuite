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

        /// <summary>Errors that prevented the write (surface, never throw — plan §D4.5 style).</summary>
        public List<string> Errors { get; set; } = new List<string>();

        /// <summary>Non-fatal notes the UI may surface (kept for DTO symmetry with <see cref="MergeResult"/>).</summary>
        public List<string> Warnings { get; set; } = new List<string>();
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
    }
}
