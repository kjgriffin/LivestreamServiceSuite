using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

using CommonVersionInfo;
using Microsoft.VisualStudio.TestTools.UnitTesting;

using LutheRun.ReImport;
using Xenon.AssetManagment;
using Xenon.SlideAssembly;

namespace LutheRun.ReImport.Tests
{
    /// <summary>
    /// W5.5 — <see cref="ReImportApply"/> (feature-implementation-plan.md §D6 :303–316, R8 :396,
    /// R9 :397, work item W5.5 :486): the UI-free, never-throw apply orchestrator that takes an
    /// accepted <see cref="ReImportDiffReport"/> and drives the full apply pipeline against the
    /// in-memory <see cref="Project"/>:
    /// <para>
    /// merge → backup (+ zip) → asset apply → gate → write → snapshot.
    /// </para>
    /// The load-bearing ordering is pinned here:
    /// <list type="bullet">
    /// <item><b>Backup BEFORE asset apply</b> — the zip carries the replaced-asset BYTES, which
    /// <see cref="AssetApplier"/> overwrites in place (so the zip holds the OLD bytes).</item>
    /// <item><b>Asset apply BEFORE the gate</b> — <see cref="CompileGate"/> compiles a fresh
    /// candidate that clones the live project's assets; an Added asset applied after the gate would
    /// be missing from the gated build and falsely block with "Missing Asset".
    /// <item><b>Gate BEFORE the write</b> — R9: "Mandatory compile-check gate before write;
    /// rollback = backup restore; no partial writes." A blocked gate returns
    /// <see cref="ReImportApplyStatus.AbortedCompileGate"/> with the captured backup as the
    /// rollback path (NO auto-restore — the glue re-applies via
    /// <c>PreImportBackupCodec.Restore</c> / MainWindow's <c>RestorePreImportState</c>).</item>
    /// </list>
    /// <para>
    /// Aggregation contract (D6: "Errors = blocking only; Warnings = non-blocking"):
    /// <see cref="ReImportApplyResult.Succeeded"/> is true iff
    /// <see cref="ReImportApplyStatus.Applied"/> or
    /// <see cref="ReImportApplyStatus.AppliedGateOverridden"/> (a gate block the user explicitly
    /// overrode is still a successful apply); <see cref="ReImportApplyResult.Errors"/> is
    /// always empty on success and always names the failure on abort; asset-apply degradations
    /// (R8), a skipped backup zip, a gate-override note, and snapshot notes surface in
    /// <see cref="ReImportApplyResult.Warnings"/> and never affect <see cref="ReImportApplyResult.Succeeded"/>.
    /// </para>
    /// <para>
    /// The orchestrator REQUIRES a non-blank <c>targetFile</c> (unlike the individual engine
    /// functions, which treat null/blank as the main file): every apply-path test passes
    /// <see cref="ReImportTargets.MainFile"/>.
    /// </para>
    /// <para>
    /// <see cref="Project"/> construction requires the production version pin (the ctor calls
    /// <c>XenonLayoutManager.LoadDefaults</c>, which dereferences <c>Versioning.Version</c>) —
    /// same pin as the W4.x test classes. Projects that save assets are built with
    /// <c>new Project(true, false)</c> (real <c>LoadTmpPath</c> + <c>assets\</c>); gate-only
    /// projects use <c>new Project(false, false)</c> (no file I/O).
    /// </para>
    /// </summary>
    [TestClass]
    public class ReImportApplyTests
    {
        public TestContext TestContext { get; set; }

        static readonly List<string> TempDirs = new List<string>();
        static readonly List<Bitmap> Bitmaps = new List<Bitmap>();

        [ClassInitialize]
        public static void InitializeClass(TestContext _)
        {
            // The Project ctor (Project.cs:117) calls XenonLayoutManager.LoadDefaults, which
            // dereferences Versioning.Version (XenonLayoutManager.cs:299) — null in a bare test
            // host => NullReferenceException before any apply work. Mirror production's
            // 2.1.0.6-Debug (SlideCreater\version.json). Same pin as the W4.x test classes.
            Xenon.Versioning.Versioning.SetVersion(new BuildVersion(2, 1, 0, 6, "Debug"));
        }

        [ClassCleanup]
        public static void CleanupClass()
        {
            foreach (Bitmap bmp in Bitmaps)
            {
                try
                {
                    bmp.Dispose();
                }
                catch
                {
                    // best effort
                }
            }
            Bitmaps.Clear();

            foreach (string dir in TempDirs)
            {
                try
                {
                    Directory.Delete(dir, true);
                }
                catch
                {
                    // best-effort cleanup
                }
            }
        }

        #region test data

        /// <summary>
        /// The LordsPrayer element in FINAL Xenon source form — the same fixture the W0.1 inertness
        /// and W4.4 gate tests proved compiles with <c>success = true</c> when the
        /// <c>HCLogo-white</c> asset is present. Copied here so the apply tests are self-contained.
        /// </summary>
        static readonly string[] LordsPrayerLines =
        {
            "#scope(Lords Prayer)",
            "{",
            "    #var(\"customdraw.Layout\", \"Xenon.Core::SideBar-expanded\")",
            "    #customdraw",
            "    {",
            "        asset=(\"HCLogo-white\", \"fg\")",
            "        text={Lord's Prayer}",
            "        text(pretrim,trimat:`)=",
            "        {",
            "            `Our Father who art in heaven,",
            "            `     hallowed be Thy name,",
            "            `     Thy kingdom come,",
            "            `     Thy will be done on earth",
            "            `          as it is in heaven;",
            "            `     give us this day our daily bread;",
            "            `     and forgive us our trespasses",
            "            `          as we forgive those",
            "            `          who trespass against us;",
            "            `     and lead us not into temptation,",
            "            `     but deliver us from evil.",
            "            `For Thine is the kingdom",
            "            `     and the power and the glory",
            "            `     forever and ever. Amen.",
            "        }",
            "    }",
            "}",
        };

        const string LogoLine = "        asset=(\"HCLogo-white\", \"fg\")";

        #endregion

        #region helpers

        static string JoinLines(IEnumerable<string> lines) => string.Join(Environment.NewLine, lines);

        static Project NewProjectWithAssetStore()
        {
            var proj = new Project(true, false);
            TempDirs.Add(proj.LoadTmpPath);
            return proj;
        }

        /// <summary>A 1x1 bitmap with a solid center pixel (tracked for disposal).</summary>
        static Bitmap Bitmap1x1(Color color)
        {
            var bmp = new Bitmap(1, 1, PixelFormat.Format32bppArgb);
            bmp.SetPixel(0, 0, color);
            Bitmaps.Add(bmp);
            return bmp;
        }

        /// <summary>A group-LSB asset; when <paramref name="currentFileBytes"/> is given, a real file of those bytes backs its CurrentPath.</summary>
        static ProjectAsset ExistingAsset(string name, byte[]? currentFileBytes = null)
        {
            var asset = new ProjectAsset
            {
                Id = Guid.NewGuid(),
                Name = name,
                Group = "LSB",
                Type = AssetType.Image,
                Extension = ".png",
                OriginalPath = "https://cdn.example.com/hymns/" + name.ToLowerInvariant() + ".png",
            };
            if (currentFileBytes != null)
            {
                asset.LoadedTempPath = Path.Combine(NewTempDir(), name + ".png");
                File.WriteAllBytes(asset.LoadedTempPath, currentFileBytes);
            }
            return asset;
        }

        static string NewTempDir()
        {
            string dir = Path.Combine(Path.GetTempPath(), "lsbimport_w55_tests_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            TempDirs.Add(dir);
            return dir;
        }

        /// <summary>The fixed <c>HCLogo-white</c> stub asset (the W0.1 inertness recipe).</summary>
        static ProjectAsset StubLogo()
        {
            // NOTE: the Id must be a FIXED guid — Slide.Hash() serializes slide Data (which embeds
            // the asset's Id), so a random Guid.NewGuid() per run would change slide identity.
            return new ProjectAsset
            {
                Id = new Guid("11111111-2222-3333-4444-555555555555"),
                Name = "HCLogo-white",
                Type = AssetType.Image,
                OriginalPath = "HCLogo-white.png",
                Extension = ".png",
                Group = "Xenon.Core",
            };
        }

        /// <summary>The LordsPrayer source with the logo line retargeted at a non-existent asset (R9).</summary>
        static string LordsPrayerMissingAssetSource()
        {
            string src = JoinLines(LordsPrayerLines);
            return src.Replace(LogoLine, "        asset=(\"HCLogo-missing\", \"fg\")");
        }

        /// <summary>
        /// A hand-built accepted report whose single ADDED element adopts <paramref name="source"/>
        /// verbatim. It carries no chunk and no per-side geometry, so v2's merge takes the stored-body
        /// fallback (element-tracking-v2.plan.md §D5 — nothing is ever re-wrapped) with one
        /// non-blocking warning.
        /// </summary>
        static ReImportDiffReport LordsPrayerReport(string source)
        {
            return new ReImportDiffReport
            {
                Elements = new List<ElementDiff>
                {
                    new ElementDiff
                    {
                        Chunk = null,
                        Classification = ChunkClassification.ADDED,
                        Decision = ChunkDecision.AdoptNew,
                        NewText = source,
                    },
                },
            };
        }

        static string Describe(IEnumerable<string>? messages)
            => string.Join(" ; ", (messages ?? (IEnumerable<string>)Array.Empty<string>()).Where(m => m != null));

        /// <summary>Renders a gate diagnostic list for an assertion message (null-safe; mirrors <c>CompileGateTests.Describe</c>).</summary>
        static string Describe(IList<CompileGateMessage>? messages)
            => string.Join(" ; ", (messages ?? (IList<CompileGateMessage>)Array.Empty<CompileGateMessage>())
                .Where(m => m != null)
                .Select(m => $"[{m.Level}] {m.Name}: {m.Message}"));

        /// <summary>Finds a gate diagnostic by exact <c>Name</c> (fails the test when absent — mirrors <c>CompileGateTests.FindByErrorName</c>).</summary>
        static CompileGateMessage FindGateMessage(IList<CompileGateMessage>? messages, string name)
        {
            CompileGateMessage? m = (messages ?? new List<CompileGateMessage>()).FirstOrDefault(x => x != null && x.Name == name);
            Assert.IsNotNull(m, "diagnostic \"" + name + "\" expected. Messages: " + Describe(messages));
            return m!;
        }

        /// <summary>Finds a result error line containing <paramref name="substring"/> (fails the test when absent — cf. <c>FindByErrorName</c>).</summary>
        static string FindErrorLine(IEnumerable<string>? errors, string substring)
        {
            string? e = (errors ?? (IEnumerable<string>)Array.Empty<string>()).FirstOrDefault(x => x != null && x.Contains(substring));
            Assert.IsNotNull(e, "an error containing \"" + substring + "\" expected. Errors: " + Describe(errors));
            return e!;
        }

        #endregion

        #region guards (never-throw contract)

        [TestMethod]
        public void NullProject_NotRun_NoThrow_NothingRan()
        {
            ReImportApplyResult result = ReImportApply.ApplyAsync(
                null,
                LordsPrayerReport(JoinLines(LordsPrayerLines)),
                ReImportTargets.MainFile,
                "2.1.0.6-Debug").GetAwaiter().GetResult();

            Assert.AreEqual(ReImportApplyStatus.NotRun, result.Status, "a null project is NotRun");
            Assert.IsFalse(result.Succeeded);
            Assert.HasCount(1, result.Errors, "exactly one error expected. Got: " + Describe(result.Errors));
            Assert.Contains("project is null", result.Errors[0], "the error names the missing project. Got: " + result.Errors[0]);
            Assert.IsNull(result.Merge, "no step ran");
            Assert.IsNull(result.Backup, "no step ran");
            Assert.IsNull(result.BackupZip, "no step ran");
            Assert.IsNull(result.Gate, "no step ran");
            Assert.IsNull(result.Write, "no step ran");
            Assert.IsNull(result.Snapshot, "no step ran");
        }

        [TestMethod]
        public void NullReport_AbortedMerge_NoThrow_NothingApplied()
        {
            var proj = new Project(false, false) { SourceCode = "old" };

            ReImportApplyResult result = ReImportApply.ApplyAsync(proj, null, ReImportTargets.MainFile, "2.1.0.6-Debug").GetAwaiter().GetResult();

            Assert.AreEqual(ReImportApplyStatus.AbortedMerge, result.Status, "a null report aborts at the merge step");
            Assert.IsFalse(result.Succeeded);
            Assert.HasCount(1, result.Errors, "exactly one error expected. Got: " + Describe(result.Errors));
            Assert.Contains("report is null", result.Errors[0], "the error names the missing report. Got: " + result.Errors[0]);
            Assert.IsNull(result.Backup, "nothing downstream ran");
            Assert.IsNull(result.Write, "nothing downstream ran");
            Assert.AreEqual("old", proj.SourceCode, "the project is untouched");
        }

        [TestMethod]
        public void BlankTargetFile_AbortedWrite_GuardFiresBeforeAnyStep()
        {
            // The orchestrator REQUIRES a non-blank targetFile (unlike the individual engine
            // functions, which treat null/blank as the main file) — the guard fires before the
            // merge, so nothing ran and nothing was applied.
            var proj = new Project(false, false) { SourceCode = "old" };

            ReImportApplyResult result = ReImportApply.ApplyAsync(
                proj,
                LordsPrayerReport(JoinLines(LordsPrayerLines)),
                "   ",
                "2.1.0.6-Debug").GetAwaiter().GetResult();

            Assert.AreEqual(ReImportApplyStatus.AbortedWrite, result.Status, "a blank targetFile is a blocking guard failure");
            Assert.IsFalse(result.Succeeded);
            Assert.HasCount(1, result.Errors, "exactly one error expected. Got: " + Describe(result.Errors));
            Assert.Contains("targetFile is null or blank", result.Errors[0], "the error names the blank target. Got: " + result.Errors[0]);
            Assert.IsNull(result.Merge, "the guard fires before the merge — no step ran");
            Assert.IsNull(result.Backup, "the guard fires before the merge — no step ran");
            Assert.IsNull(result.Write, "no write ran");
            Assert.AreEqual("old", proj.SourceCode, "the project is untouched");
        }

        #endregion

        #region happy path (D6 pipeline end-to-end)

        [TestMethod]
        public async Task HappyPath_Applied_MergeBackupGateWriteSnapshot_AllStepsRan()
        {
            // The full D6 pipeline against a LordsPrayer element whose HCLogo-white asset the
            // project already carries: merge → backup → (empty) asset apply → gate → write →
            // snapshot — every step result is populated and the merged text lands in SourceCode.
            var proj = new Project(false, false)
            {
                SourceCode = "old",
            };
            proj.Assets.Add(StubLogo());
            string source = JoinLines(LordsPrayerLines);
            var report = LordsPrayerReport(source);

            ReImportApplyResult result = await ReImportApply.ApplyAsync(proj, report, ReImportTargets.MainFile, "2.1.0.6-Debug");

            Assert.AreEqual(ReImportApplyStatus.Applied, result.Status, "the full pipeline must apply. Errors: " + Describe(result.Errors) + " Warnings: " + Describe(result.Warnings));
            Assert.IsTrue(result.Succeeded);
            Assert.HasCount(0, result.Errors, "success implies no blocking errors. Got: " + Describe(result.Errors));

            // Merge: the adopted body is emitted verbatim. The hand-built report carries no NEW-side
            // geometry, so v2's merge emits the entry's stored body with one non-blocking warning —
            // nothing is ever re-wrapped (element-tracking-v2.plan.md §D5).
            Assert.IsNotNull(result.Merge, "the merge step ran");
            Assert.IsTrue(result.Merge.Succeeded, "Errors: " + Describe(result.Merge.Errors));
            Assert.AreEqual(source, result.Merge.MergedText, "the hand-built ADDED/AdoptNew body is emitted verbatim");
            Assert.HasCount(1, result.Merge.Warnings, "the no-geometry fallback records one merge warning (not blocking). Got: " + Describe(result.Merge.Warnings));

            // Backup: captured in-memory; unsaved project → synthesized successful no-zip result.
            Assert.IsNotNull(result.Backup, "the backup is always captured (the undo path)");
            Assert.IsNotNull(result.BackupZip, "a backup zip result is always present once a backup was captured");
            Assert.IsTrue(result.BackupZip.Succeeded, "an unsaved project synthesizes a successful no-zip result. Errors: " + Describe(result.BackupZip.Errors));
            Assert.AreEqual("", result.BackupZip.Path, "no zip path for an unsaved project");

            // Gate: the candidate (old text replaced by the merged text) compiles with the logo asset.
            Assert.IsNotNull(result.Gate, "the gate step ran");
            Assert.IsTrue(result.Gate.Passed, "the gate passes a valid merge. Blocking: " + Describe(result.Gate.Blocking));

            // Write: the merged text is in the main SourceCode (in-memory — disk save is TrustySave's job).
            Assert.IsNotNull(result.Write, "the write step ran");
            Assert.IsTrue(result.Write.Succeeded, "Errors: " + Describe(result.Write.Errors));
            Assert.AreEqual(source, proj.SourceCode, "the merged text replaced the main SourceCode");

            // Snapshot: recorded IN MEMORY (the two reserved ExtraMetadata entries), not on disk.
            Assert.IsNotNull(result.Snapshot, "the snapshot step ran");
            Assert.IsTrue(result.Snapshot.Succeeded, "the snapshot writes even with a null run (degraded header). Errors: " + Describe(result.Snapshot.Errors));
            Assert.IsTrue(proj.ExtraMetadata.ContainsKey(ImportSnapshot.ExtraMetadataKeyJson), "the snapshot index entry was written (mechanism A)");
            Assert.IsTrue(proj.ExtraMetadata.ContainsKey(ImportSnapshot.ExtraMetadataKeyBase), "the base text entry was written (mechanism A)");

            // Aggregation: the ONLY warning is the unsaved-project note (asset apply had an empty
            // delta; the snapshot's degraded-header note stays in the snapshot's own Warnings).
            Assert.HasCount(1, result.Warnings, "exactly one non-blocking note expected. Got: " + Describe(result.Warnings));
            Assert.Contains("project is unsaved; backup zip skipped", result.Warnings[0], "the unsaved-project note. Got: " + result.Warnings[0]);
        }

        #endregion

        #region asset apply (asset-before-gate ordering)

        [TestMethod]
        public async Task AddedAsset_AppliedBeforeGate_GateSeesIt_Applied()
        {
            // The load-bearing ordering: the merged text references "Alpha", which the project does
            // NOT carry — so it is ADDED. Asset apply runs BEFORE the gate, so the gate's candidate
            // (a clone of the live project's assets) sees the applied asset and passes. Applied
            // AFTER the gate, it would be missing from the gated build and falsely block with
            // "Missing Asset".
            var proj = NewProjectWithAssetStore();
            string source = JoinLines(LordsPrayerLines).Replace(LogoLine, "        asset=(\"Alpha\", \"fg\")");
            var report = LordsPrayerReport(source);
            report.Assets.Added.Add("Alpha");
            report.Result = new ReImportResult();
            report.Result.StagedAssets["Alpha"] = new StagedAsset
            {
                Bitmap = Bitmap1x1(Color.Red),
                Url = "https://cdn.example.com/alpha.png",
                Group = "LSB",
            };

            ReImportApplyResult result = await ReImportApply.ApplyAsync(proj, report, ReImportTargets.MainFile, "2.1.0.6-Debug");

            Assert.AreEqual(ReImportApplyStatus.Applied, result.Status, "the applied asset must be visible to the gate (asset-before-gate). Errors: " + Describe(result.Errors));
            Assert.IsTrue(result.Succeeded);
            Assert.HasCount(0, result.Errors, "the asset applied cleanly. Got: " + Describe(result.Errors));

            Assert.IsNotNull(result.Assets, "the asset-apply step ran");
            Assert.IsTrue(result.Assets.Succeeded, "Errors: " + Describe(result.Assets.Errors));
            Assert.AreEqual(1, result.Assets.AddedApplied);

            // The gate candidate saw the applied asset — this is what the ordering buys.
            Assert.IsNotNull(result.Gate);
            Assert.IsTrue(result.Gate.Passed, "the gate candidate clones the live project's assets (the applied 'Alpha'). Blocking: " + Describe(result.Gate.Blocking));

            // The asset was created with the CreateImageAsset save convention.
            ProjectAsset alpha = proj.Assets.Single(a => a.Name == "Alpha");
            string expected = Path.Combine(proj.LoadTmpPath, "assets", "alpha.png");
            Assert.AreEqual(expected, alpha.LoadedTempPath, "the staged bitmap is saved under the CreateImageAsset convention");
            Assert.IsTrue(File.Exists(alpha.LoadedTempPath), "the saved file must exist");

            Assert.AreEqual(source, proj.SourceCode, "the merged text was written");
        }

        #endregion

        #region gate (R9 — no partial writes; the backup is the rollback path)

        [TestMethod]
        public async Task GateBlocks_MissingAsset_NoWrite_BackupRetained_R9()
        {
            // R9: the merged text references an asset the project does not carry. The gate compiles
            // a fresh candidate (no assets) and blocks with a "Missing Asset" Error — the write
            // NEVER runs, the captured backup is the rollback path (no auto-restore: the glue
            // re-applies it via PreImportBackupCodec.Restore / RestorePreImportState).
            var proj = new Project(false, false)
            {
                SourceCode = "old",
            }; // no assets
            string source = LordsPrayerMissingAssetSource();
            var report = LordsPrayerReport(source);

            ReImportApplyResult result = await ReImportApply.ApplyAsync(proj, report, ReImportTargets.MainFile, "2.1.0.6-Debug");

            Assert.AreEqual(ReImportApplyStatus.AbortedCompileGate, result.Status, "a missing-asset merge must be blocked by the gate. Errors: " + Describe(result.Errors));
            Assert.IsFalse(result.Succeeded);

            // Upstream steps ran: the merge succeeded (the text is well-formed — only the asset
            // reference is broken) and the backup was captured.
            Assert.IsNotNull(result.Merge);
            Assert.IsTrue(result.Merge.Succeeded, "the merge itself succeeds — only the gate blocks. Errors: " + Describe(result.Merge.Errors));
            Assert.IsNotNull(result.Backup, "the captured backup is the rollback path (R9)");

            // The gate blocked with the verbatim compiler diagnostic.
            Assert.IsNotNull(result.Gate, "the gate step ran");
            Assert.IsFalse(result.Gate.Passed);
            CompileGateMessage missing = FindGateMessage(result.Gate.Blocking, "Missing Asset");
            Assert.AreEqual("Error", missing.Level, "'Missing Asset' is Error-level");
            Assert.Contains("HCLogo-missing", missing.Message, "the diagnostic names the missing asset. Got: " + missing.Message);

            // The orchestrator surfaces the gate's blocking diagnostics in Errors (name + message).
            string line = FindErrorLine(result.Errors, "Missing Asset");
            Assert.Contains("HCLogo-missing", line, "the error line carries the verbatim diagnostic. Got: " + line);

            // R9: NO PARTIAL WRITE — the project is untouched and the write never ran.
            Assert.IsNull(result.Write, "the write step never ran (gate before write)");
            Assert.AreEqual("old", proj.SourceCode, "no partial write — the project's SourceCode is unchanged");
            Assert.HasCount(0, proj.Assets, "no assets were applied either (empty delta, and the gate blocked before anything stuck)");
        }

        #endregion

        #region gate override (user-forced apply past a blocked gate)

        [TestMethod]
        public async Task GateBlocked_ConfirmOverrideAccepts_AppliedGateOverridden_WriteAndSnapshotRan()
        {
            // The override path: the gate blocks on "Missing Asset" (as in R9) but the user
            // accepts the override — the SAME run continues to the write+snapshot (NOT a re-run:
            // a re-run would re-capture the backup AFTER the asset mutation and re-hit the
            // duplicate-asset guard). Status is AppliedGateOverridden, Succeeded is true, Errors
            // is empty (the blocking diagnostics stay in Gate.Blocking for the result window),
            // and one override note lands in Warnings.
            var proj = new Project(false, false)
            {
                SourceCode = "old",
            }; // no assets
            string source = LordsPrayerMissingAssetSource();
            var report = LordsPrayerReport(source);

            CompileGateResult? seenGate = null;
            ReImportApplyResult result = await ReImportApply.ApplyAsync(
                proj,
                report,
                ReImportTargets.MainFile,
                "2.1.0.6-Debug",
                confirmOverride: gate =>
                {
                    seenGate = gate;
                    return true;
                });

            Assert.AreEqual(ReImportApplyStatus.AppliedGateOverridden, result.Status, "an accepted override is a successful, distinct apply status. Errors: " + Describe(result.Errors));
            Assert.IsTrue(result.Succeeded, "AppliedGateOverridden counts as Succeeded");
            Assert.HasCount(0, result.Errors, "success implies no blocking errors. Got: " + Describe(result.Errors));

            // The callback was consulted with the BLOCKED gate (Passed false, "Missing Asset" in Blocking).
            Assert.IsNotNull(seenGate, "the override callback was consulted with the gate result");
            Assert.IsFalse(seenGate.Passed, "the callback saw a blocked gate. Blocking: " + Describe(seenGate.Blocking));
            CompileGateMessage missing = FindGateMessage(seenGate.Blocking, "Missing Asset");
            Assert.Contains("HCLogo-missing", missing.Message, "the blocking diagnostic names the missing asset. Got: " + missing.Message);

            // Warnings: the unsaved-project note + the override note (the blocking diagnostics
            // themselves stay in Gate.Blocking, not Errors).
            Assert.HasCount(2, result.Warnings, "unsaved note + override note. Got: " + Describe(result.Warnings));
            Assert.Contains("project is unsaved; backup zip skipped", result.Warnings[0], "Got: " + result.Warnings[0]);
            Assert.Contains("proceeded by user override", result.Warnings[1], "the override note. Got: " + result.Warnings[1]);

            // The SAME run continued: the write and snapshot ran, and the backup (captured
            // pre-asset-apply) is still the undo path.
            Assert.IsNotNull(result.Backup, "the captured backup is still the rollback path");
            Assert.IsNotNull(result.Write, "the write step ran in the same run");
            Assert.IsTrue(result.Write.Succeeded, "Errors: " + Describe(result.Write.Errors));
            Assert.IsNotNull(result.Snapshot, "the snapshot step ran in the same run");
            Assert.IsTrue(result.Snapshot.Succeeded, "Errors: " + Describe(result.Snapshot.Errors));
            Assert.AreEqual(source, proj.SourceCode, "the merged text was written despite the block");
            Assert.IsTrue(proj.ExtraMetadata.ContainsKey(ImportSnapshot.ExtraMetadataKeyJson), "the snapshot index entry was written (mechanism A)");
            Assert.IsTrue(proj.ExtraMetadata.ContainsKey(ImportSnapshot.ExtraMetadataKeyBase), "the base text entry was written (mechanism A)");
        }

        [TestMethod]
        public async Task GateBlocked_ConfirmOverrideDeclined_AbortedCompileGate_NoWrite()
        {
            // The declined path: the user refuses the override — the run aborts exactly as it
            // did before the override existed (R9): AbortedCompileGate, the blocking
            // diagnostics in Errors, no write, no snapshot, the captured backup retained as
            // the rollback path.
            var proj = new Project(false, false)
            {
                SourceCode = "old",
            }; // no assets
            var report = LordsPrayerReport(LordsPrayerMissingAssetSource());

            ReImportApplyResult result = await ReImportApply.ApplyAsync(
                proj,
                report,
                ReImportTargets.MainFile,
                "2.1.0.6-Debug",
                confirmOverride: gate => false);

            Assert.AreEqual(ReImportApplyStatus.AbortedCompileGate, result.Status, "a declined override aborts at the gate. Errors: " + Describe(result.Errors));
            Assert.IsFalse(result.Succeeded);

            Assert.IsNotNull(result.Backup, "the captured backup is the rollback path (R9)");
            string line = FindErrorLine(result.Errors, "Missing Asset");
            Assert.Contains("HCLogo-missing", line, "the error line carries the verbatim diagnostic. Got: " + line);

            // Warnings: ONLY the unsaved-project note (a decline adds no note of its own).
            Assert.HasCount(1, result.Warnings, "unsaved note only. Got: " + Describe(result.Warnings));
            Assert.Contains("project is unsaved; backup zip skipped", result.Warnings[0], "Got: " + result.Warnings[0]);

            Assert.IsNull(result.Write, "the write step never ran");
            Assert.IsNull(result.Snapshot, "the snapshot step never ran");
            Assert.AreEqual("old", proj.SourceCode, "no partial write — the project's SourceCode is unchanged");
        }

        [TestMethod]
        public async Task GateBlocked_ConfirmOverrideThrows_TreatedAsDeclined_NoThrow()
        {
            // A throwing callback is a "no override" (house style: the orchestrator's never-throw
            // contract holds end-to-end): the run aborts at the gate with the blocking
            // diagnostics in Errors and one warning recording the callback fault.
            var proj = new Project(false, false)
            {
                SourceCode = "old",
            }; // no assets
            var report = LordsPrayerReport(LordsPrayerMissingAssetSource());

            ReImportApplyResult result = await ReImportApply.ApplyAsync(
                proj,
                report,
                ReImportTargets.MainFile,
                "2.1.0.6-Debug",
                confirmOverride: gate =>
                {
                    throw new InvalidOperationException("boom");
                });

            Assert.AreEqual(ReImportApplyStatus.AbortedCompileGate, result.Status, "a throwing callback aborts at the gate. Errors: " + Describe(result.Errors));
            Assert.IsFalse(result.Succeeded);

            Assert.HasCount(2, result.Warnings, "unsaved note + callback-fault note. Got: " + Describe(result.Warnings));
            Assert.Contains("project is unsaved; backup zip skipped", result.Warnings[0], "Got: " + result.Warnings[0]);
            Assert.Contains("override callback threw", result.Warnings[1], "the callback fault is recorded. Got: " + result.Warnings[1]);
            Assert.Contains("boom", result.Warnings[1], "the fault message is surfaced. Got: " + result.Warnings[1]);

            string line = FindErrorLine(result.Errors, "Missing Asset");
            Assert.Contains("HCLogo-missing", line, "the error line carries the verbatim diagnostic. Got: " + line);

            Assert.IsNull(result.Write, "the write step never ran");
            Assert.IsNull(result.Snapshot, "the snapshot step never ran");
            Assert.AreEqual("old", proj.SourceCode, "no partial write — the project's SourceCode is unchanged");
        }

        [TestMethod]
        public async Task GatePasses_ConfirmOverrideNotConsulted_PlainApplied()
        {
            // The callback is consulted ONLY on a blocked gate: a passing gate never calls it —
            // proven with a callback that would throw (if consulted, the run would abort). The
            // apply completes as a plain Applied with only the unsaved-project warning.
            var proj = new Project(false, false)
            {
                SourceCode = "old",
            };
            proj.Assets.Add(StubLogo());
            string source = JoinLines(LordsPrayerLines);
            var report = LordsPrayerReport(source);

            ReImportApplyResult result = await ReImportApply.ApplyAsync(
                proj,
                report,
                ReImportTargets.MainFile,
                "2.1.0.6-Debug",
                confirmOverride: gate =>
                {
                    throw new InvalidOperationException("must never be consulted on a passing gate");
                });

            Assert.AreEqual(ReImportApplyStatus.Applied, result.Status, "a passing gate never consults the override callback. Errors: " + Describe(result.Errors));
            Assert.IsTrue(result.Succeeded);
            Assert.IsTrue(result.Gate.Passed, "the gate passes with the StubLogo asset. Blocking: " + Describe(result.Gate.Blocking));

            // Warnings: ONLY the unsaved-project note — the throwing callback was never invoked.
            Assert.HasCount(1, result.Warnings, "unsaved note only (the throwing callback was never consulted). Got: " + Describe(result.Warnings));
            Assert.Contains("project is unsaved; backup zip skipped", result.Warnings[0], "Got: " + result.Warnings[0]);

            Assert.AreEqual(source, proj.SourceCode, "the merged text was written");
        }

        #endregion

        #region R8 (asset-apply degradation — never a hard fail)

        [TestMethod]
        public async Task R8_ReplacedAsset_MissingStagedBitmap_DegradesToWarning_MergeProceeds()
        {
            // R8: "a download/staging failure degrades to 'asset not applied' — the merge proceeds;
            // never a hard fail." The delta REPLACES "Alpha" but the run staged no bitmap for it:
            // the per-asset error is a WARNING (prefixed "asset: "), the existing asset is left
            // exactly as it was, and the rest of the pipeline (gate on the LordsPrayer body, whose
            // HCLogo-white the project carries) applies.
            var proj = NewProjectWithAssetStore();
            proj.Assets.Add(StubLogo());
            var existing = ExistingAsset("Alpha", new byte[] { 9, 8, 7 });
            proj.Assets.Add(existing);
            string oldPath = existing.CurrentPath;
            byte[] oldBytes = File.ReadAllBytes(oldPath);

            // The merged body references HCLogo-white (present) — the gate passes; only the
            // "Alpha" replace has no staged bytes.
            var report = LordsPrayerReport(JoinLines(LordsPrayerLines));
            report.Assets.Replaced.Add(new AssetReplace { Name = "Alpha" });
            report.Result = new ReImportResult(); // empty staged dictionary

            ReImportApplyResult result = await ReImportApply.ApplyAsync(proj, report, ReImportTargets.MainFile, "2.1.0.6-Debug");

            Assert.AreEqual(ReImportApplyStatus.Applied, result.Status, "R8: a failed asset degrades — the merge proceeds. Errors: " + Describe(result.Errors));
            Assert.IsTrue(result.Succeeded);
            Assert.HasCount(0, result.Errors, "per-asset errors are warnings, never blocking. Got: " + Describe(result.Errors));

            Assert.IsNotNull(result.Assets, "the asset-apply step ran");
            Assert.IsFalse(result.Assets.Succeeded, "the unstaged replace is reported");
            Assert.HasCount(1, result.Assets.Errors, "exactly one per-asset error. Got: " + Describe(result.Assets.Errors));
            Assert.Contains("'Alpha'", result.Assets.Errors[0], "the error names the failed asset. Got: " + result.Assets.Errors[0]);
            Assert.Contains("no staged bitmap", result.Assets.Errors[0], "the error names the missing staged bytes. Got: " + result.Assets.Errors[0]);

            // The orchestrator promotes the per-asset error to a WARNING with the "asset: " prefix
            // (after the unsaved-project note, which is recorded earlier in the pipeline).
            Assert.HasCount(2, result.Warnings, "the unsaved-project note + the asset warning. Got: " + Describe(result.Warnings));
            Assert.Contains("project is unsaved; backup zip skipped", result.Warnings[0], "Got: " + result.Warnings[0]);
            Assert.StartsWith("asset: ", result.Warnings[1], "the orchestrator prefixes asset degradations. Got: " + result.Warnings[1]);
            Assert.Contains("'Alpha'", result.Warnings[1], "the warning names the failed asset. Got: " + result.Warnings[1]);

            // The existing asset is left exactly as it was (R8: "the project's existing state for it is untouched").
            Assert.HasCount(2, proj.Assets, "no asset was created or removed");
            Assert.AreSame(existing, proj.Assets.Single(a => a.Name == "Alpha"), "the existing asset instance is untouched");
            Assert.AreEqual(oldPath, existing.CurrentPath, "the existing asset's path is untouched");
            CollectionAssert.AreEqual(oldBytes, File.ReadAllBytes(existing.CurrentPath), "the existing bytes are untouched");

            // The rest of the pipeline still applied.
            Assert.IsTrue(result.Gate.Passed, "the gate sees the LordsPrayer body with its HCLogo-white. Blocking: " + Describe(result.Gate.Blocking));
            Assert.AreEqual(JoinLines(LordsPrayerLines), proj.SourceCode, "the merged text was written");
        }

        #endregion

        #region backup zip (saved project path)

        [TestMethod]
        public async Task SavedProjectPath_BackupZipWritten_OnDisk_NoUnsavedNote()
        {
            // With a real project path the backup zip is written to
            // {projectFilePath}.prereimport-backup.zip (the on-disk undo artifact) and the
            // unsaved-project note is absent. The orchestrator never reads or writes the .lsb
            // itself — only the zip path is derived from it.
            var proj = new Project(false, false)
            {
                SourceCode = "old",
            };
            proj.Assets.Add(StubLogo());
            string lsbPath = Path.Combine(NewTempDir(), "service.lsb");
            string source = JoinLines(LordsPrayerLines);
            var report = LordsPrayerReport(source);

            ReImportApplyResult result = await ReImportApply.ApplyAsync(proj, report, ReImportTargets.MainFile, "2.1.0.6-Debug", lsbPath);

            Assert.AreEqual(ReImportApplyStatus.Applied, result.Status, "Errors: " + Describe(result.Errors));
            Assert.IsTrue(result.Succeeded);

            Assert.IsNotNull(result.BackupZip, "the backup zip result is present");
            Assert.IsTrue(result.BackupZip.Succeeded, "the zip write must succeed. Errors: " + Describe(result.BackupZip.Errors));
            string zipPath = PreImportBackupCodec.BackupPathFor(lsbPath);
            Assert.AreEqual(lsbPath + ".prereimport-backup.zip", zipPath, "the codec's zip-path rule");
            Assert.AreEqual(zipPath, result.BackupZip.Path, "the zip path is {projectFilePath}.prereimport-backup.zip");
            Assert.IsTrue(File.Exists(zipPath), "the backup zip is on disk (the undo artifact)");
            Assert.IsGreaterThan(0, new FileInfo(zipPath).Length, "the zip is a non-empty file");

            // A SAVED project carries no unsaved-project note — the ONLY warning sources on this
            // path (empty asset delta, successful snapshot) are all clean.
            Assert.HasCount(0, result.Warnings, "a saved project must not carry the unsaved warning. Got: " + Describe(result.Warnings));
        }

        #endregion

        #region whole file set (reimport-multifile.plan.md D6) — multi-file apply, undo, cross-file gate, idempotence

        const string SrcA = "a1b2c3d4e5f60718";

        /// <summary>
        /// The main file's text — the proven LordsPrayer element in its unmarked v2 emission form (the W0.1/W4.4
        /// recipe: it compiles when the project carries the HCLogo-white asset). The body carries its own
        /// trailing newline, exactly as <c>XenonGenerator</c> emits every element body. The apply gate
        /// COMPILES the candidate, so every apply-level fixture must be real Xenon, not a bare word.
        /// </summary>
        static string MainText() => JoinLines(LordsPrayerLines) + Environment.NewLine;

        /// <summary>
        /// The main file's NEW/BASE-side chunk list (element-tracking-v2.plan.md §D4): the single el-1 element
        /// whose body IS the whole generated text, stamped with its line range in that text — exactly what
        /// <c>PipelineRunner.NewChunksFromEmission</c> produces for a one-element file.
        /// </summary>
        static List<ImportChunk> MainChunks(string text)
        {
            string t = text ?? "";
            return new List<ImportChunk>
            {
                new ImportChunk
                {
                    Id = "el-1",
                    Type = "LSBElementLordsPrayer",
                    SourceFingerprint = SrcA,
                    XenonCode = t,
                    LineStart = 1,
                    LineEnd = LineGeometry.CountLines(t),
                    Marked = true,
                },
            };
        }

        /// <summary>A minimal compilable panel file (the proven customdraw shape), versioned by its text line.</summary>
        static string PanelFile(string label, string line) => JoinLines(new[]
        {
            "#scope(" + label + ")",
            "{",
            "    #customdraw",
            "    {",
            "        text(pretrim,trimat:`)=",
            "        {",
            "            `" + line,
            "        }",
            "    }",
            "}",
        });

        /// <summary>
        /// A minimal cross-file reference fixture: the main file calls a named script that is defined in an
        /// aux file. Deleting the aux file leaves a dangling call — the compiler's Error-level "Failed to
        /// resolved called script" diagnostic (SlideVariableSubstituter.cs:112), logged at Generate time,
        /// AFTER the compile stage's success flag is computed (the same shape as the R9 Missing-Asset case).
        /// </summary>
        static string MainWithScriptCall() => JoinLines(new[]
        {
            "#scripted",
            "{",
            "    first=#callscript{scriptname(test-script)}",
            "    #customdraw",
            "    {",
            "        text(pretrim,trimat:`)=",
            "        {",
            "            `Hello main",
            "        }",
            "    }",
            "}",
        });

        /// <summary>The aux file that defines the named script the main file calls.</summary>
        static string NamedScriptAux() => JoinLines(new[]
        {
            "#namedscript",
            "{",
            "    name=(test-script)",
            "    script=#script",
            "    {",
            "        !forcerunonload;",
            "    }",
            "}",
        });

        /// <summary>Reads the project's snapshot through the real codec (asserting readability).</summary>
        static ImportSnapshot ReadSnapshot(Project proj)
        {
            ImportSnapshot snapshot;
            string error;
            Assert.IsTrue(ImportSnapshotCodec.TryReadFromProject(proj, out snapshot, out error),
                "the project must carry a readable snapshot. Error: " + error);
            return snapshot;
        }

        /// <summary>Finds the report's element entry by chunk id (fails when absent).</summary>
        static ElementDiff ById(ReImportDiffReport report, string id)
        {
            ElementDiff? e = report.Elements.FirstOrDefault(x => x != null && x.Chunk != null && x.Chunk.Id == id);
            Assert.IsNotNull(e, "expected an entry for " + id);
            return e!;
        }

        /// <summary>Finds the report's aux-file entry by file name (fails when absent).</summary>
        static ElementDiff AuxEntry(ReImportDiffReport report, string name)
        {
            ElementDiff? e = report.Elements.FirstOrDefault(x => x != null && x.Chunk != null && x.Chunk.Id == "aux:" + name);
            Assert.IsNotNull(e, "expected an aux entry for " + name);
            return e!;
        }

        /// <summary>
        /// A consistent v2 snapshot over an unmarked BASE main text with whole-file aux BASEs
        /// (element-tracking-v2.plan.md §D4 test convention): the single el-1 element unit covers the whole
        /// generated file (the LordsPrayer body IS the entire emission — one chunk, no uncovered lines), and
        /// each aux file becomes an auxfile unit. Mirrors <c>ImportSnapshotBuilder</c>'s geometry derivation;
        /// the differ's re-anchor then resolves the units against the live current text exactly as in production.
        /// </summary>
        static ImportSnapshot MainSnapshot(string targetFile, string baseText, Dictionary<string, string> auxContents)
        {
            var snap = new ImportSnapshot { TargetFile = targetFile, BaseText = baseText ?? "" };

            int mainLines = LineGeometry.CountLines(baseText ?? "");
            var unit = new TrackedUnit
            {
                Kind = TrackedUnit.KindElement,
                Id = "el-1",
                File = targetFile,
                StartLine = 1,
                EndLine = mainLines,
            };
            unit.LineCount = mainLines;
            unit.Sha256 = OptionsHasher.Sha256Hex(mainLines > 0 ? LineGeometry.Slice(baseText ?? "", 1, mainLines) : "");
            snap.TrackedUnits.Add(unit);

            if (auxContents != null)
            {
                foreach (KeyValuePair<string, string> kv in auxContents)
                {
                    string text = kv.Value ?? "";
                    int lines = LineGeometry.CountLines(text);
                    snap.AuxFileContents[kv.Key] = text;
                    snap.TrackedUnits.Add(new TrackedUnit
                    {
                        Kind = TrackedUnit.KindAuxFile,
                        Id = "aux:" + kv.Key,
                        File = kv.Key,
                        StartLine = 1,
                        EndLine = lines,
                        LineCount = lines,
                        Sha256 = OptionsHasher.Sha256Hex(text),
                    });
                }
            }

            return snap;
        }

        [TestMethod]
        public async Task MultiFileApply_WritesChangedAux_DeletesDecided_SkipsUnchanged()
        {
            // D6 whole-file-set apply: main is UNCHANGED (skipped — its string reference is preserved),
            // auxA is GENERATED_UPDATED (adopted by default → written), auxB is REMOVED (deleted). Only
            // files whose outcome differs from CURRENT are written.
            const string AuxA = "LSBImport-Panels-A.xenon";
            const string AuxB = "LSBImport-Panels-B.xenon";

            string mainText = MainText();
            string auxAOld = PanelFile("Panel A", "panel a v1");
            string auxANew = PanelFile("Panel A", "panel a v2");
            string auxBOld = PanelFile("Panel B", "panel b v1");

            var proj = new Project(false, false)
            {
                SourceCode = mainText,
            };
            proj.Assets.Add(StubLogo()); // the LordsPrayer element's HCLogo-white asset (the W0.1/W4.4 recipe)
            proj.ExtraSourceFiles[AuxA] = auxAOld;
            proj.ExtraSourceFiles[AuxB] = auxBOld;

            // Seed the prior snapshot (the state an earlier import/merge left behind): BASE text + aux BASEs.
            var prior = MainSnapshot("main.xenon", mainText,
                new Dictionary<string, string> { [AuxA] = auxAOld, [AuxB] = auxBOld });
            ImportSnapshotCodec.WriteToProject(proj, prior, mainText,
                new Dictionary<string, string> { [AuxA] = auxAOld, [AuxB] = auxBOld });

            // The run: the new import regenerates the same main; auxA's panel definitions changed (adopt);
            // auxB is no longer generated (delete).
            var run = new ReImportResult
            {
                BaseText = mainText,
                CurrentText = proj.SourceCode,
                NewText = mainText,
                BaseElements = MainChunks(mainText),
                NewElements = MainChunks(mainText),
                CurrentAuxFiles = new Dictionary<string, string> { [AuxA] = auxAOld, [AuxB] = auxBOld },
                NewAuxFiles = new Dictionary<string, string> { [AuxA] = auxANew },
            };

            ReImportDiffReport report = ThreeWayChunkDiffer.Diff(run, ReadSnapshot(proj));

            // Test setup: the differ classified main UNCHANGED, auxA GENERATED_UPDATED, auxB REMOVED.
            Assert.AreEqual(ChunkClassification.UNCHANGED, ById(report, "el-1").Classification, "test setup");
            Assert.AreEqual(ChunkClassification.GENERATED_UPDATED, AuxEntry(report, AuxA).Classification, "test setup");
            Assert.AreEqual(ChunkClassification.REMOVED, AuxEntry(report, AuxB).Classification, "test setup");

            string mainBefore = proj.SourceCode;

            ReImportApplyResult result = await ReImportApply.ApplyAsync(proj, report, "main.xenon", "2.1.0.6-Debug");

            Assert.AreEqual(ReImportApplyStatus.Applied, result.Status, "the multi-file apply must succeed. Errors: " + Describe(result.Errors));
            Assert.IsTrue(result.Succeeded);
            Assert.HasCount(0, result.Errors, "Got: " + Describe(result.Errors));

            // WriteBatch: one entry per written file (main + auxA), in Ordinal key order; auxB deleted.
            CollectionAssert.AreEqual(new[] { AuxA, "main.xenon" },
                result.WriteBatch.Files.Select(f => f.Target).ToArray(),
                "one per-file result for each written file, Ordinal-sorted");

            // Main: UNCHANGED → skipped (its existing string reference is preserved — the byte-exactness rail).
            ProjectWriteResult mainEntry = result.Write;
            Assert.IsNotNull(mainEntry, "result.Write carries the MAIN file's per-file entry (the single-file contract)");
            Assert.AreEqual("main.xenon", mainEntry.Target);
            Assert.IsTrue(mainEntry.SkippedUnchanged, "an unchanged main file is skipped, not written");
            Assert.AreSame(mainBefore, proj.SourceCode, "the unchanged main file keeps its existing string reference");

            // auxA: adopted → replaced in place with the new panel text.
            ProjectWriteResult auxAEntry = result.WriteBatch.Files.Single(f => f.Target == AuxA);
            Assert.IsFalse(auxAEntry.SkippedUnchanged, "a changed aux file is written");
            Assert.AreEqual(auxAOld, auxAEntry.PreviousText, "the pre-write text is captured per file");
            Assert.AreEqual(auxANew, proj.ExtraSourceFiles[AuxA], "the adopted panel file replaced the old one");

            // auxB: REMOVED → deleted from ExtraSourceFiles.
            CollectionAssert.Contains(result.WriteBatch.Deleted, AuxB, "the decided deletion is listed in Deleted");
            Assert.IsFalse(proj.ExtraSourceFiles.ContainsKey(AuxB), "the REMOVED panel file is gone from ExtraSourceFiles");

            // The post-merge snapshot rebaselines: auxA's applied text is the new BASE; auxB is out.
            ImportSnapshot s = ReadSnapshot(proj);
            Assert.AreEqual(auxANew, s.AuxFileContents[AuxA], "the applied aux text is recorded as its new BASE");
            Assert.IsFalse(s.AuxFileContents.ContainsKey(AuxB), "a deleted file leaves no recorded BASE");
        }

        [TestMethod]
        public async Task MultiFileApply_Undo_RestoresEveryAffectedFile_IncludingDeletedAux()
        {
            // D6 undo: the captured backup (the full ExtraSourceFiles snapshot) restores every affected
            // file — including aux files that were deleted by the apply.
            const string AuxA = "LSBImport-Panels-A.xenon";
            const string AuxB = "LSBImport-Panels-B.xenon";

            string mainText = MainText();
            string auxAOld = PanelFile("Panel A", "panel a v1");
            string auxANew = PanelFile("Panel A", "panel a v2");
            string auxBOld = PanelFile("Panel B", "panel b v1");

            var proj = new Project(false, false) { SourceCode = mainText };
            proj.Assets.Add(StubLogo()); // the LordsPrayer element's HCLogo-white asset (the W0.1/W4.4 recipe)
            proj.ExtraSourceFiles[AuxA] = auxAOld;
            proj.ExtraSourceFiles[AuxB] = auxBOld;

            // Seed the prior snapshot so the differ has a BASE side for both panel files.
            var prior = MainSnapshot("main.xenon", mainText,
                new Dictionary<string, string> { [AuxA] = auxAOld, [AuxB] = auxBOld });
            ImportSnapshotCodec.WriteToProject(proj, prior, mainText,
                new Dictionary<string, string> { [AuxA] = auxAOld, [AuxB] = auxBOld });

            var run = new ReImportResult
            {
                BaseText = mainText,
                CurrentText = proj.SourceCode,
                NewText = mainText,
                BaseElements = MainChunks(mainText),
                NewElements = MainChunks(mainText),
                CurrentAuxFiles = new Dictionary<string, string> { [AuxA] = auxAOld, [AuxB] = auxBOld },
                NewAuxFiles = new Dictionary<string, string> { [AuxA] = auxANew },
            };

            ReImportDiffReport report = ThreeWayChunkDiffer.Diff(run, ReadSnapshot(proj));

            string mainBefore = proj.SourceCode;

            ReImportApplyResult result = await ReImportApply.ApplyAsync(proj, report, "main.xenon", "2.1.0.6-Debug");
            Assert.AreEqual(ReImportApplyStatus.Applied, result.Status, "Errors: " + Describe(result.Errors));
            Assert.IsFalse(proj.ExtraSourceFiles.ContainsKey(AuxB), "test setup: the apply deleted auxB");

            // Undo via the captured backup (the glue's RestorePreImportState path).
            PreImportBackupRestoreResult restore = PreImportBackupCodec.Restore(proj, result.Backup);

            Assert.IsTrue(restore.Succeeded, "Errors: " + string.Join(" ; ", restore.Errors));
            Assert.AreSame(mainBefore, proj.SourceCode, "the main file is back to its pre-apply text (same reference)");
            Assert.AreEqual(auxAOld, proj.ExtraSourceFiles[AuxA], "the rewritten aux file is restored byte-identical");
            Assert.AreEqual(auxBOld, proj.ExtraSourceFiles[AuxB], "the DELETED aux key is restored (Clear+refill restores every captured key)");
        }

        [TestMethod]
        public async Task GateBlocks_PanelDeletion_StillReferencedByMain_NoWrite()
        {
            // D6 cross-file consistency at the apply level: main calls a named script defined in an aux
            // file, and the report decides to delete that aux file (REMOVED → default delete). The gate
            // compiles the exact post-write state (aux removed) and blocks — no partial write, backup
            // retained (R9).
            const string AuxName = "LSBImport-Panels.xenon";

            var proj = new Project(false, false)
            {
                SourceCode = MainWithScriptCall(),
            };
            proj.ExtraSourceFiles[AuxName] = NamedScriptAux();

            // Seed the prior snapshot: the panel file was generated by the last import.
            ImportSnapshotCodec.WriteToProject(proj, new ImportSnapshot { TargetFile = "main.xenon" },
                proj.SourceCode, new Dictionary<string, string> { [AuxName] = NamedScriptAux() });

            // The run: same main (no tracked elements — the seeded snapshot carries no units); this run
            // no longer generates the panel file → REMOVED (delete by default).
            var run = new ReImportResult
            {
                BaseText = proj.SourceCode,
                CurrentText = proj.SourceCode,
                NewText = proj.SourceCode,
                BaseElements = new List<ImportChunk>(),
                NewElements = new List<ImportChunk>(),
                CurrentAuxFiles = new Dictionary<string, string> { [AuxName] = NamedScriptAux() },
            };

            ReImportDiffReport report = ThreeWayChunkDiffer.Diff(run, ReadSnapshot(proj));
            Assert.AreEqual(ChunkClassification.REMOVED, AuxEntry(report, AuxName).Classification,
                "test setup: no NEW side → REMOVED (delete by default)");

            ReImportApplyResult result = await ReImportApply.ApplyAsync(proj, report, "main.xenon", "2.1.0.6-Debug");

            Assert.AreEqual(ReImportApplyStatus.AbortedCompileGate, result.Status,
                "deleting a panel file that main still references must block the apply. Errors: " + Describe(result.Errors));
            Assert.IsFalse(result.Succeeded);

            CompileGateMessage unresolved = FindGateMessage(result.Gate.Blocking, "Failed to resolved called script");
            Assert.AreEqual("Error", unresolved.Level, "the dangling call is an Error-level diagnostic");
            string line = FindErrorLine(result.Errors, "Failed to resolved called script");
            Assert.Contains("test-script", line, "the error line carries the verbatim diagnostic. Got: " + line);

            // R9: no partial write — nothing was written and the backup is the rollback path.
            Assert.IsNull(result.Write, "the write step never ran (gate before write)");
            Assert.IsTrue(proj.ExtraSourceFiles.ContainsKey(AuxName), "no partial write — the aux file is still in the project");
            Assert.IsNotNull(result.Backup, "the captured backup is the rollback path (R9)");
        }

        [TestMethod]
        public async Task Idempotence_ApplyThenReRun_ZeroDeltas()
        {
            // D6 idempotence: apply a multi-file merge (aux GENERATED_UPDATED adopted), then re-run the
            // pipeline against the post-merge state with an identical new import — zero changed elements,
            // zero changed aux files; nothing is written (every file skipped as unchanged).
            const string AuxName = "LSBImport-Panels.xenon";

            string mainText = MainText();
            string auxOld = PanelFile("Panel A", "panel v1");
            string auxNew = PanelFile("Panel A", "panel v2");

            var proj = new Project(false, false) { SourceCode = mainText };
            proj.Assets.Add(StubLogo()); // the LordsPrayer element's HCLogo-white asset (the W0.1/W4.4 recipe)
            proj.ExtraSourceFiles[AuxName] = auxOld;

            // Seed the prior snapshot (the state an earlier import left behind): BASE text + aux BASE.
            var prior = MainSnapshot("main.xenon", mainText,
                new Dictionary<string, string> { [AuxName] = auxOld });
            ImportSnapshotCodec.WriteToProject(proj, prior, mainText,
                new Dictionary<string, string> { [AuxName] = auxOld });

            // Run 1: the new import regenerates the same main; the panel definitions changed →
            // GENERATED_UPDATED (adopt by default).
            var run1 = new ReImportResult
            {
                BaseText = mainText,
                CurrentText = proj.SourceCode,
                NewText = mainText,
                BaseElements = MainChunks(mainText),
                NewElements = MainChunks(mainText),
                CurrentAuxFiles = new Dictionary<string, string> { [AuxName] = auxOld },
                NewAuxFiles = new Dictionary<string, string> { [AuxName] = auxNew },
            };

            ReImportDiffReport report1 = ThreeWayChunkDiffer.Diff(run1, ReadSnapshot(proj));
            Assert.AreEqual(ChunkClassification.GENERATED_UPDATED, AuxEntry(report1, AuxName).Classification, "test setup");

            ReImportApplyResult r1 = await ReImportApply.ApplyAsync(proj, report1, "main.xenon", "2.1.0.6-Debug");
            Assert.AreEqual(ReImportApplyStatus.Applied, r1.Status, "run 1 must apply. Errors: " + Describe(r1.Errors));

            string mainAfterRun1 = proj.SourceCode;
            Assert.AreSame(mainText, proj.SourceCode, "the unchanged main file was skipped (reference preserved)");
            Assert.AreEqual(auxNew, proj.ExtraSourceFiles[AuxName], "run 1 adopted the new panel text");

            // The post-merge snapshot rebaselines: the applied aux text is now the recorded BASE.
            ImportSnapshot snapAfter = ReadSnapshot(proj);
            Assert.AreEqual(auxNew, snapAfter.AuxFileContents[AuxName],
                "the post-merge snapshot records the applied aux text as the new BASE");

            // Run 2: an identical new import against the post-merge state → everything UNCHANGED.
            var run2 = new ReImportResult
            {
                BaseText = mainText,
                CurrentText = proj.SourceCode,
                NewText = mainText,
                BaseElements = MainChunks(mainText),
                NewElements = MainChunks(mainText),
                CurrentAuxFiles = new Dictionary<string, string> { [AuxName] = auxNew },
                NewAuxFiles = new Dictionary<string, string> { [AuxName] = auxNew },
            };

            ReImportDiffReport report2 = ThreeWayChunkDiffer.Diff(run2, snapAfter);
            // Zero CHANGES: every tracked entry is UNCHANGED — and no USER_OWNED entries at all, because
            // the post-merge snapshot's el-1 unit covers the whole unmarked file (no uncovered lines).
            Assert.IsTrue(report2.Elements.All(e => e != null && e.Classification == ChunkClassification.UNCHANGED),
                "run 2 sees zero changed elements and zero changed aux files. Got: " +
                string.Join(" ; ", report2.Elements.Where(e => e != null).Select(e => (e.Chunk?.Id ?? "?") + "=" + e.Classification)));

            string mainBeforeRun2 = proj.SourceCode;
            string auxBeforeRun2 = proj.ExtraSourceFiles[AuxName];

            ReImportApplyResult r2 = await ReImportApply.ApplyAsync(proj, report2, "main.xenon", "2.1.0.6-Debug");
            Assert.AreEqual(ReImportApplyStatus.Applied, r2.Status, "run 2 must apply (a no-op). Errors: " + Describe(r2.Errors));

            // Zero writes: every file skipped as unchanged (references preserved), nothing deleted.
            CollectionAssert.AreEqual(new[] { AuxName, "main.xenon" },
                r2.WriteBatch.Files.Select(f => f.Target).ToArray(),
                "run 2 carries one per-file result for each file");
            Assert.IsTrue(r2.WriteBatch.Files.All(f => f.SkippedUnchanged),
                "run 2 wrote nothing — every file is already in its post-write state");
            Assert.HasCount(0, r2.WriteBatch.Deleted, "nothing was deleted in run 2");
            Assert.AreSame(mainBeforeRun2, proj.SourceCode, "the main file's reference is untouched by run 2");
            Assert.AreSame(auxBeforeRun2, proj.ExtraSourceFiles[AuxName], "the aux file's reference is untouched by run 2");

            // The rebaseline is stable: the snapshot still records the same BASE.
            ImportSnapshot snapFinal = ReadSnapshot(proj);
            Assert.AreEqual(mainAfterRun1, snapFinal.BaseText, "the main BASE text is unchanged by run 2");
            Assert.AreEqual(auxNew, snapFinal.AuxFileContents[AuxName], "the aux BASE text is unchanged by run 2");
        }

        #endregion
    }
}
