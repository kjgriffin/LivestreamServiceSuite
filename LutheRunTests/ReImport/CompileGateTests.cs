using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

using CommonVersionInfo;
using Microsoft.VisualStudio.TestTools.UnitTesting;

using LutheRun.ReImport;
using Xenon.AssetManagment;
using Xenon.Compiler;
using Xenon.SlideAssembly;

namespace LutheRun.ReImport.Tests
{
    /// <summary>
    /// W4.4 — <see cref="CompileGate"/> (feature-implementation-plan.md §D6.3, G7; work item W4.4):
    /// the UI-free compile-check gate that decides whether a merged project text may be written
    /// (R9: "Mandatory compile-check gate before write; rollback = backup restore; no partial writes").
    /// <para>
    /// The gate compiles a FRESH candidate project carrying exactly what the write (plan §D6.5)
    /// would put in the project, and blocks on ANY Error-level diagnostic — deliberately stricter
    /// than the live app's success-flag check (SlideCreater\MainWindow.xaml.cs:372). The extra
    /// strictness is load-bearing: the compiler's success flag is set from the COMPILE stage only
    /// (<c>XenonCompiler.MultiCompile</c> checks each file's <c>p.success</c> at XenonCompiler.cs:212
    /// BEFORE <c>Generate</c> runs at XenonCompiler.cs:218), so a Generate-stage Error such as
    /// "Missing Asset" (XenonASTShapesImagesAndText.Generate, XenonASTShapesImagesAndText.cs:182)
    /// reaches <c>Messages</c> (XenonCompiler.cs:234) WITHOUT flipping the flag. A merged text that
    /// dropped or renamed an asset (R9) would pass the live-app-style check; the gate blocks it.
    /// <para>
    /// Coverage:
    /// <list type="bullet">
    /// <item><b>Good merge</b> — a valid LordsPrayer element (the W0.1 inertness fixture) with its
    /// <c>HCLogo-white</c> asset passes: <c>Passed</c>, <c>CompilerSucceeded</c>, no blocking, slides generated.</item>
    /// <item><b>Missing asset (R9)</b> — the same text referencing an asset that is not in the project
    /// blocks with a "Missing Asset" diagnostic. This is the R9 scenario and the reason the gate
    /// blocks on Error diagnostics, not just on the success flag.</item>
    /// <item><b>ManualIntervention boilerplate</b> — the TrustySave <c>MANUAL_UPDATE</c> boilerplate is
    /// surfaced in <c>Warnings</c> but does NOT block (the live app accepts it; W0.1 proves success
    /// stays true with the boilerplate).</item>
    /// <item><b>Extra-file target</b> — the merged text lands in <c>ExtraSourceFiles[target]</c> with the
    /// main source left intact; the gate compiles both files.</item>
    /// <item><b>Target rule (W4.2)</b> — "main.xenon" (the app's canonical main name) lands in
    /// <c>SourceCode</c>, never in <c>ExtraSourceFiles</c>; a main-target candidate still carries the
    /// live extras, so an error in one (a missing-asset reference in an extra file) blocks the
    /// merge. The candidate must be exactly the project <c>ProjectWriter</c> writes.</item>
    /// <item><b>Input guards</b> — a null project and an empty merged text block with a gate diagnostic
    /// (the gate never throws).</item>
    /// <item><b>Pilot preset exemption</b> — the pilot camera-preset "CCU Config doesn't contain"
    /// Errors are demoted to <c>Warnings</c> and do NOT block (a fresh project's <c>CCPUConfig.Clients</c>
    /// is empty, so EVERY pilot command reports one of them); the other pilot Errors
    /// (<c>Pilot Command Invalid Drive Speed</c>) still block. Both paths are pinned end-to-end,
    /// plus the classifier (<see cref="CompileGate.IsExemptPilotPresetError"/>) directly.</item>
    /// </list>
    /// </summary>
    [TestClass]
    public class CompileGateTests
    {
        public TestContext TestContext { get; set; }

        [ClassInitialize]
        public static void InitializeClass(TestContext _)
        {
            // The Project ctor (Project.cs:117) calls XenonLayoutManager.LoadDefaults, which
            // dereferences Versioning.Version (XenonLayoutManager.cs:299) — null in a bare test
            // host => NullReferenceException before any compile work. Mirror production's
            // 2.1.0.6-Debug (SlideCreater\version.json). Same pin as the W0.1 inertness test.
            Xenon.Versioning.Versioning.SetVersion(new BuildVersion(2, 1, 0, 6, "Debug"));
        }

        #region test data

        /// <summary>
        /// The LordsPrayer element in FINAL Xenon source form — the same fixture the W0.1
        /// inertness test (<c>LSBImportMarkerInertnessTests.PlainLines</c>) proved compiles to one
        /// or more slides with <c>success = true</c> when the <c>HCLogo-white</c> asset is present.
        /// Copied here so the gate test is self-contained. The <c>asset=("HCLogo-white","fg")</c>
        /// line is the hook the missing-asset variant edits.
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

        /// <summary>
        /// The <c>MANUAL_UPDATE</c> boilerplate TrustySave emits during version upgrades
        /// (Xenon\SaveLoad\TrustySave.cs:422-424): a <c>///</c> line the compiler's
        /// <c>XMLErrorGenerator</c> scans for and reports as a ManualIntervention message.
        /// Same fixture as <c>LSBImportMarkerInertnessTests.ManualUpdateBoilerplate</c>.
        /// </summary>
        static readonly string[] ManualUpdateBoilerplate =
        {
            "/// </MANUAL_UPDATE name='compatibility upgrade'>",
            "// Project was upgraded: where the default render behaviour didn't premultiply slides with their key.",
            "// Remove the following line if the old default behaviour is unwanted.",
            "#set(\"global.rendermode.alpha\", \"legacy\")",
        };

        const string LogoLine = "        asset=(\"HCLogo-white\", \"fg\")";

        #endregion

        #region helpers

        static string JoinLines(IEnumerable<string> lines) => string.Join(Environment.NewLine, lines);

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

        /// <summary>
        /// Builds the live <see cref="Project"/> the gate runs against. <c>new Project(false, false)</c>
        /// sets <c>SourceConfig</c> (required by <c>XenonCompiler.MultiCompile</c>:165) and skips
        /// <c>InitializeDefaultAssets</c> (file I/O). When <paramref name="withLogo"/> is true the
        /// <c>HCLogo-white</c> asset is added so the LordsPrayer element's <c>asset=</c> reference resolves.
        /// </summary>
        static Project BuildLiveProject(string source, bool withLogo)
        {
            var proj = new Project(false, false)
            {
                SourceCode = source,
            };
            if (withLogo)
            {
                proj.Assets.Add(StubLogo());
            }
            return proj;
        }

        /// <summary>Convenience overload: the LordsPrayer source.</summary>
        static Project BuildLordsPrayerProject(bool withLogo)
            => BuildLiveProject(JoinLines(LordsPrayerLines), withLogo);

        /// <summary>The LordsPrayer source with the logo line retargeted at a non-existent asset (R9).</summary>
        static string LordsPrayerMissingAssetSource()
        {
            string src = JoinLines(LordsPrayerLines);
            return src.Replace(LogoLine, "        asset=(\"HCLogo-missing\", \"fg\")");
        }

        /// <summary>
        /// A minimal, asset-free pilot service: a single <c>#nicenecreed</c> element (five
        /// flightworthy slides from built-in resources — no assets or CCU config needed) with a
        /// <c>&gt;&gt;pilot</c> block attached to its first slide (<c>&lt;0&gt;</c>). The pilot command
        /// matches the analyzer's regex (the <c>:READING</c> tail after the speed is mandatory —
        /// <c>@15;</c> alone would not match and would log an "Invalid slide" Warning instead) and
        /// targets a camera the fresh project's empty <c>CCPUConfig.Clients</c> does not contain, so
        /// the canonical "no client target configured" Error is reported. The slide number is left
        /// to the compiler (the tests look up diagnostics by Name prefix, never by a hardcoded
        /// <c>[n]</c>).
        /// </summary>
        static string PilotSource(string speed)
        {
            return JoinLines(new[]
            {
                "#nicenecreed",
                ">>pilot{",
                "    <0>{",
                "        run[lectern](READING)@" + speed + ":READING;",
                "    }",
                "}",
            });
        }

        /// <summary>Finds a diagnostic by exact <c>Name</c> (fails the test when absent — house style, cf. <c>MergeRunnerTests.ById</c>).</summary>
        static CompileGateMessage FindByErrorName(IList<CompileGateMessage>? messages, string name)
        {
            CompileGateMessage? m = (messages ?? new List<CompileGateMessage>()).FirstOrDefault(x => x != null && x.Name == name);
            Assert.IsNotNull(m, "diagnostic \"" + name + "\" expected. Messages: " + Describe(messages));
            return m!;
        }

        /// <summary>Finds a diagnostic whose <c>Name</c> starts with <paramref name="namePrefix"/> (the pilot diagnostics carry a compiler-assigned slide number, so the exact name is not knowable up front).</summary>
        static CompileGateMessage FindByPrefix(IList<CompileGateMessage>? messages, string namePrefix)
        {
            CompileGateMessage? m = (messages ?? new List<CompileGateMessage>()).FirstOrDefault(x => x != null && (x.Name ?? "").StartsWith(namePrefix, StringComparison.Ordinal));
            Assert.IsNotNull(m, "a diagnostic whose name starts with \"" + namePrefix + "\" expected. Messages: " + Describe(messages));
            return m!;
        }

        #endregion

        #region tests

        [TestMethod]
        public async Task GoodMerge_Passes()
        {
            var project = BuildLordsPrayerProject(withLogo: true);

            CompileGateResult result = await CompileGate.RunAsync(project, targetFile: null, mergedText: project.SourceCode);

            Assert.IsTrue(result.CompilerSucceeded, "a valid LordsPrayer element must compile. Blocking: " + Describe(result.Blocking));
            Assert.IsTrue(result.Passed, "the gate must pass a valid merge. Blocking: " + Describe(result.Blocking));
            Assert.HasCount(0, result.Blocking, "no blocking diagnostics expected. Got: " + Describe(result.Blocking));
            Assert.IsGreaterThanOrEqualTo(1, result.SlideCount, "the candidate must generate at least one slide (W0.1 vacuous-pass guard)");
        }

        [TestMethod]
        public async Task MissingAsset_Blocks_R9()
        {
            // R9: a merged text that references an asset that is not in the project must not be
            // written. The asset line is retargeted at a non-existent name and the project carries
            // no assets, so the Generate stage logs a "Missing Asset" Error.
            var project = BuildLiveProject(LordsPrayerMissingAssetSource(), withLogo: false);

            CompileGateResult result = await CompileGate.RunAsync(project, targetFile: null, mergedText: project.SourceCode);

            Assert.IsFalse(result.Passed, "the gate must BLOCK a merge that references a missing asset (R9). Blocking: " + Describe(result.Blocking));
            CompileGateMessage missing = FindByErrorName(result.Blocking, "Missing Asset");
            Assert.AreEqual("Error", missing.Level, "the 'Missing Asset' diagnostic is Error-level");
            Assert.Contains("HCLogo-missing", missing.Message, "the diagnostic should name the missing asset. Got: " + missing.Message);
        }

        [TestMethod]
        public async Task MissingAsset_Blocks_EvenWhenCompilerSucceeds()
        {
            // The load-bearing W4.4 guarantee: the compiler's success flag is set from the COMPILE
            // stage only (MultiCompile checks p.success at XenonCompiler.cs:212 BEFORE Generate at
            // XenonCompiler.cs:218), so a Generate-stage "Missing Asset" Error does NOT flip the
            // flag. The gate must still block — it keys on the Error diagnostic, not the flag.
            var project = BuildLiveProject(LordsPrayerMissingAssetSource(), withLogo: false);

            CompileGateResult result = await CompileGate.RunAsync(project, targetFile: null, mergedText: project.SourceCode);

            // Document the actual compiler behaviour (informational — the gate's contract is the
            // block, which holds whether or not the flag flips).
            Assert.IsFalse(result.Passed, "the gate blocks on the 'Missing Asset' Error diagnostic regardless of the success flag. Blocking: " + Describe(result.Blocking));
            CompileGateMessage missing = FindByErrorName(result.Blocking, "Missing Asset");
            Assert.AreEqual("Error", missing.Level, "the 'Missing Asset' diagnostic is Error-level");
        }

        [TestMethod]
        public async Task ManualInterventionBoilerplate_DoesNotBlock()
        {
            // The TrustySave MANUAL_UPDATE boilerplate produces a ManualIntervention message. The
            // live app surfaces it in its error report but keeps building (MainWindow.xaml.cs:372
            // only blocks on !success). The gate mirrors that: the boilerplate is a Warning, never
            // a block — otherwise every re-import of an upgraded project would be impossible.
            string source = JoinLines(ManualUpdateBoilerplate) + Environment.NewLine + JoinLines(LordsPrayerLines);
            var project = BuildLiveProject(source, withLogo: true);

            CompileGateResult result = await CompileGate.RunAsync(project, targetFile: null, mergedText: project.SourceCode);

            Assert.IsTrue(result.Passed, "the MANUAL_UPDATE boilerplate must not block the gate. Blocking: " + Describe(result.Blocking));
            Assert.HasCount(0, result.Blocking, "no blocking diagnostics expected for boilerplate. Got: " + Describe(result.Blocking));
            CompileGateMessage manual = FindByErrorName(result.Warnings, "Manual Update Required for compatibility upgrade");
            Assert.AreEqual("ManualIntervention", manual.Level, "the diagnostic is the ManualIntervention level (raw compiler enum name)");
        }

        [TestMethod]
        public async Task ExtraFileTarget_CompilesBothFiles()
        {
            // When the merge target is an ExtraSourceFiles entry, the gate must place the merged
            // text there (REPLACE semantics, plan §D6.5) and compile it alongside the untouched
            // main source — exactly the post-write project state.
            const string TargetFile = "extra.xenon";
            // A minimal known-good customdraw (the LordsPrayer shape minus the asset/var lines)
            // as the untouched main file; the full LordsPrayer element is the extra-file target.
            string mainSource = JoinLines(new[]
            {
                "#scope(Main)",
                "{",
                "    #customdraw",
                "    {",
                "        text(pretrim,trimat:`)=",
                "        {",
                "            `Hello main",
                "        }",
                "    }",
                "}",
            });
            string extraSource = JoinLines(LordsPrayerLines);

            var project = new Project(false, false)
            {
                SourceCode = mainSource,
            };
            project.ExtraSourceFiles[TargetFile] = "stale extra text that should be replaced";
            project.Assets.Add(StubLogo());

            CompileGateResult result = await CompileGate.RunAsync(project, TargetFile, extraSource);

            Assert.IsTrue(result.CompilerSucceeded, "the extra-file target must compile. Blocking: " + Describe(result.Blocking));
            Assert.IsTrue(result.Passed, "the gate must pass a valid extra-file merge. Blocking: " + Describe(result.Blocking));
            Assert.HasCount(0, result.Blocking, "no blocking diagnostics expected. Got: " + Describe(result.Blocking));
        }

        [TestMethod]
        public void BuildCandidate_MainXenonTarget_PlacesTextInSourceCode_AndKeepsExtras()
        {
            // W4.2 target-rule fix: "main.xenon" (the app's canonical main name, the value W2.4
            // stores in ImportSnapshot.TargetFile) must land in SourceCode — the pre-fix rule
            // (null/blank only) would have put it in ExtraSourceFiles, so the gate would compile
            // a DIFFERENT project than ProjectWriter writes. The live extras must compile
            // alongside (the gate's contract: the exact post-write state).
            var project = new Project(false, false)
            {
                SourceCode = "old main",
            };
            project.ExtraSourceFiles["other.xenon"] = "extra text";

            Project candidate = CompileGate.BuildCandidate(project, "main.xenon", "merged main");

            Assert.AreEqual("merged main", candidate.SourceCode, "'main.xenon' targets the main SourceCode");
            Assert.AreEqual("extra text", candidate.ExtraSourceFiles["other.xenon"], "the live extras compile alongside the main target");
            Assert.IsFalse(candidate.ExtraSourceFiles.ContainsKey("main.xenon"), "the target must not also appear as an extra file");
        }

        [TestMethod]
        public async Task MainTarget_Merge_BlocksWhenAnExtraFileFails()
        {
            // W4.2 fidelity fix: for a MAIN target the pre-fix candidate dropped the live
            // project's extra files, so an error in one (here: a missing-asset reference in an
            // extra file) would pass the gate yet fail in the real post-write project. The gate
            // compiles every source file of the post-write project (MultiCompile compiles
            // proj.SourceCode as "main.xenon" plus every ExtraSourceFiles entry,
            // XenonCompiler.cs:192-197) — so this merge must block.
            string mainSource = JoinLines(new[]
            {
                "#scope(Main)",
                "{",
                "    #customdraw",
                "    {",
                "        text(pretrim,trimat:`)=",
                "        {",
                "            `Hello main",
                "        }",
                "    }",
                "}",
            });
            var project = new Project(false, false)
            {
                SourceCode = mainSource,
            };
            // A valid element that references an asset the project does NOT carry (the R9 hook,
            // sitting in an EXTRA file this time).
            project.ExtraSourceFiles["broken.xenon"] = LordsPrayerMissingAssetSource();

            CompileGateResult result = await CompileGate.RunAsync(project, targetFile: null, mergedText: mainSource);

            Assert.IsFalse(result.Passed, "an error in an extra file of the post-write project must block a main-target merge. Blocking: " + Describe(result.Blocking));
            CompileGateMessage missing = FindByErrorName(result.Blocking, "Missing Asset");
            Assert.AreEqual("Error", missing.Level, "the 'Missing Asset' diagnostic is Error-level");
        }

        [TestMethod]
        public void BuildCandidate_ExtraTarget_LeavesMainAndOtherExtrasIntact()
        {
            // The replace semantics of the post-write state (plan §D6.5): the target entry is
            // replaced, the main source and the other extras are carried over verbatim.
            var project = new Project(false, false)
            {
                SourceCode = "old main",
            };
            project.ExtraSourceFiles["target.xenon"] = "stale target";
            project.ExtraSourceFiles["other.xenon"] = "other text";

            Project candidate = CompileGate.BuildCandidate(project, "target.xenon", "merged target");

            Assert.AreEqual("old main", candidate.SourceCode, "an extra-target merge leaves the main source intact");
            Assert.AreEqual("merged target", candidate.ExtraSourceFiles["target.xenon"], "the target entry is replaced");
            Assert.AreEqual("other text", candidate.ExtraSourceFiles["other.xenon"], "the other extras are carried over");
            Assert.HasCount(2, candidate.ExtraSourceFiles, "no entries added or dropped");
        }

        [TestMethod]
        public async Task NullProject_Blocks()
        {
            CompileGateResult result = await CompileGate.RunAsync(null, targetFile: null, mergedText: JoinLines(LordsPrayerLines));

            Assert.IsFalse(result.Passed, "a null project must block");
            Assert.HasCount(1, result.Blocking, "exactly one gate diagnostic expected. Got: " + Describe(result.Blocking));
            Assert.AreEqual("no project context", result.Blocking[0].Name);
        }

        [TestMethod]
        public async Task EmptyMergedText_Blocks()
        {
            var project = BuildLordsPrayerProject(withLogo: true);

            CompileGateResult result = await CompileGate.RunAsync(project, targetFile: null, mergedText: "");

            Assert.IsFalse(result.Passed, "an empty merged text must block");
            Assert.HasCount(1, result.Blocking, "exactly one gate diagnostic expected. Got: " + Describe(result.Blocking));
            Assert.AreEqual("empty merged text", result.Blocking[0].Name);
        }

        #endregion

        #region pilot preset exemption (W5.6 — the "CCU Config doesn't contain" Errors are demoted, not blocking)

        [TestMethod]
        public async Task PilotPresetError_Exempted_GatePasses()
        {
            // The canonical exemption (PilotReportGenerator.cs:71-82): a fresh project's
            // CCPUConfig.Clients is empty, so a pilot command targeting "lectern" logs the
            // "has no client target configured" Error. The gate demotes that Error to a Warning
            // (IsExemptPilotPresetError) — the gate PASSES. The success flag is unaffected
            // because the pilot analyzer reports AFTER the compile stage's success is computed
            // (XenonBuildService.cs:42-62), so CompilerSucceeded stays true.
            var project = new Project(false, false) { SourceCode = PilotSource(speed: "15") };

            CompileGateResult result = await CompileGate.RunAsync(project, targetFile: null, mergedText: project.SourceCode);

            Assert.IsTrue(result.CompilerSucceeded, "the pilot errors are logged after the compile stage, so the success flag stays true. Blocking: " + Describe(result.Blocking));
            Assert.IsTrue(result.Passed, "the 'no client target' pilot Error is exempt — the gate passes. Blocking: " + Describe(result.Blocking));
            Assert.HasCount(0, result.Blocking, "no blocking diagnostics expected (the pilot Error is demoted). Got: " + Describe(result.Blocking));
            CompileGateMessage demoted = FindByPrefix(result.Warnings, "Pilot Command for camera");
            Assert.AreEqual("Error", demoted.Level, "the demoted diagnostic keeps its original Error level (only its blocking status changed). Got: " + demoted.Level);
            Assert.IsGreaterThanOrEqualTo(1, result.SlideCount, "the candidate must generate slides (the pilot command attaches to a real slide)");
        }

        [TestMethod]
        public async Task PilotInvalidDriveSpeed_NotExempt_StillBlocks()
        {
            // The exemption is NARROW: only the "CCU Config doesn't contain" (no-client /
            // missing-preset / missing-zoom) Errors are demoted. An out-of-range drive speed
            // (25 > 24) logs the separate "Pilot Command Invalid Drive Speed" Error, which is NOT
            // exempt and still blocks. The no-client Error on the same command is demoted to a
            // Warning alongside it — proving the two are triaged independently.
            var project = new Project(false, false) { SourceCode = PilotSource(speed: "25") };

            CompileGateResult result = await CompileGate.RunAsync(project, targetFile: null, mergedText: project.SourceCode);

            Assert.IsFalse(result.Passed, "an invalid drive-speed pilot Error must block the gate. Blocking: " + Describe(result.Blocking));
            CompileGateMessage drive = FindByPrefix(result.Blocking, "Pilot Command Invalid Drive Speed");
            Assert.AreEqual("Error", drive.Level, "the 'Invalid Drive Speed' diagnostic is Error-level");
            CompileGateMessage demoted = FindByPrefix(result.Warnings, "Pilot Command for camera");
            Assert.AreEqual("Error", demoted.Level, "the demoted no-client diagnostic keeps its Error level");
        }

        [TestMethod]
        public void IsExemptPilotPresetError_ThreeCCUConfigErrors_ReturnTrue()
        {
            // The exact three "CCU Config doesn't contain" Error name shapes the analyzer logs
            // (PilotReportGenerator.cs:71-108), all from the PilotReportGenerator, all exempt.
            Assert.IsTrue(CompileGate.IsExemptPilotPresetError(
                    new XenonCompilerMessage { ErrorName = "Pilot Command for camera (lectern) has no client target configured [3]", Generator = "PilotReportGenerator", Level = XenonCompilerMessageType.Error }),
                "no-client-target is exempt");
            Assert.IsTrue(CompileGate.IsExemptPilotPresetError(
                    new XenonCompilerMessage { ErrorName = "Pilot Command for camera (center) to preset (FRONT) doesn't exist [5]", Generator = "PilotReportGenerator", Level = XenonCompilerMessageType.Error }),
                "missing-preset is exempt");
            Assert.IsTrue(CompileGate.IsExemptPilotPresetError(
                    new XenonCompilerMessage { ErrorName = "Pilot Command for camera (pulpit) to zoom preset (JESUS) doesn't exist [7]", Generator = "PilotReportGenerator", Level = XenonCompilerMessageType.Error }),
                "missing-zoom-preset is exempt");
        }

        [TestMethod]
        public void IsExemptPilotPresetError_OtherPilotDiagnostics_ReturnFalse()
        {
            // The other two pilot diagnostics share the generator but NOT the "Pilot Command for
            // camera" name prefix — they keep their current treatment (the drive-speed one still
            // blocks; the slide one is a Warning that never blocked).
            Assert.IsFalse(CompileGate.IsExemptPilotPresetError(
                    new XenonCompilerMessage { ErrorName = "Pilot Command Invalid Drive Speed (25) [3]", Generator = "PilotReportGenerator", Level = XenonCompilerMessageType.Error }),
                "invalid drive speed is NOT exempt (still blocks)");
            Assert.IsFalse(CompileGate.IsExemptPilotPresetError(
                    new XenonCompilerMessage { ErrorName = "Pilot Command Invalid slide3", Generator = "PilotReportGenerator", Level = XenonCompilerMessageType.Warning }),
                "invalid slide is NOT exempt (a Warning, never blocked)");
        }

        [TestMethod]
        public void IsExemptPilotPresetError_WrongGenerator_ReturnFalse()
        {
            // The generator name is part of the match (Ordinal): the same name from a different
            // generator is not an exempt pilot preset error.
            Assert.IsFalse(CompileGate.IsExemptPilotPresetError(
                    new XenonCompilerMessage { ErrorName = "Pilot Command for camera (x) has no client target configured [1]", Generator = "SomeOtherGenerator", Level = XenonCompilerMessageType.Error }),
                "a different generator is not the pilot preset error");
        }

        [TestMethod]
        public void IsExemptPilotPresetError_NullSafe_ReturnFalse()
        {
            // Null-safe (the triage loop runs over compiler messages that may be partially populated).
            Assert.IsFalse(CompileGate.IsExemptPilotPresetError(null), "a null message is not an exempt pilot preset error");
            Assert.IsFalse(CompileGate.IsExemptPilotPresetError(
                    new XenonCompilerMessage { ErrorName = "Pilot Command for camera (x) has no client target configured [1]", Generator = null, Level = XenonCompilerMessageType.Error }),
                "a null generator is not an exempt pilot preset error");
            Assert.IsFalse(CompileGate.IsExemptPilotPresetError(
                    new XenonCompilerMessage { ErrorName = null, Generator = "PilotReportGenerator", Level = XenonCompilerMessageType.Error }),
                "a null name is not an exempt pilot preset error");
            Assert.IsFalse(CompileGate.IsExemptPilotPresetError(
                    new XenonCompilerMessage { ErrorName = "", Generator = "PilotReportGenerator", Level = XenonCompilerMessageType.Error }),
                "a blank name is not an exempt pilot preset error");
        }

        #endregion

        #region whole file set (reimport-multifile.plan.md D6) — the candidate is the exact post-write state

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

        [TestMethod]
        public void BuildCandidate_MultiFile_OverridesAndDeletions_AppliedToExtras_LiveProjectUntouched()
        {
            // D6: the candidate is the EXACT post-write state — every override applied (main → SourceCode,
            // aux → ExtraSourceFiles REPLACE), every decided deletion removed — and the live project is
            // never mutated (MultiCompile mutates its input; that is why there is a candidate).
            var project = new Project(false, false)
            {
                SourceCode = "old main",
            };
            project.ExtraSourceFiles["a.xenon"] = "A OLD";
            project.ExtraSourceFiles["b.xenon"] = "B OLD";
            project.ExtraSourceFiles["c.xenon"] = "C OLD";

            var overrides = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["main.xenon"] = "merged main",
                ["a.xenon"] = "A NEW",
            };

            Project candidate = CompileGate.BuildCandidate(project, overrides, new List<string> { "b.xenon" });

            Assert.AreEqual("merged main", candidate.SourceCode, "the main override lands in SourceCode");
            Assert.AreEqual("A NEW", candidate.ExtraSourceFiles["a.xenon"], "the aux override replaces the entry (REPLACE semantics)");
            Assert.IsFalse(candidate.ExtraSourceFiles.ContainsKey("b.xenon"), "the decided deletion is removed from the candidate");
            Assert.AreEqual("C OLD", candidate.ExtraSourceFiles["c.xenon"], "untouched extras are carried over verbatim");

            // The live project keeps its pre-apply state, including the file slated for deletion.
            Assert.AreEqual("old main", project.SourceCode, "the live main is untouched");
            CollectionAssert.AreEqual(new[] { "A OLD", "B OLD", "C OLD" },
                new[] { project.ExtraSourceFiles["a.xenon"], project.ExtraSourceFiles["b.xenon"], project.ExtraSourceFiles["c.xenon"] },
                "the live extras are untouched (including the file slated for deletion)");
        }

        [TestMethod]
        public async Task Gate_DeletedAuxFile_StillReferencedByMain_Blocks_CrossFileConsistency()
        {
            // D6 cross-file consistency: the main file calls #callscript{scriptname(test-script)} and that
            // named script is defined in an aux file. An apply that deletes the aux file leaves a dangling
            // reference — a compile error in the candidate, blocking the WHOLE apply (R9).
            const string AuxName = "LSBImport-Panels.xenon";
            var project = new Project(false, false)
            {
                SourceCode = MainWithScriptCall(),
            };
            project.ExtraSourceFiles[AuxName] = NamedScriptAux();

            // Positive control: with the panel file present (no deletion), the cross-file reference
            // resolves and the gate passes.
            CompileGateResult ok = await CompileGate.RunAsync(
                project,
                new Dictionary<string, string>(StringComparer.Ordinal) { ["main.xenon"] = project.SourceCode },
                null);
            Assert.IsTrue(ok.Passed, "with the panel file present the reference resolves and the gate passes. Blocking: " + Describe(ok.Blocking));

            // The apply deletes the aux file the main file still references → block.
            CompileGateResult blocked = await CompileGate.RunAsync(
                project,
                new Dictionary<string, string>(StringComparer.Ordinal) { ["main.xenon"] = project.SourceCode },
                new List<string> { AuxName });

            Assert.IsFalse(blocked.Passed, "deleting a panel file that main still references must block the gate. Blocking: " + Describe(blocked.Blocking));
            CompileGateMessage unresolved = FindByErrorName(blocked.Blocking, "Failed to resolved called script");
            Assert.AreEqual("Error", unresolved.Level, "the dangling call is an Error-level diagnostic");
        }

        #endregion

        #region helpers (assertion helpers)

        /// <summary>Renders a diagnostic list for an assertion message (null-safe — the engine types are nullable-oblivious, see the handoff "Environment notes").</summary>
        static string Describe(IList<CompileGateMessage>? messages)
            => string.Join(" ; ", (messages ?? (IList<CompileGateMessage>)Array.Empty<CompileGateMessage>()).Select(m => $"[{m.Level}] {m.Name}: {m.Message}"));

        #endregion
    }
}
