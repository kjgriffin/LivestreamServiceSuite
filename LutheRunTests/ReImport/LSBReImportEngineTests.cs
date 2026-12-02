using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Threading.Tasks;

using CommonVersionInfo;
using LutheRun.Parsers;
using LutheRun.ReImport;
using Microsoft.VisualStudio.TestTools.UnitTesting;

using Xenon.AssetManagment;
using Xenon.SaveLoad;
using Xenon.SlideAssembly;

namespace LutheRun.ReImport.Tests
{
    /// <summary>
    /// W3.5 (feature-implementation-plan.md work item row :465) — the re-import engine facade
    /// (<see cref="LSBReImportEngine"/>) end-to-end: <c>PipelineRunner</c> (W3.4) +
    /// <c>ChunkAligner</c> (W3.1) + <c>ThreeWayChunkDiffer</c> (W3.2) +
    /// <c>AssetDeltaResolver</c> (W3.3) composed over the real fixtures — the Phase 3 exit gate
    /// (plan §8.1: "import → re-import same HTML+options → all UNCHANGED" + "pipeline failure
    /// leaves no project mutation").
    /// <para>
    /// The golden pins were captured from the real engine (probe run, 2026-11-11) and are asserted
    /// here verbatim: Scenario A (fixture1 → fixture2) = 12 UNCHANGED / 2 GENERATED_UPDATED /
    /// 3 ADDED / 1 REMOVED; Scenario B (fixture1 → fixture1) = 15 UNCHANGED (idempotence);
    /// Scenario C (fixture1 → fixture1, FlightPlanning=false) = 12 UNCHANGED / 3 REMOVED pilot
    /// regions + 1 option-change row.
    /// <para>
    /// Phase B (reimport-multifile.plan.md D5): the pinned runs generate one aux file
    /// (<c>LSBImport-Panels.xenon</c> — the local sub-panel blob, a static embedded resource
    /// independent of the HTML and options, so it is byte-identical across the scenarios). The
    /// snapshot records the aux BASE the way the production wiring does (Phase A) and the project
    /// holds the file untouched, so every scenario now carries one more UNCHANGED aux row:
    /// A = 13 UNCHANGED / 2 GENERATED_UPDATED / 3 ADDED / 1 REMOVED, B = 16 UNCHANGED,
    /// C = 13 UNCHANGED / 3 REMOVED (+ 1 option-change row).
    /// </para>
    /// <para>
    /// The hermetic option pins mirror <c>LSBImportSmokeTests</c> (W1.3) — the fixture pipelines
    /// are byte-deterministic, which is what makes the exact pins possible.
    /// </para>
    /// </summary>
    [TestClass]
    public class LSBReImportEngineTests
    {
        public TestContext TestContext { get; set; }

        [ClassInitialize]
        public static void InitializeClass(TestContext _)
        {
            // The Project/compile path dereferences Versioning.Version (XenonLayoutManager.cs:299)
            // — null in a bare test host. Mirror production's 2.1.0.6-Debug.
            Xenon.Versioning.Versioning.SetVersion(new BuildVersion(2, 1, 0, 6, "Debug"));
        }

        #region helpers

        /// <summary>Resolves a fixture file under the test output's <c>ReImport\Fixtures</c> directory.</summary>
        static string FixturePath(string name)
        {
            string p = Path.Combine(AppContext.BaseDirectory, "ReImport", "Fixtures", name);
            Assert.IsTrue(File.Exists(p), $"fixture missing: {p}");
            return p;
        }

        /// <summary>
        /// The current project text for the scenarios — the unmarked golden of the BASE import
        /// (fixture1). v2 pipeline output is always unmarked and byte-identical to the legacy
        /// goldens (G1), so an unchanged project holds exactly this text; the differ's re-anchor
        /// resolves the snapshot's tracked units against it (element-tracking-v2.plan.md §D3/§D4).
        /// </summary>
        static string CurrentText()
        {
            return File.ReadAllText(FixturePath("fixture1-legacy.xenon"));
        }

        /// <summary>Builds the locked hermetic option set (same pins as <c>LSBImportSmokeTests</c>).</summary>
        static LSBImportOptions BuildPinnedOptions(bool flightPlanning)
        {
            LSBImportOptions options = new LSBImportOptions();
            options.UsePIPHymns = false;
            options.ExpandSermonWithAutoShutdown = false;
            options.FlightPlanning = flightPlanning;
            options.UseThemedHymns = false;
            options.UseThemedCreeds = false;
            options.OverrideRunWithSubPanelsToUseOnlineVersions = false;
            options.UseComplexReading = false;
            options.OnlyKnownCaptions = true;
            options.WrapConsecuitivePackages = false;
            return options;
        }

        /// <summary>
        /// The project's current assets (group LSB). The fixture texts reference exactly these
        /// two names, so every scenario's asset delta comes out empty — the pins assert that.
        /// </summary>
        static IEnumerable<ProjectAsset> ProjectAssets()
        {
            return new[]
            {
                new ProjectAsset { Name = "HCLogo-white", Group = "LSB", OriginalPath = @"C:\probe\HCLogo-white.png" },
                new ProjectAsset { Name = "HCChurch-cartoon", Group = "LSB", OriginalPath = @"C:\probe\HCChurch-cartoon.png" },
            };
        }

        static string Sha256Hex(byte[] bytes)
        {
            using (SHA256 sha = SHA256.Create())
            {
                return BitConverter.ToString(sha.ComputeHash(bytes)).Replace("-", "").ToLowerInvariant();
            }
        }

        /// <summary>The fixed import timestamp for the determinism-sensitive assertions.</summary>
        static readonly DateTimeOffset FixedTimestamp = new DateTimeOffset(2026, 11, 10, 12, 0, 0, TimeSpan.Zero);

        /// <summary>
        /// Builds the snapshot the way the production wiring (MainWindow <c>ClickImportService</c>)
        /// does, over an already-run parser: source-HTML name/sha256/size from the file, options
        /// via <c>OptionsSnapshot.Capture</c>, and — Phase A (reimport-multifile.plan.md D4) — the
        /// generated aux-file texts recorded as the aux BASE index. The BASE texts (main + aux) are
        /// then paired the way the reader does (<c>ImportSnapshotCodec.Decode</c>) — the engine's
        /// contract is a snapshot as read from the project.
        /// </summary>
        static ImportSnapshot BuildSnapshot(LSBParser parser, string fixturePath, LSBImportOptions options)
        {
            byte[] htmlBytes = File.ReadAllBytes(fixturePath);
            ImportSnapshot snapshot = ImportSnapshotBuilder.Build(
                parser.ServiceElements,
                parser.EmissionChunks,
                parser.XenonText,
                OptionsSnapshot.Capture(options),
                Path.GetFileName(fixturePath),
                Sha256Hex(htmlBytes),
                htmlBytes.Length,
                "LSBImport.xenon",
                "2.1.0.6-Debug",
                FixedTimestamp,
                parser.ExtraFileContents);

            // Pair the BASE texts the way the reader does — the engine's contract is a snapshot
            // as read from the project.
            snapshot.BaseText = parser.XenonText;
            foreach (var kv in parser.ExtraFileContents)
            {
                snapshot.AuxFileContents[kv.Key] = kv.Value ?? "";
            }
            return snapshot;
        }

        /// <summary>Runs the BASE import pipeline over fixture1 and returns its paired snapshot.</summary>
        static async Task<ImportSnapshot> BuildBaseSnapshot()
        {
            string fixturePath = FixturePath("fixture1-full-service.html");
            LSBParser parser = new LSBParser();
            LSBImportOptions options = BuildPinnedOptions(flightPlanning: true);
            parser.LSBImportOptions = options;
            await parser.ParseHTML(fixturePath);
            parser.Serviceify(options);
            parser.CompileToXenon();
            return BuildSnapshot(parser, fixturePath, options);
        }

        /// <summary>
        /// The project's current aux-file texts (reimport-multifile.plan.md D5) — the pinned runs'
        /// generated panel file held in the project exactly as the import generated it: the panel
        /// blob is a static embedded resource (byte-identical across the scenarios), so with the
        /// recorded BASE every scenario's aux row classifies UNCHANGED.
        /// </summary>
        static Dictionary<string, string> CurrentAuxFiles(ImportSnapshot snapshot)
        {
            return new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["LSBImport-Panels.xenon"] = snapshot.AuxFileContents["LSBImport-Panels.xenon"],
            };
        }

        /// <summary>
        /// One expected report row (plain class with defaults + object initializers — no records;
        /// the defaults mirror the Scenario B / UNCHANGED majority: UNCHANGED, no guess, no hunks,
        /// empty type/block/reason, <see cref="ChunkDecision.Default"/>).
        /// </summary>
        private sealed class ExpectedRow
        {
            public ChunkClassification Cls = ChunkClassification.UNCHANGED;
            public bool Guess = false;
            public string Id = "";
            public string Type = "";
            public string Block = "";
            public int Order = 0;
            public ChunkDecision Decision = ChunkDecision.Default;
            public int Hunks = 0;
            public string Reason = "";
        }

        /// <summary>Pins the whole report element table: count + per-row classification/identity/provenance/decision/hunks/reason.</summary>
        static void AssertRowTable(string label, List<ElementDiff> actual, ExpectedRow[] expected)
        {
            Assert.HasCount(expected.Length, actual, label);
            for (int i = 0; i < expected.Length; i++)
            {
                ExpectedRow e = expected[i];
                ElementDiff d = actual[i];
                string m = $"{label} row {i} (id={d.Chunk?.Id})";
                Assert.AreEqual(e.Cls, d.Classification, m);
                Assert.AreEqual(e.Guess, d.IdentityGuess, m);
                Assert.AreEqual(e.Id, d.Chunk!.Id, m);
                Assert.AreEqual(e.Type, d.Chunk.Type, m);
                Assert.AreEqual(e.Block, d.Chunk.BlockType, m);
                Assert.AreEqual(e.Order, d.Chunk.ElementOrder, m);
                Assert.AreEqual(e.Decision, d.Decision, m);
                Assert.HasCount(e.Hunks, d.Hunks, m);
                Assert.AreEqual(e.Reason, d.ChangeReason, m);
            }
        }

        /// <summary>
        /// Scenario B's 16-row table — the 15 element rows plus the aux-file row (Phase B: the panel
        /// file, untouched in the project → UNCHANGED) — also the expectation for the save→load
        /// round-trip re-import.
        /// </summary>
        static readonly ExpectedRow[] ScenarioBRows =
        {
            new ExpectedRow { Id = "sys:header" },
            new ExpectedRow { Id = "el-e739", Type = "ExternalPrefab", Block = "TITLEPAGE", Order = 0 },
            new ExpectedRow { Id = "el-68a6", Type = "ExternalPrefab", Block = "HYMN_INTRO", Order = 3 },
            new ExpectedRow { Id = "el-ada3", Type = "LSBElementHymn", Block = "HYMN", Order = 4 },
            new ExpectedRow { Id = "sys:pilot-a" },
            new ExpectedRow { Id = "el-5fa2", Type = "LSBElementReading", Block = "READING", Order = 5 },
            new ExpectedRow { Id = "sys:pilot-b" },
            new ExpectedRow { Id = "el-46db", Type = "ExternalPrefab", Block = "MISC_CORPERATE", Order = 6 },
            new ExpectedRow { Id = "el-361b", Type = "LSBElementIsPrefab", Block = "CREED", Order = 7 },
            new ExpectedRow { Id = "sys:pilot-c" },
            new ExpectedRow { Id = "el-0a81", Type = "LSBElementCaption", Block = "SERMON", Order = 8 },
            new ExpectedRow { Id = "el-0fc7", Type = "ExternalPrefab", Block = "HYMN_INTRO", Order = 9 },
            new ExpectedRow { Id = "el-b2d5", Type = "LSBElementHymn", Block = "HYMN", Order = 10 },
            new ExpectedRow { Id = "el-9341", Type = "ExternalPrefab", Block = "TITLEPAGE", Order = 12 },
            new ExpectedRow { Id = "el-b5b2", Type = "ExternalPrefab", Block = "IGNORED", Order = 13 },
            new ExpectedRow { Id = "aux:LSBImport-Panels.xenon", Type = "auxfile" },
        };

        /// <summary>
        /// Scenario A (fixture1 → fixture2) — the full 19-row golden table (probe-pinned 2026-11-11,
        /// 18 element rows + the aux-file row, appended last by the Phase B file pass).
        /// </summary>
        static readonly ExpectedRow[] ScenarioARows =
        {
            new ExpectedRow { Cls = ChunkClassification.GENERATED_UPDATED, Id = "sys:header", Decision = ChunkDecision.AdoptNew, Hunks = 1, Reason = ThreeWayChunkDiffer.ReasonNoSourceChange },
            new ExpectedRow { Cls = ChunkClassification.GENERATED_UPDATED, Guess = true, Id = "el-8cf3", Type = "ExternalPrefab", Block = "TITLEPAGE", Decision = ChunkDecision.AdoptNew, Hunks = 1, Reason = ThreeWayChunkDiffer.ReasonSourceChanged },
            new ExpectedRow { Id = "el-68a6", Type = "ExternalPrefab", Block = "HYMN_INTRO", Order = 3 },
            new ExpectedRow { Id = "el-ada3", Type = "LSBElementHymn", Block = "HYMN", Order = 4 },
            new ExpectedRow { Id = "sys:pilot-a" },
            new ExpectedRow { Cls = ChunkClassification.ADDED, Id = "el-cd11", Type = "LSBElementReading", Block = "READING", Order = 5, Decision = ChunkDecision.AdoptNew, Reason = ThreeWayChunkDiffer.ReasonSourceChanged },
            new ExpectedRow { Id = "sys:pilot-b" },
            new ExpectedRow { Id = "el-46db", Type = "ExternalPrefab", Block = "MISC_CORPERATE", Order = 6 },
            new ExpectedRow { Id = "el-361b", Type = "LSBElementIsPrefab", Block = "CREED", Order = 7 },
            new ExpectedRow { Cls = ChunkClassification.ADDED, Id = "el-ff2b", Type = "ExternalPrefab", Block = "HYMN_INTRO", Order = 8, Decision = ChunkDecision.AdoptNew, Reason = ThreeWayChunkDiffer.ReasonSourceChanged },
            new ExpectedRow { Cls = ChunkClassification.ADDED, Id = "el-ac27", Type = "LSBElementHymn", Block = "HYMN", Order = 9, Decision = ChunkDecision.AdoptNew, Reason = ThreeWayChunkDiffer.ReasonSourceChanged },
            new ExpectedRow { Id = "sys:pilot-c" },
            new ExpectedRow { Guess = true, Id = "el-c745", Type = "LSBElementCaption", Block = "SERMON", Order = 10 },
            new ExpectedRow { Guess = true, Id = "el-01d9", Type = "ExternalPrefab", Block = "HYMN_INTRO", Order = 11 },
            new ExpectedRow { Guess = true, Id = "el-9fb9", Type = "LSBElementHymn", Block = "HYMN", Order = 12 },
            new ExpectedRow { Guess = true, Id = "el-e5d8", Type = "ExternalPrefab", Block = "TITLEPAGE", Order = 14 },
            new ExpectedRow { Guess = true, Id = "el-450a", Type = "ExternalPrefab", Block = "IGNORED", Order = 15 },
            new ExpectedRow { Cls = ChunkClassification.REMOVED, Id = "el-5fa2", Type = "LSBElementReading", Block = "READING", Order = 5, Decision = ChunkDecision.Delete, Reason = ThreeWayChunkDiffer.ReasonSourceChanged },
            new ExpectedRow { Id = "aux:LSBImport-Panels.xenon", Type = "auxfile" },
        };

        /// <summary>
        /// Scenario C (fixture1 → fixture1, FlightPlanning=false) — the pilot regions drop out of
        /// the generated text; the generator emits the elements with block=UNKNOWN (the flight
        /// planner is the block-assignment source) except the deliberately-IGNORED el-b5b2.
        /// </summary>
        static readonly ExpectedRow[] ScenarioCRows =
        {
            new ExpectedRow { Id = "sys:header" },
            new ExpectedRow { Id = "el-e739", Type = "ExternalPrefab", Block = "UNKNOWN", Order = 0 },
            new ExpectedRow { Id = "el-68a6", Type = "ExternalPrefab", Block = "UNKNOWN", Order = 3 },
            new ExpectedRow { Id = "el-ada3", Type = "LSBElementHymn", Block = "UNKNOWN", Order = 4 },
            new ExpectedRow { Id = "el-5fa2", Type = "LSBElementReading", Block = "UNKNOWN", Order = 5 },
            new ExpectedRow { Id = "el-46db", Type = "ExternalPrefab", Block = "UNKNOWN", Order = 6 },
            new ExpectedRow { Id = "el-361b", Type = "LSBElementIsPrefab", Block = "UNKNOWN", Order = 7 },
            new ExpectedRow { Id = "el-0a81", Type = "LSBElementCaption", Block = "UNKNOWN", Order = 8 },
            new ExpectedRow { Id = "el-0fc7", Type = "ExternalPrefab", Block = "UNKNOWN", Order = 9 },
            new ExpectedRow { Id = "el-b2d5", Type = "LSBElementHymn", Block = "UNKNOWN", Order = 10 },
            new ExpectedRow { Id = "el-9341", Type = "ExternalPrefab", Block = "UNKNOWN", Order = 12 },
            new ExpectedRow { Id = "el-b5b2", Type = "ExternalPrefab", Block = "IGNORED", Order = 13 },
            new ExpectedRow { Cls = ChunkClassification.REMOVED, Id = "sys:pilot-a", Decision = ChunkDecision.Delete, Reason = ThreeWayChunkDiffer.ReasonNoSourceChange },
            new ExpectedRow { Cls = ChunkClassification.REMOVED, Id = "sys:pilot-b", Decision = ChunkDecision.Delete, Reason = ThreeWayChunkDiffer.ReasonNoSourceChange },
            new ExpectedRow { Cls = ChunkClassification.REMOVED, Id = "sys:pilot-c", Decision = ChunkDecision.Delete, Reason = ThreeWayChunkDiffer.ReasonNoSourceChange },
            new ExpectedRow { Id = "aux:LSBImport-Panels.xenon", Type = "auxfile" },
        };

        /// <summary>A failed run's report shape: empty diff, all counts zero, no assets, no new text.</summary>
        static void AssertEmptyFailureReport(ReImportDiffReport r)
        {
            Assert.IsFalse(r.Result.Succeeded);
            Assert.AreEqual("", r.Result.NewText);
            Assert.IsEmpty(r.Elements);
            Assert.IsEmpty(r.OptionChanges);
            Assert.AreEqual(0, r.OptionsChangedCount);
            Assert.AreEqual(0, r.UnchangedCount);
            Assert.AreEqual(0, r.GeneratedUpdatedCount);
            Assert.AreEqual(0, r.UserEditedCount);
            Assert.AreEqual(0, r.ConflictCount);
            Assert.AreEqual(0, r.AddedCount);
            Assert.AreEqual(0, r.RemovedCount);
            Assert.AreEqual(0, r.UserOwnedCount);
            Assert.IsEmpty(r.Assets.Added);
            Assert.IsEmpty(r.Assets.Replaced);
            Assert.IsEmpty(r.Assets.Orphans);
        }

        static string NewTestZipPath()
        {
            return Path.Combine(Path.GetTempPath(), "lsbimport_w35_tests_" + Guid.NewGuid().ToString("N"), "test.trusty.zip");
        }

        /// <summary>
        /// <see cref="Project"/> names its load temp dir with second-level precision
        /// (<c>tmpprojassets_newproj_yyyyMMddhhmmss</c>, Project.cs ctor) and
        /// <see cref="System.IO.Compression.ZipArchive.ExtractToDirectory"/> throws when a target file
        /// already exists, so two <c>OpenTrustily</c> calls within the same second collide. Clear the
        /// current-second dir first (and call <c>CleanupResources</c> in finally) to stay deterministic.
        /// </summary>
        static void ResetLoadTempDir()
        {
            string candidate = Path.Combine(Path.GetTempPath(), "tmpprojassets_newproj_" + DateTime.Now.ToString("yyyyMMddhhmmss"));
            if (Directory.Exists(candidate))
            {
                Directory.Delete(candidate, true);
            }
        }

        #endregion

        #region Scenario A — the variant re-import (fixture1 → fixture2)

        [TestMethod]
        public async Task Run_Fixture1ToFixture2_PinsFullDiffReport()
        {
            // The Phase 3 exit gate's "interesting" case: source HTML changed → the diff must show
            // exactly the generated delta (2 GENERATED_UPDATED incl. the header region), the element
            // the variant added (3 ADDED), and the element it dropped (1 REMOVED), with hunks only
            // where the chunk bodies differ.
            string baseText = CurrentText();
            ImportSnapshot snapshot = await BuildBaseSnapshot();
            OptionsSnapshot options = OptionsSnapshot.Capture(BuildPinnedOptions(flightPlanning: true));

            ReImportDiffReport r = await new LSBReImportEngine().RunAsync(
                FixturePath("fixture2-variant-service.html"), baseText, ProjectAssets(), options, snapshot,
                null, null, CurrentAuxFiles(snapshot));

            Assert.IsTrue(r.Result.Succeeded, string.Join(" | ", r.Result.Errors));
            Assert.IsEmpty(r.Result.Errors);

            // --- summary: source HTML identity (shas computed from the fixture bytes, not literals) ---
            Assert.IsTrue(r.SourceHtmlChanged);
            Assert.AreEqual(Sha256Hex(File.ReadAllBytes(FixturePath("fixture1-full-service.html"))), r.SnapshotSourceHtmlSha256);
            Assert.AreEqual(Sha256Hex(File.ReadAllBytes(FixturePath("fixture2-variant-service.html"))), r.NewSourceHtmlSha256);

            // --- summary: the eight classification counts + no options change ---
            // (Phase B: the aux row is UNCHANGED — the panel blob is byte-identical across the runs.)
            Assert.AreEqual(13, r.UnchangedCount);
            Assert.AreEqual(2, r.GeneratedUpdatedCount);
            Assert.AreEqual(0, r.UserEditedCount);
            Assert.AreEqual(0, r.ConflictCount);
            Assert.AreEqual(3, r.AddedCount);
            Assert.AreEqual(1, r.RemovedCount);
            Assert.AreEqual(0, r.UserOwnedCount);
            Assert.AreEqual(0, r.OptionsChangedCount);
            Assert.IsEmpty(r.OptionChanges);

            // --- the full 19-row golden table (order + classification + identity + decision + hunks + reason) ---
            AssertRowTable("A", r.Elements, ScenarioARows);

            // --- hunk anchors for the two GENERATED_UPDATED rows (LineDiff's normative convention) ---
            Hunk headerHunk = r.Elements[0].Hunks[0];
            Assert.IsTrue(headerHunk.IsChange, "A: header hunk must contain a change");
            Assert.AreEqual(1, headerHunk.CurrentStartLine);
            Assert.AreEqual(6, headerHunk.CurrentLineCount);
            Assert.AreEqual(1, headerHunk.NewStartLine);
            Assert.AreEqual(6, headerHunk.NewLineCount);

            Hunk titleHunk = r.Elements[1].Hunks[0];
            Assert.IsTrue(titleHunk.IsChange, "A: titlepage hunk must contain a change");
            Assert.AreEqual(12, titleHunk.CurrentStartLine);
            Assert.AreEqual(7, titleHunk.CurrentLineCount);
            Assert.AreEqual(12, titleHunk.NewStartLine);
            Assert.AreEqual(7, titleHunk.NewLineCount);

            // --- per-classification text invariants (ADDED / REMOVED carry the right side) ---
            ElementDiff added = r.Elements[5]; // el-cd11 (READING added by the variant)
            Assert.AreEqual("", added.BaseText, "A: ADDED has no BASE side");
            Assert.AreEqual("", added.CurrentText, "A: ADDED has no OURS side");
            Assert.IsNotEmpty(added.NewText, "A: ADDED carries the THEIRS body");

            ElementDiff removed = r.Elements[17]; // el-5fa2 (READING dropped by the variant)
            Assert.IsNotEmpty(removed.BaseText, "A: REMOVED carries the BASE body");
            Assert.AreEqual("", removed.NewText, "A: REMOVED has no THEIRS side");
            Assert.IsNotEmpty(removed.CurrentText, "A: REMOVED still present in OURS (surfaced for review; R2-6 default is REMOVE)");

            // --- asset delta: the fixtures reference exactly the two current assets → empty delta ---
            Assert.IsEmpty(r.Assets.Added);
            Assert.IsEmpty(r.Assets.Replaced);
            Assert.IsEmpty(r.Assets.Orphans);
            Assert.IsEmpty(r.Result.StagedAssets, "A: no image hymns → zero staged assets (zero network I/O)");

            // --- the three texts (byte-exact goldens + caller-supplied OURS) ---
            Assert.AreEqual(File.ReadAllText(FixturePath("fixture2-legacy.xenon")), r.Result.NewText, "A: NEW text must be byte-exact fixture2 legacy golden (G1)");
            Assert.AreEqual(File.ReadAllText(FixturePath("fixture1-legacy.xenon")), r.Result.BaseText, "A: BASE text must be byte-exact fixture1 legacy golden (G1)");
            Assert.AreEqual(baseText, r.Result.CurrentText, "A: OURS text is the caller's, verbatim");

            // R10: the captured options instance is carried through by identity.
            Assert.AreSame(options, r.Result.OptionsSnapshot);
        }

        #endregion

        #region Scenario B — idempotence (fixture1 → fixture1)

        [TestMethod]
        public async Task Run_SameHtmlAndOptions_IsAllUnchanged()
        {
            // Plan §8.1: "import → re-import same HTML + options → all UNCHANGED" — the G6
            // guarantee through the full engine (not just the pipeline).
            ImportSnapshot snapshot = await BuildBaseSnapshot();
            OptionsSnapshot options = OptionsSnapshot.Capture(BuildPinnedOptions(flightPlanning: true));

            ReImportDiffReport r = await new LSBReImportEngine().RunAsync(
                FixturePath("fixture1-full-service.html"), CurrentText(), ProjectAssets(), options, snapshot,
                null, null, CurrentAuxFiles(snapshot));

            Assert.IsTrue(r.Result.Succeeded, string.Join(" | ", r.Result.Errors));
            Assert.IsEmpty(r.Result.Errors);

            string sha1 = Sha256Hex(File.ReadAllBytes(FixturePath("fixture1-full-service.html")));
            Assert.IsFalse(r.SourceHtmlChanged, "B: identical source HTML → not changed");
            Assert.AreEqual(sha1, r.SnapshotSourceHtmlSha256);
            Assert.AreEqual(sha1, r.NewSourceHtmlSha256);

            // (Phase B: 15 element rows + the aux row — all UNCHANGED, the G6 guarantee over both files.)
            Assert.AreEqual(16, r.UnchangedCount);
            Assert.AreEqual(0, r.GeneratedUpdatedCount);
            Assert.AreEqual(0, r.UserEditedCount);
            Assert.AreEqual(0, r.ConflictCount);
            Assert.AreEqual(0, r.AddedCount);
            Assert.AreEqual(0, r.RemovedCount);
            Assert.AreEqual(0, r.UserOwnedCount);
            Assert.AreEqual(0, r.OptionsChangedCount);
            Assert.IsEmpty(r.OptionChanges);

            AssertRowTable("B", r.Elements, ScenarioBRows);

            Assert.AreEqual(File.ReadAllText(FixturePath("fixture1-legacy.xenon")), r.Result.NewText, "B: NEW text must be byte-exact fixture1 legacy golden (G1)");

            Assert.IsEmpty(r.Assets.Added);
            Assert.IsEmpty(r.Assets.Replaced);
            Assert.IsEmpty(r.Assets.Orphans);
            Assert.IsEmpty(r.Result.StagedAssets);
        }

        #endregion

        #region Scenario C — options change (FlightPlanning off)

        [TestMethod]
        public async Task Run_FlightPlanningOff_RemovesPilots_AndReportsOptionsDelta()
        {
            // Same source HTML, different options: the flight-planner pilot regions drop out of the
            // generated text (3 REMOVED, unedited → default REMOVE per R2-6) and the options delta
            // carries exactly the FlightPlanning row (plan §D4.2).
            ImportSnapshot snapshot = await BuildBaseSnapshot();
            OptionsSnapshot options = OptionsSnapshot.Capture(BuildPinnedOptions(flightPlanning: false));

            ReImportDiffReport r = await new LSBReImportEngine().RunAsync(
                FixturePath("fixture1-full-service.html"), CurrentText(), ProjectAssets(), options, snapshot,
                null, null, CurrentAuxFiles(snapshot));

            Assert.IsTrue(r.Result.Succeeded, string.Join(" | ", r.Result.Errors));
            Assert.IsEmpty(r.Result.Errors);

            string sha1 = Sha256Hex(File.ReadAllBytes(FixturePath("fixture1-full-service.html")));
            Assert.IsFalse(r.SourceHtmlChanged, "C: identical source HTML → not changed");
            Assert.AreEqual(sha1, r.SnapshotSourceHtmlSha256);
            Assert.AreEqual(sha1, r.NewSourceHtmlSha256);

            // (Phase B: the aux row is UNCHANGED — the panel blob is byte-identical regardless of
            // the FlightPlanning option, which only affects the pilot regions in the main text.)
            Assert.AreEqual(13, r.UnchangedCount);
            Assert.AreEqual(0, r.GeneratedUpdatedCount);
            Assert.AreEqual(0, r.UserEditedCount);
            Assert.AreEqual(0, r.ConflictCount);
            Assert.AreEqual(0, r.AddedCount);
            Assert.AreEqual(3, r.RemovedCount);
            Assert.AreEqual(0, r.UserOwnedCount);

            // --- the options delta: exactly the one changed setting, boxed true→false ---
            Assert.AreEqual(1, r.OptionsChangedCount);
            Assert.HasCount(1, r.OptionChanges);
            OptionChange c = r.OptionChanges[0];
            Assert.AreEqual("FlightPlanning", c.Name);
            Assert.IsTrue((bool)c.Previous, "C: snapshot had FlightPlanning=true");
            Assert.IsFalse((bool)c.Current, "C: this run has FlightPlanning=false");
            Assert.IsFalse(c.AffectsElementCount, "C: persisted-options delta rows carry AffectsElementCount=false (v1 rule)");

            // --- the 15-row golden table (block=UNKNOWN from the flight-planner-less generator; el-b5b2 stays IGNORED) ---
            AssertRowTable("C", r.Elements, ScenarioCRows);

            // --- the pilot blocks are gone from NEW but present in BASE (and still in OURS — kept) ---
            Assert.Contains(">>pilot", r.Result.BaseText, "C: BASE text carries the pilot blocks");
            Assert.DoesNotContain(">>pilot", r.Result.NewText, "C: FlightPlanning=false drops the pilot blocks");
            ElementDiff pilot = r.Elements[12]; // first REMOVED pilot region
            Assert.IsNotEmpty(pilot.CurrentText, "C: the pilot region is still in OURS (surfaced for review; R2-6 default is REMOVE)");

            Assert.IsEmpty(r.Assets.Added);
            Assert.IsEmpty(r.Assets.Replaced);
            Assert.IsEmpty(r.Assets.Orphans);
            Assert.IsEmpty(r.Result.StagedAssets);
        }

        #endregion

        #region TrustySave round-trip — the snapshot survives save→load and the re-import stays idempotent

        [TestMethod]
        public async Task Snapshot_RoundTripsThroughProjectAndTrustySave_ReimportIdempotent()
        {
            // The Phase 3 exit gate's storage path: import → snapshot → WriteToProject →
            // SaveTrustily → OpenTrustily → ReadFromProject → re-import. The reloaded snapshot (with
            // its BaseText paired by the reader) must drive a Scenario-B-equivalent idempotent diff.
            string zip = NewTestZipPath();
            Project loaded = null!;
            try
            {
                // import (the real pinned pipeline)
                string fixturePath = FixturePath("fixture1-full-service.html");
                LSBParser parser = new LSBParser();
                LSBImportOptions importOptions = BuildPinnedOptions(flightPlanning: true);
                parser.LSBImportOptions = importOptions;
                await parser.ParseHTML(fixturePath);
                parser.Serviceify(importOptions);
                parser.CompileToXenon();
                ImportSnapshot snapshot = BuildSnapshot(parser, fixturePath, importOptions);

                // persist exactly the way the production wiring (ClickImportService) does —
                // including the aux-file companion entries (Phase A, reimport-multifile.plan.md D4)
                Project proj = new Project(false, false);
                proj.SourceCode = parser.XenonText;
                ImportSnapshotCodec.WriteToProject(proj, snapshot, parser.XenonText, parser.ExtraFileContents);
                await TrustySave.SaveTrustily(proj, zip, null, "2.1.0.6-Debug");

                ResetLoadTempDir();
                var (project, _, _, _, _) = await TrustySave.OpenTrustily(new BuildVersion(2, 1, 0, 6, "Debug"), zip, null, null);
                loaded = project;

                // read the snapshot back (the reader pairs the BASE text and the aux-file texts)
                ImportSnapshot back = ImportSnapshotCodec.ReadFromProject(loaded);
                Assert.IsFalse(string.IsNullOrEmpty(back.BaseText), "RT: the reader must have paired the base text");
                Assert.IsTrue(
                    back.AuxFileContents.ContainsKey("LSBImport-Panels.xenon"),
                    "RT: the reader must have paired the aux-file BASE text (Phase A companion entry)");

                // re-import against the reloaded snapshot — must be Scenario-B-equivalent
                // (Phase B: 16 UNCHANGED rows — the aux row included)
                OptionsSnapshot options = OptionsSnapshot.Capture(BuildPinnedOptions(flightPlanning: true));
                ReImportDiffReport r = await new LSBReImportEngine().RunAsync(
                    fixturePath, CurrentText(), ProjectAssets(), options, back,
                    null, null, CurrentAuxFiles(back));

                Assert.IsTrue(r.Result.Succeeded, string.Join(" | ", r.Result.Errors));
                string sha1 = Sha256Hex(File.ReadAllBytes(fixturePath));
                Assert.IsFalse(r.SourceHtmlChanged);
                Assert.AreEqual(sha1, r.SnapshotSourceHtmlSha256);
                Assert.AreEqual(sha1, r.NewSourceHtmlSha256);
                Assert.AreEqual(16, r.UnchangedCount);
                Assert.AreEqual(0, r.GeneratedUpdatedCount);
                Assert.AreEqual(0, r.UserEditedCount);
                Assert.AreEqual(0, r.ConflictCount);
                Assert.AreEqual(0, r.AddedCount);
                Assert.AreEqual(0, r.RemovedCount);
                Assert.AreEqual(0, r.UserOwnedCount);
                Assert.AreEqual(0, r.OptionsChangedCount);
                AssertRowTable("RT", r.Elements, ScenarioBRows);
            }
            finally
            {
                loaded?.CleanupResources();
                string? dir = Path.GetDirectoryName(zip);
                if (dir != null && Directory.Exists(dir))
                {
                    Directory.Delete(dir, true);
                }
            }
        }

        #endregion

        #region aux files (reimport-multifile.plan.md D5)

        [TestMethod]
        public async Task Run_NoCurrentAuxFiles_EmptySet_BehavesAsToday()
        {
            // reimport-multifile.plan.md D5: existing callers do not pass currentAuxFiles — the result's
            // CURRENT-side aux set is empty. Phase B: with a recorded aux BASE, no CURRENT side and an
            // unchanged regeneration (this run still generates the panel file, byte-identical), the aux
            // row classifies USER_EDITED keep-default (D3: the user deleted a generated file whose
            // generation is unchanged — keep the deletion, like the element rule for deleted chunks).
            ImportSnapshot snapshot = await BuildBaseSnapshot();
            OptionsSnapshot options = OptionsSnapshot.Capture(BuildPinnedOptions(flightPlanning: true));

            ReImportDiffReport r = await new LSBReImportEngine().RunAsync(
                FixturePath("fixture1-full-service.html"), CurrentText(), ProjectAssets(), options, snapshot);

            Assert.IsTrue(r.Result.Succeeded, string.Join(" | ", r.Result.Errors));
            Assert.IsEmpty(r.Result.CurrentAuxFiles, "no aux files supplied → empty CURRENT-side set");
            Assert.AreEqual(0, r.RemovedCount, "no element or aux row is REMOVED (element pins unchanged)");
            Assert.AreEqual(1, r.UserEditedCount, "the aux row is the only USER_EDITED entry");
            ElementDiff aux = r.Elements[^1];
            Assert.AreEqual("aux:LSBImport-Panels.xenon", aux.Chunk.Id);
            Assert.AreEqual(ChunkClassification.USER_EDITED, aux.Classification);
            Assert.AreEqual(ChunkDecision.KeepCurrent, aux.Decision);
            Assert.AreEqual(ThreeWayChunkDiffer.ReasonUserEditedPanelFile, aux.ChangeReason);
        }

        [TestMethod]
        public async Task Run_CurrentAuxFilesSupplied_CopiedIntoResult_NotAliased()
        {
            // reimport-multifile.plan.md D5: the OURS-side aux texts are caller-supplied, exactly like
            // currentText — copied into the result (a later mutation of the caller's dictionary must not
            // change what was captured), null values land as "". Phase A: the differ does not yet consume
            // them (Phase B), so everything else behaves as today.
            ImportSnapshot snapshot = await BuildBaseSnapshot();
            OptionsSnapshot options = OptionsSnapshot.Capture(BuildPinnedOptions(flightPlanning: true));

            Dictionary<string, string> currentAux = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["LSBImport-Panels.xenon"] = "/// ours panel text",
                ["LSBImport-Extras.xenon"] = null, // a missing file degrades to the empty string
            };

            ReImportDiffReport r = await new LSBReImportEngine().RunAsync(
                FixturePath("fixture1-full-service.html"), CurrentText(), ProjectAssets(), options, snapshot,
                null, null, currentAux);

            Assert.IsTrue(r.Result.Succeeded, string.Join(" | ", r.Result.Errors));
            Assert.HasCount(2, r.Result.CurrentAuxFiles);
            Assert.AreEqual("/// ours panel text", r.Result.CurrentAuxFiles["LSBImport-Panels.xenon"]);
            Assert.AreEqual("", r.Result.CurrentAuxFiles["LSBImport-Extras.xenon"], "null lands as the empty string");

            // copy, not alias: mutating the caller's dictionary after the run must not change the result.
            currentAux["LSBImport-Panels.xenon"] = "mutated";
            Assert.AreEqual("/// ours panel text", r.Result.CurrentAuxFiles["LSBImport-Panels.xenon"]);
        }

        #endregion

        #region guard failures — no diff, no project mutation (plan §10.5)

        [TestMethod]
        public async Task Run_NullSnapshot_GuardBlocks_EmptyReport()
        {
            // Pre-feature projects (no stored snapshot) stay re-import-blocked — plan §10.5: no
            // re-baseline. The report must be empty (no all-REMOVED illusion) and carry the error.
            OptionsSnapshot options = OptionsSnapshot.Capture(BuildPinnedOptions(flightPlanning: true));
            ReImportDiffReport r = await new LSBReImportEngine().RunAsync(
                FixturePath("fixture1-full-service.html"), CurrentText(), ProjectAssets(), options, null);

            Assert.HasCount(1, r.Result.Errors);
            Assert.AreEqual(
                "no import snapshot stored \u2014 re-import is unavailable (plan \u00A710.5: no re-baseline)",
                r.Result.Errors[0]);
            AssertEmptyFailureReport(r);
        }

        [TestMethod]
        public async Task Run_MissingBaseText_GuardBlocks_EmptyReport()
        {
            // A snapshot without its BASE text (e.g. the companion zip entry was lost) is a
            // guard failure — the diff engine must not run on a half-paired snapshot.
            ImportSnapshot snapshot = new ImportSnapshot(); // BaseText defaults to ""
            OptionsSnapshot options = OptionsSnapshot.Capture(BuildPinnedOptions(flightPlanning: true));
            ReImportDiffReport r = await new LSBReImportEngine().RunAsync(
                FixturePath("fixture1-full-service.html"), CurrentText(), ProjectAssets(), options, snapshot);

            Assert.HasCount(1, r.Result.Errors);
            Assert.AreEqual(
                "snapshot is missing its base text \u2014 re-import is unavailable",
                r.Result.Errors[0]);
            AssertEmptyFailureReport(r);
        }

        #endregion
    }
}
