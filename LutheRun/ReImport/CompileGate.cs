using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

using Xenon.AssetManagment;
using Xenon.Compiler;
using Xenon.SlideAssembly;

namespace LutheRun.ReImport
{
    /// <summary>
    /// One compile diagnostic surfaced to the caller (plan §3: UI-free). The compiler's
    /// <see cref="XenonCompilerMessage"/> stays inside the compile call; this flat DTO is
    /// what crosses the engine boundary — no compiler types in the public surface.
    /// </summary>
    public class CompileGateMessage
    {
        /// <summary>The diagnostic's name (e.g. <c>Missing Asset</c>, <c>Manual Update Required for …</c>).</summary>
        public string Name { get; set; } = "";

        /// <summary>
        /// The diagnostic's level, spelled as the compiler's enum name
        /// (<c>Error</c> / <c>ManualIntervention</c> / <c>Warning</c> / …) — the raw value of
        /// <c>XenonCompilerMessage.Level</c>. The UI applies its own display spelling if desired.
        /// </summary>
        public string Level { get; set; } = "";

        /// <summary>The diagnostic's message text.</summary>
        public string Message { get; set; } = "";

        /// <summary>Position + generator + inner detail (the <see cref="XenonCompilerMessage"/> ToString parts the UI needs for its "why" column).</summary>
        public string Detail { get; set; } = "";
    }

    /// <summary>
    /// The outcome of the compile gate (plan §D6.3, G7) — the decision the write path (W4.2)
    /// acts on: <see cref="Passed"/> = <c>true</c> means the merged text may be written.
    /// This class is never the source of an exception; every failure mode is a populated
    /// <see cref="Blocking"/> list with <see cref="Passed"/> = <c>false</c>.
    /// </summary>
    public class CompileGateResult
    {
        /// <summary>
        /// True when the merge may be written (G7 pass): <see cref="CompilerSucceeded"/> is
        /// true AND <see cref="Blocking"/> is empty. The gate is deliberately stricter than
        /// the live app's success-flag check, so a Generate-stage "Missing Asset" error
        /// (R9) blocks even when the compiler's success flag stays true.
        /// </summary>
        public bool Passed { get; set; }

        /// <summary>The compiler's own success flag (<c>XenonCompiler.CompilerSucess</c>, via <c>XenonBuildService.CompileProjectAsync</c>).</summary>
        public bool CompilerSucceeded { get; set; }

        /// <summary>
        /// Blocking diagnostics — the merge must not be written. Non-empty when there is at
        /// least one Error-level diagnostic (whether or not <see cref="CompilerSucceeded"/>
        /// reflects it — see <see cref="CompileGate"/> on Generate-stage errors such as
        /// "Missing Asset") or when the gate could not run at all (bad input, a compile-path
        /// exception). The demoted pilot camera-preset "CCU Config doesn't contain" errors
        /// (see <see cref="CompileGate.IsExemptPilotPresetError"/>) are NOT blocking. Empty
        /// and <see cref="Passed"/> = <c>true</c> is the only green light.
        /// </summary>
        public List<CompileGateMessage> Blocking { get; set; } = new List<CompileGateMessage>();

        /// <summary>
        /// Non-blocking diagnostics the UI should surface (Message / Warning /
        /// <see cref="XenonCompilerMessageType.ManualIntervention">ManualIntervention</see>).
        /// The live app shows these in its error report and keeps rendering
        /// (SlideCreater\MainWindow.xaml.cs MessageVisiblity) — the gate mirrors that: they
        /// are reported, never blocking. Debug-level compiler chatter is dropped as noise.
        /// The demoted pilot camera-preset "CCU Config doesn't contain" errors (see
        /// <see cref="CompileGate.IsExemptPilotPresetError"/>) also land here even though the
        /// compiler reports them as Error — reported, never blocking.
        /// </summary>
        public List<CompileGateMessage> Warnings { get; set; } = new List<CompileGateMessage>();

        /// <summary>
        /// The number of slides the candidate compiled to — the W0.1 vacuous-pass guard: a
        /// real service text always generates slides, so a zero-slide "success" is a red
        /// flag the caller may want to surface.
        /// </summary>
        public int SlideCount { get; set; }
    }

    /// <summary>
    /// The compile-check gate (feature-implementation-plan.md §D6.3, G7; work item W4.4) —
    /// the UI-free function that runs the existing Xenon compile over the merged project
    /// text and decides whether the merge may be written (R9: "Mandatory compile-check gate
    /// before write; rollback = backup restore; no partial writes").
    /// <para>
    /// Faithfulness: the gate compiles a FRESH candidate <see cref="Project"/> carrying
    /// exactly what the write (plan §D6.5) would put in the project — the merged text in
    /// the target file (main <c>SourceCode</c> or <c>ExtraSourceFiles[targetFile]</c>), the
    /// live project's other source files, its assets, its layouts and its switcher config —
    /// so a compile error in <i>any</i> file of the post-write project (e.g. a macro
    /// referenced by a kept region, a missing asset, R9's example) blocks the write.
    /// </para>
    /// <para>
    /// Whole-file-set (reimport-multifile.plan.md D6): the multi-file
    /// <see cref="RunAsync(Project, IReadOnlyDictionary{string,string}, IEnumerable{string}, IProgress{int})"/>
    /// overload gates a multi-file apply — every merged file applied, every decided deletion
    /// removed — so CROSS-FILE consistency is enforced: deleting a panel file that the main
    /// file still references is a compile error in the candidate and blocks the whole apply
    /// (R9), and unchanged files are never re-checked against a stale state because the
    /// candidate is built from the live project.
    /// </para>
    /// <para>
    /// Isolation: <c>XenonCompiler.MultiCompile</c> mutates its project (slides, variables,
    /// config), so the live project is NEVER compiled — the candidate absorbs every
    /// mutation. Assets are cloned (the compile path reads them today; cloning keeps the
    /// gate mutation-free under any future compiler change). Layouts are shared by
    /// reference (complex object graph the compiler reads; the live app's own compile path
    /// shares it the same way).
    /// </para>
    /// <para>
    /// Gate semantics: block on <c>!success</c> (the live app's check,
    /// SlideCreater\MainWindow.xaml.cs:372) <i>or</i> on any Error-level diagnostic — with
    /// one deliberate exemption (see the pilot exemption below). The extra condition matters
    /// because the compiler's success flag is set from the COMPILE stage only —
    /// <c>MultiCompile</c> checks each file's <c>p.success</c> (XenonCompiler.cs:212)
    /// <i>before</i> <c>Generate</c> runs (XenonCompiler.cs:218), and a Generate-stage Error
    /// such as "Missing Asset" (XenonASTShapesImagesAndText.cs:182) is marshalled into
    /// <c>Messages</c> (XenonCompiler.cs:234) WITHOUT flipping the flag. A merged text that
    /// dropped or renamed an asset (R9) would otherwise pass the live-app-style check; the
    /// gate blocks it. <c>ManualIntervention</c> (the TrustySave <c>MANUAL_UPDATE</c>
    /// boilerplate) and Warning diagnostics are reported in
    /// <see cref="CompileGateResult.Warnings"/> and never block — the live app accepts the
    /// same text (W0.1 proves success stays <c>true</c> with the boilerplate).
    /// </para>
    /// <para>
    /// Pilot exemption: the three pilot camera-preset "CCU Config doesn't contain"
    /// diagnostics (<see cref="IsExemptPilotPresetError"/> — no client configured, preset
    /// missing, zoom preset missing) are Error-level but are demoted to
    /// <see cref="CompileGateResult.Warnings"/> instead of blocking. Services that use flight
    /// planning typically have no CCU file yet, so <c>CCPUConfig.Clients</c> is empty
    /// (CCPUConfig.cs:24) and EVERY pilot command reports one of them — blocking on them
    /// would make re-import impossible until the CCU config is filled in by hand. Safe to
    /// demote because the pilot analyzer reports to its own logger AFTER the compile stage's
    /// success is computed (XenonBuildService.cs:42-62), so
    /// <see cref="CompileGateResult.CompilerSucceeded"/> is unaffected and
    /// <c>Passed = CompilerSucceeded &amp;&amp; Blocking.Count == 0</c> still holds. The
    /// other pilot diagnostics (<c>Pilot Command Invalid Drive Speed</c> — Error — and
    /// <c>Pilot Command Invalid slide[n]</c> — Warning) keep their current treatment.
    /// </para>
    /// <para>
    /// Never throws: bad input degrades to a failed <see cref="CompileGateResult"/>
    /// (house style, plan §3 / <see cref="MergeRunner"/>).
    /// </para>
    /// </summary>
    public static class CompileGate
    {
        /// <summary>
        /// Runs the compile gate (G7) over <paramref name="mergedText"/> for
        /// <paramref name="targetFile"/> (the main file when null/blank or "main.xenon" — the
        /// shared <see cref="ReImportTargets"/> rule — otherwise an <c>ExtraSourceFiles</c> key)
        /// against the live <paramref name="project"/> context.
        /// <paramref name="progress"/> (optional) receives the compiler's 0–100 progress
        /// (the live app binds it to its status bar, MainWindow.xaml.cs:335).
        /// <para>
        /// Single-file entry point — delegates to the multi-file
        /// <see cref="RunAsync(Project, IReadOnlyDictionary{string,string}, IEnumerable{string}, IProgress{int})"/>
        /// overload with the target as the only override (reimport-multifile.plan.md D6); the
        /// input guards (null project, empty merged text) run first, unchanged.
        /// </para>
        /// </summary>
        public static async Task<CompileGateResult> RunAsync(
            Project project,
            string targetFile,
            string mergedText,
            IProgress<int> progress = null)
        {
            var result = new CompileGateResult();

            // --- Input guards (never throw — the write path reads Passed, not exceptions). ---
            if (project == null)
            {
                result.Blocking.Add(GateMessage("no project context",
                    "the gate compiles the merged text against the project's other source files and assets (plan §D6.3) — a null project cannot be checked"));
                return result;
            }

            if (string.IsNullOrWhiteSpace(mergedText))
            {
                result.Blocking.Add(GateMessage("empty merged text",
                    "the merge produced no text — there is nothing to compile (plan §D6.3)"));
                return result;
            }

            // --- Delegate to the multi-file gate (reimport-multifile.plan.md D6) — the target
            //     as the only override. The guards above run first, so the single-file contract
            //     (including the empty-text guard for a non-main target) is unchanged. ---
            var overrides = new Dictionary<string, string>(StringComparer.Ordinal);
            overrides[ReImportTargets.IsMain(targetFile) ? ReImportTargets.MainFile : targetFile] = mergedText;
            return await RunAsync(project, overrides, null, progress);
        }

        /// <summary>
        /// Runs the compile gate (G7) over a WHOLE-FILE-SET apply (reimport-multifile.plan.md D6) —
        /// <paramref name="mergedFiles"/> maps every file the apply writes to its merged text (the
        /// main file under a key that is null/blank or exactly "main.xenon" — the shared
        /// <see cref="ReImportTargets"/> rule — each aux file under its own name) and
        /// <paramref name="deletedFiles"/> lists the <c>ExtraSourceFiles</c> keys the apply removes
        /// (the main file is never deletable — a main key is ignored, mirroring
        /// <see cref="ProjectWriter"/>).
        /// <para>
        /// Faithfulness (plan §D6.3): the gate compiles a FRESH candidate project that is the
        /// EXACT post-write state — every override applied, every decided deletion removed — so a
        /// compile error in any file of the post-write project (a panel the main file still
        /// references being deleted, a missing asset) blocks the whole apply (R9).
        /// </para>
        /// <para>
        /// <paramref name="progress"/> (optional) receives the compiler's 0–100 progress.
        /// </para>
        /// </summary>
        public static async Task<CompileGateResult> RunAsync(
            Project project,
            IReadOnlyDictionary<string, string> mergedFiles,
            IEnumerable<string> deletedFiles,
            IProgress<int> progress = null)
        {
            var result = new CompileGateResult();

            // --- Input guards (never throw — the write path reads Passed, not exceptions). ---
            if (project == null)
            {
                result.Blocking.Add(GateMessage("no project context",
                    "the gate compiles the merged files against the project's other source files and assets (plan §D6.3) — a null project cannot be checked"));
                return result;
            }

            if (mergedFiles != null)
            {
                foreach (KeyValuePair<string, string> entry in mergedFiles)
                {
                    // The single-file G7 guard, generalized: when the apply writes the MAIN file,
                    // an empty text means there is nothing to compile. An empty AUX file is
                    // legal (the user emptied it) — the compile itself decides on it.
                    if (ReImportTargets.IsMain(entry.Key) && string.IsNullOrWhiteSpace(entry.Value))
                    {
                        result.Blocking.Add(GateMessage("empty merged text",
                            "the merge produced no text — there is nothing to compile (plan §D6.3)"));
                        return result;
                    }
                }
            }

            // --- Compile the candidate (never the live project — MultiCompile mutates it). ---
            Project candidate = BuildCandidate(project, mergedFiles, deletedFiles);
            return await CompileAndTriage(candidate, progress);
        }

        /// <summary>
        /// Compiles <paramref name="candidate"/> and triages its diagnostics into a
        /// <see cref="CompileGateResult"/> — the shared compile/triage/pass core of both
        /// <see cref="RunAsync"/> entry points (one contract: Error-level diagnostics block
        /// EXCEPT the exempted pilot camera-preset errors, which are demoted to Warnings;
        /// Manual/Warning/Message are surfaced, not blocking; Debug is dropped as noise; a
        /// failed compile without a named error still blocks on the success flag).
        /// </summary>
        static async Task<CompileGateResult> CompileAndTriage(Project candidate, IProgress<int> progress)
        {
            var result = new CompileGateResult();

            bool success;
            Project compiled = null;
            List<XenonCompilerMessage> messages = new List<XenonCompilerMessage>();

            try
            {
                // A fresh service per gate run: XenonBuildService accumulates Messages across
                // calls (the live app clears them between runs, MainWindow.xaml.cs:357).
                var service = new XenonBuildService();
                (success, compiled) = await service.CompileProjectAsync(candidate, progress);
                messages = service.Messages ?? new List<XenonCompilerMessage>();
            }
            catch (Exception ex)
            {
                // CompileProjectAsync catches its own faults, but the gate's contract is
                // never-throw: any escape (a throwing progress reporter, a resource fault)
                // becomes a blocking result, not an exception across the engine boundary.
                result.Blocking.Add(GateMessage("compile path exception", ex.ToString()));
                return result;
            }

            result.CompilerSucceeded = success;
            result.SlideCount = compiled?.Slides?.Count ?? 0;

            // --- Triage: Error-level diagnostics block, EXCEPT the pilot camera-preset
            //     "CCU Config doesn't contain" errors (IsExemptPilotPresetError), which are
            //     demoted to Warnings; Manual/Warning/Message are surfaced, not blocking;
            //     Debug is dropped as noise. ---
            foreach (XenonCompilerMessage m in messages)
            {
                if (m == null)
                {
                    continue;
                }

                if (m.Level == XenonCompilerMessageType.Error)
                {
                    if (IsExemptPilotPresetError(m))
                    {
                        result.Warnings.Add(ToGateMessage(m));
                    }
                    else
                    {
                        result.Blocking.Add(ToGateMessage(m));
                    }
                }
                else if (m.Level != XenonCompilerMessageType.Debug)
                {
                    result.Warnings.Add(ToGateMessage(m));
                }
            }

            // --- A failed compile should carry Error diagnostics; if it somehow did not,
            //     the gate still blocks on the success flag (defense in depth). ---
            if (!success && result.Blocking.Count == 0)
            {
                result.Blocking.Add(GateMessage("compilation failed",
                    "the compiler reported failure without a named error (see the full message log)"));
            }

            // --- The pass decision. The live app blocks on the compiler's success flag alone
            //     (MainWindow.xaml.cs:372 `if (!build.success)`), but that flag is set from the
            //     COMPILE stage only: XenonCompiler.MultiCompile checks each file's p.success
            //     (XenonCompiler.cs:212) BEFORE Generate runs (XenonCompiler.cs:218), and
            //     Generate-stage Error diagnostics — the canonical "Missing Asset"
            //     (XenonASTShapesImagesAndText.Generate, XenonASTShapesImagesAndText.cs:182) —
            //     are logged to the per-file logger and marshalled into Messages
            //     (XenonCompiler.cs:234) WITHOUT flipping CompilerSucess. A merged text that
            //     dropped or renamed an asset therefore compiles "successfully" yet references
            //     an asset that is not in the project (R9). The gate is deliberately stricter
            //     than the live app: it blocks on ANY Error-level diagnostic, not just on the
            //     success flag, so the R9 case aborts the write. ManualIntervention and Warning
            //     diagnostics never block (the live app accepts the same text; W0.1 proves
            //     success stays true with the TrustySave MANUAL_UPDATE boilerplate). ---
            result.Passed = success && result.Blocking.Count == 0;
            return result;
        }

        /// <summary>
        /// True when <paramref name="m"/> is one of the pilot camera-preset "CCU Config
        /// doesn't contain" diagnostics the gate deliberately does NOT block on (see the class
        /// docs): the no-client, missing-preset and missing-zoom-preset errors the pilot
        /// analyzer logs (Xenon\Analyzers\PilotReportGenerator.cs) when a service's
        /// <c>CCPUConfig</c> is still empty — the normal state of a service that uses flight
        /// planning but has no CCU file yet.
        /// <para>
        /// Matched on the generator name (<c>PilotReportGenerator</c>, Ordinal) plus the shared
        /// "Pilot Command for camera" name prefix — the only Error-level pilot diagnostics that
        /// share that prefix are the three "CCU Config doesn't contain" ones. The other pilot
        /// diagnostics (<c>Pilot Command Invalid Drive Speed (N) [n]</c> and
        /// <c>Pilot Command Invalid slide[n]</c>) do NOT share the prefix and keep their
        /// current treatment (the drive-speed one still blocks). Null-safe.
        /// </para>
        /// </summary>
        internal static bool IsExemptPilotPresetError(XenonCompilerMessage m)
        {
            if (m == null)
            {
                return false;
            }

            if (!string.Equals(m.Generator, "PilotReportGenerator", StringComparison.Ordinal))
            {
                return false;
            }

            return !string.IsNullOrEmpty(m.ErrorName)
                && m.ErrorName.StartsWith("Pilot Command for camera", StringComparison.Ordinal);
        }

        /// <summary>
        /// Builds the FRESH candidate <see cref="Project"/> the gate compiles for a SINGLE-file
        /// target — the exact post-write project state (plan §D6.5 write semantics) without
        /// touching the live project (MultiCompile mutates its input). The target rule is the
        /// shared <see cref="ReImportTargets"/> one — the same rule <see cref="ProjectWriter"/>
        /// uses — so the gate always compiles the project the write would produce: the merged
        /// text in the target file (main <c>SourceCode</c> or <c>ExtraSourceFiles[targetFile]</c>)
        /// and the live project's OTHER source files, whichever side the target is on.
        /// Delegates to the multi-file overload (reimport-multifile.plan.md D6) with the target
        /// as the only override.
        /// </summary>
        internal static Project BuildCandidate(Project project, string targetFile, string mergedText)
        {
            var overrides = new Dictionary<string, string>(StringComparer.Ordinal);
            overrides[ReImportTargets.IsMain(targetFile) ? ReImportTargets.MainFile : targetFile] = mergedText;
            return BuildCandidate(project, overrides, null);
        }

        /// <summary>
        /// Builds the FRESH candidate <see cref="Project"/> the gate compiles for a
        /// WHOLE-FILE-SET apply — the exact post-write project state (plan §D6.5 write semantics
        /// + reimport-multifile.plan.md D6) without touching the live project (MultiCompile
        /// mutates its input). <paramref name="overrides"/> maps every file the apply writes to
        /// its merged text — the main file under a key that is null/blank or exactly
        /// "main.xenon" (the shared <see cref="ReImportTargets"/> rule, the same rule
        /// <see cref="ProjectWriter"/> uses → <c>SourceCode</c>) and each aux file under its
        /// <c>ExtraSourceFiles</c> key (REPLACE semantics) — and <paramref name="deletedFiles"/>
        /// names the <c>ExtraSourceFiles</c> keys the apply removes (the main file is never
        /// deletable — a main key is ignored, mirroring <see cref="ProjectWriter"/>).
        /// </summary>
        internal static Project BuildCandidate(
            Project project,
            IReadOnlyDictionary<string, string> overrides,
            IEnumerable<string> deletedFiles)
        {
            // new Project(false, false): sets SourceConfig (MultiCompile deserializes it,
            // XenonCompiler.cs:165) and skips InitializeDefaultAssets (file I/O).
            var candidate = new Project(false, false)
            {
                Layouts = project.Layouts, // shared: complex object graph the compiler reads
                SourceCode = project.SourceCode ?? "",
            };

            // The live project's extra files compile alongside the overrides (MultiCompile compiles
            // every ExtraSourceFiles entry, XenonCompiler.cs:194-197) — exactly as the post-write
            // project would, whichever files the apply targeted.
            var extras = new Dictionary<string, string>(StringComparer.Ordinal);
            if (project.ExtraSourceFiles != null)
            {
                foreach (KeyValuePair<string, string> entry in project.ExtraSourceFiles)
                {
                    extras[entry.Key] = entry.Value;
                }
            }

            // Deletions first, then overrides — the apply flow materializes each aux entry exactly
            // once, so a name can never arrive in both lists.
            if (deletedFiles != null)
            {
                foreach (string name in deletedFiles)
                {
                    if (string.IsNullOrEmpty(name) || ReImportTargets.IsMain(name))
                    {
                        continue; // the main file is never deletable (plan §D6.5)
                    }

                    extras.Remove(name);
                }
            }

            if (overrides != null)
            {
                foreach (KeyValuePair<string, string> entry in overrides)
                {
                    if (ReImportTargets.IsMain(entry.Key))
                    {
                        candidate.SourceCode = entry.Value ?? "";
                    }
                    else
                    {
                        // Replace semantics (plan §D6.5: the new write path REPLACES the target entry —
                        // do not reuse the skip-if-exists AddXenonFileToProj).
                        extras[entry.Key] = entry.Value ?? "";
                    }
                }
            }

            candidate.ExtraSourceFiles = extras;

            // Cloned assets: the compile path is read-only today, but a safety gate must not
            // be able to perturb the live project under any future compiler change.
            foreach (ProjectAsset asset in project.Assets ?? new List<ProjectAsset>())
            {
                if (asset == null)
                {
                    continue;
                }

                candidate.Assets.Add(new ProjectAsset
                {
                    Id = asset.Id,
                    Name = asset.Name,
                    Type = asset.Type,
                    OriginalPath = asset.OriginalPath,
                    LoadedTempPath = asset.LoadedTempPath,
                    Extension = asset.Extension,
                    Group = asset.Group,
                    InternalDisplayName = asset.InternalDisplayName,
                });
            }

            // The live project's switcher config (MultiCompile deserializes it; the ctor
            // default stands in when the project has none — same as a fresh project).
            if (!string.IsNullOrEmpty(project.SourceConfig))
            {
                candidate.SourceConfig = project.SourceConfig;
            }

            return candidate;
        }

        /// <summary>Projects a compiler message onto the UI-free DTO (null-safe; the compiler's own ToString parts land in <see cref="CompileGateMessage.Detail"/>).</summary>
        static CompileGateMessage ToGateMessage(XenonCompilerMessage m)
        {
            return new CompileGateMessage
            {
                Name = m.ErrorName ?? "",
                Level = m.Level.ToString(),
                Message = m.ErrorMessage ?? "",
                Detail = DetailOf(m),
            };
        }

        /// <summary>The diagnostic's position / generator / inner detail (token and inner may be absent — the compiler populates them per path).</summary>
        internal static string DetailOf(XenonCompilerMessage m)
        {
            var parts = new List<string>(4);

            if (!string.IsNullOrEmpty(m.SrcFile))
            {
                parts.Add("file " + m.SrcFile);
            }

            if (m.Token.tvalue != null)
            {
                parts.Add("on token '" + m.Token + "'");
            }

            if (!string.IsNullOrEmpty(m.Generator))
            {
                parts.Add("generated by " + m.Generator);
            }

            if (!string.IsNullOrEmpty(m.Inner))
            {
                parts.Add(m.Inner);
            }

            return string.Join(" — ", parts);
        }

        /// <summary>A gate-level (non-compiler) blocking diagnostic.</summary>
        static CompileGateMessage GateMessage(string name, string message)
        {
            return new CompileGateMessage
            {
                Name = name,
                Level = "Gate",
                Message = message,
                Detail = "",
            };
        }
    }
}
