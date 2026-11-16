using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

using AngleSharp.Dom;

using CommonVersionInfo;
using LutheRun.Elements.Interface;
using LutheRun.Elements.LSB;
using LutheRun.Parsers;
using LutheRun.Parsers.DataModel;
using LutheRun.Pilot;
using LutheRun.ReImport;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace LutheRun.ReImport.Tests
{
    /// <summary>
    /// W3.4 (feature-implementation-plan.md §D4; work item W3.4): <see cref="PipelineRunner"/> —
    /// the re-import pipeline execution: guard (§D4.1 / §10.5) → options materialization (R10) →
    /// fresh <c>LSBParser</c> under the R7 lock (<c>ParseHTML</c> → <c>Serviceify</c> →
    /// <c>CompileToXenon</c> → <c>LoadWebAssets</c>) with the R8 in-memory asset staging callback →
    /// state-based verification → the compile gate → a fully populated <c>ReImportResult</c>.
    /// <para>
    /// Coverage: (a) the pinned-options run over fixture1 reproduces the W1.3 marked golden
    /// byte-for-byte — hermetic, since the fixtures contain no image hymns (<c>LoadWebAssets</c>
    /// therefore does zero network I/O); (b) the R7 lock — concurrent runs both complete valid;
    /// (c) the R8 staging callback — a synthetic <c>IDownloadWebResource</c> element stages assets
    /// in memory (null-bitmap tolerance included) with no network; (d) guard failures and the
    /// swallowed-<c>ParseHTML</c> failure path — no throw, a clean failure state;
    /// (e) options materialization is the exact mirror of capture (hash round-trips).
    /// </para>
    /// </summary>
    [TestClass]
    public class PipelineRunnerTests
    {
        [ClassInitialize]
        public static void ClassInitialize(TestContext context)
        {
            // The Project/compile path dereferences Versioning.Version (XenonLayoutManager.cs:299)
            // — null in a bare test host. Mirror production's 2.1.0.6-Debug.
            Xenon.Versioning.Versioning.SetVersion(new BuildVersion(2, 1, 0, 6, "Debug"));
        }

        static List<string> TempDirs = new List<string>();

        [ClassCleanup]
        public static void ClassCleanup()
        {
            foreach (string dir in TempDirs)
            {
                try
                {
                    Directory.Delete(dir, true);
                }
                catch
                {
                    // best effort
                }
            }
        }

        #region helpers

        /// <summary>Resolves a fixture file under the test output's <c>ReImport\Fixtures</c> directory.</summary>
        static string FixturePath(string name)
        {
            string p = Path.Combine(AppContext.BaseDirectory, "ReImport", "Fixtures", name);
            Assert.IsTrue(File.Exists(p), $"fixture missing: {p}");
            return p;
        }

        static string TempDir()
        {
            string dir = Path.Combine(Path.GetTempPath(), "pipelinerunner_tests_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            TempDirs.Add(dir);
            return dir;
        }

        /// <summary>The locked hermetic option set (same pins as <c>LSBImportSmokeTests</c>/<c>IdempotenceG6Tests</c>).</summary>
        static LSBImportOptions BuildPinnedOptions()
        {
            LSBImportOptions options = new LSBImportOptions();
            options.EmitProvenance = true; // the re-import path: the markers ARE the diff seams
            options.UsePIPHymns = false;
            options.ExpandSermonWithAutoShutdown = false;
            options.FlightPlanning = true;
            options.UseThemedHymns = false;
            options.UseThemedCreeds = false;
            options.OverrideRunWithSubPanelsToUseOnlineVersions = false;
            options.UseComplexReading = false;
            options.OnlyKnownCaptions = true;
            options.WrapConsecuitivePackages = false;
            return options;
        }

        /// <summary>The fixed import timestamp (deterministic snapshot builds).</summary>
        static readonly DateTimeOffset FixedTimestamp = new DateTimeOffset(2026, 11, 10, 12, 0, 0, TimeSpan.Zero);

        /// <summary>
        /// Drives the production pipeline over one fixture and builds the snapshot the production
        /// wiring does (same shape as <c>IdempotenceG6Tests</c>) — the BASE-side input to the runner.
        /// </summary>
        static async Task<ImportSnapshot> BuildSnapshot(string fixtureName)
        {
            string fixturePath = FixturePath(fixtureName);
            LSBParser parser = new LSBParser();
            LSBImportOptions options = BuildPinnedOptions();
            parser.LSBImportOptions = options;
            await parser.ParseHTML(fixturePath);
            parser.Serviceify(options);
            parser.CompileToXenon();

            byte[] htmlBytes = File.ReadAllBytes(fixturePath);
            ImportSnapshot snapshot = ImportSnapshotBuilder.Build(
                parser.ServiceElements,
                parser.XenonText,
                OptionsSnapshot.Capture(options),
                Path.GetFileName(fixturePath),
                Sha256HexBytes(htmlBytes),
                htmlBytes.Length,
                "LSBImport.xenon",
                "2.1.0.6-Debug",
                FixedTimestamp);
            snapshot.BaseText = parser.XenonText; // the reader pairs the base-text entry; the builder leaves it for the reader
            return snapshot;
        }

        static string Sha256HexBytes(byte[] bytes)
        {
            using (System.Security.Cryptography.SHA256 sha = System.Security.Cryptography.SHA256.Create())
            {
                byte[] digest = sha.ComputeHash(bytes);
                return BitConverter.ToString(digest).Replace("-", "").ToLowerInvariant();
            }
        }

        /// <summary>A synchronous <c>IProgress</c> (no SynchronizationContext marshaling) — deterministic phase capture.</summary>
        sealed class ProgressSink : IProgress<string>
        {
            public readonly List<string> Events = new List<string>();
            public void Report(string value) => Events.Add(value);
        }

        /// <summary>
        /// A synthetic <c>IDownloadWebResource</c> element (R8 test double): <c>Images</c> is
        /// pre-populated, and <c>GetResourcesFromLocalOrWeb</c> does nothing — zero local file reads,
        /// zero network I/O.
        /// </summary>
        sealed class FakeWebResourceElement : ILSBElement, IDownloadWebResource
        {
            readonly List<LSBElementHymn.HymnImageLine> _images;

            public FakeWebResourceElement(IEnumerable<LSBElementHymn.HymnImageLine> images)
            {
                _images = images.ToList();
            }

            public string PostsetCmd { get; set; } = "";

            public string DebugString() => "FakeWebResourceElement";

            public string XenonAutoGen(LSBImportOptions o, ref int d, int s, ParsedLSBElement f, Dictionary<string, string> e) => "";

            public IElement SourceHTML => null;

            public BlockType BlockType(LSBImportOptions importOptions) => Pilot.BlockType.HYMN;

            public Task GetResourcesFromLocalOrWeb(string path = "") => Task.CompletedTask;

            public IEnumerable<LSBElementHymn.HymnImageLine> Images => _images;
        }

        #endregion

        #region pipeline runs

        [TestMethod]
        public async Task Run_Fixture1_PinnedOptions_ReproducesW13MarkedGolden()
        {
            string fixture = FixturePath("fixture1-full-service.html");
            OptionsSnapshot options = OptionsSnapshot.Capture(BuildPinnedOptions());
            ImportSnapshot snapshot = await BuildSnapshot("fixture1-full-service.html");
            var sink = new ProgressSink();

            ReImportResult result = await new PipelineRunner().RunAsync(fixture, options, snapshot, progress: sink);

            Assert.IsTrue(result.Succeeded, string.Join("; ", result.Errors));
            string expected = File.ReadAllText(FixturePath("fixture1-marked.xenon"));
            Assert.AreEqual(expected, result.NewText, "fixture1: marked output differs from the W1.3 golden");

            // BASE side: the snapshot's exact text round-trips into the result.
            Assert.AreEqual(snapshot.BaseText, result.BaseText, "BASE text must round-trip from the snapshot");
            Assert.IsTrue(result.BaseElements.Count > 0, "BASE chunks parsed from the snapshot text");
            Assert.IsTrue(result.NewElements.Count > 0, "THEIRS chunks parsed from the new text");

            // Hermetic: fixture1 has no image hymns — zero staged assets, zero network I/O.
            Assert.HasCount(0, result.StagedAssets, "no image hymns in fixture1 — nothing staged");

            // Identity + options preservation.
            Assert.AreEqual("fixture1-full-service.html", result.SourceHtmlFileName);
            Assert.AreEqual(snapshot.SourceHtml.Sha256, result.SourceHtmlSha256, "same file → identical sha");
            Assert.AreEqual(snapshot.SourceHtml.SizeBytes, result.SourceHtmlSizeBytes);
            Assert.AreSame(options, result.OptionsSnapshot, "the run's options snapshot is the one captured for it");

            // Progress phases (§D4.3).
            CollectionAssert.AreEqual(new List<string> { "Parsing", "Serviceifying", "Compiling", "LoadingAssets" }, sink.Events);
        }

        [TestMethod]
        public async Task Run_ConcurrentRuns_R7Lock_BothCompleteValid()
        {
            string fixture = FixturePath("fixture1-full-service.html");
            OptionsSnapshot options = OptionsSnapshot.Capture(BuildPinnedOptions());
            ImportSnapshot snapshot = await BuildSnapshot("fixture1-full-service.html");

            Task<ReImportResult> runA = new PipelineRunner().RunAsync(fixture, options, snapshot);
            Task<ReImportResult> runB = new PipelineRunner().RunAsync(fixture, options, snapshot);
            ReImportResult[] results = await Task.WhenAll(runA, runB);

            Assert.IsTrue(results[0].Succeeded, string.Join("; ", results[0].Errors));
            Assert.IsTrue(results[1].Succeeded, string.Join("; ", results[1].Errors));

            string expected = File.ReadAllText(FixturePath("fixture1-marked.xenon"));
            Assert.AreEqual(expected, results[0].NewText, "run A: element IDs must not be interleaved with run B (R7)");
            Assert.AreEqual(expected, results[1].NewText, "run B: element IDs must not be interleaved with run A (R7)");
        }

        [TestMethod]
        public async Task Run_UnparseableHtml_FailsCleanly_NoThrow()
        {
            string badHtml = Path.Combine(TempDir(), "not-a-service.html");
            File.WriteAllText(badHtml, "this is not an LSB service page at all");

            OptionsSnapshot options = OptionsSnapshot.Capture(BuildPinnedOptions());
            ImportSnapshot snapshot = new ImportSnapshot { BaseText = File.ReadAllText(FixturePath("fixture1-marked.xenon")) };

            ReImportResult result = await new PipelineRunner().RunAsync(badHtml, options, snapshot);

            // ParseHTML swallows exceptions (LSBParser.cs:101) — the failure is a state, not a throw.
            Assert.IsFalse(result.Succeeded);
            Assert.IsTrue(result.Errors.Count > 0, "a failure reason must be recorded");
            Assert.AreEqual("", result.NewText, "no text is accepted from a failed run");
            Assert.IsTrue(result.BaseElements.Count > 0, "BASE chunks still come from the snapshot");
        }

        #endregion

        #region guard (§D4.1, §10.5)

        [TestMethod]
        public void Guard_FailureModes()
        {
            string fixture = FixturePath("fixture1-full-service.html");
            ImportSnapshot ok = new ImportSnapshot { BaseText = "text" };
            ImportSnapshot wrongVersion = new ImportSnapshot { FormatVersion = 99, BaseText = "text" };
            ImportSnapshot noBase = new ImportSnapshot { BaseText = "" };
            string missing = Path.Combine(TempDir(), "missing.html");

            Assert.IsNotNull(PipelineRunner.GuardError("", null), "no path → guard fails");
            Assert.IsNotNull(PipelineRunner.GuardError(missing, ok), "missing HTML → guard fails");
            Assert.IsNotNull(PipelineRunner.GuardError(fixture, null), "no snapshot → guard fails (§10.5: no re-baseline)");
            Assert.IsNotNull(PipelineRunner.GuardError(fixture, wrongVersion), "unknown formatVersion → guard fails (plan §6.2)");
            Assert.IsNotNull(PipelineRunner.GuardError(fixture, noBase), "snapshot without base text → guard fails");
            Assert.IsNull(PipelineRunner.GuardError(fixture, ok), "valid path + snapshot → guard passes");
        }

        #endregion

        #region options materialization (R10 mirror)

        [TestMethod]
        public void MaterializeOptions_CaptureMirror_HashRoundTrips()
        {
            LSBImportOptions original = BuildPinnedOptions();
            original.Macros["GREETING"] = "Welcome, {0}";
            original.Filter.Liturgy = false;
            original.PlannedCameras.Organ = true;
            OptionsSnapshot captured = OptionsSnapshot.Capture(original);

            LSBImportOptions materialized = PipelineRunner.MaterializeOptions(
                captured,
                new Dictionary<string, string> { ["GREETING"] = "Welcome, {0}" });
            OptionsSnapshot recaptured = OptionsSnapshot.Capture(materialized);

            Assert.AreEqual(captured.Sha256, recaptured.Sha256, "materialize must be the exact mirror of capture");
        }

        [TestMethod]
        public void MaterializeOptions_NullInputs_NeverNullMacros()
        {
            LSBImportOptions options = PipelineRunner.MaterializeOptions(null, null);
            Assert.IsNotNull(options.Macros, "XenonGenerator.cs:263 enumerates Macros — it must never be null");
            Assert.HasCount(0, options.Macros);
        }

        #endregion

        #region R8 staging callback

        [TestMethod]
        public async Task Staging_SyntheticWebResource_RecordsAssets_NoNetwork()
        {
            using Bitmap bitmap = new Bitmap(2, 2);
            var images = new List<LSBElementHymn.HymnImageLine>
            {
                new LSBElementHymn.HymnImageLine
                {
                    Bitmap = bitmap,
                    RetinaScreenURL = "https://example.com/a.png",
                    InferedName = "Hymn_A_1",
                },
                // null bitmap — a download that did not land (soft-fail: record the name, skip the bytes)
                new LSBElementHymn.HymnImageLine
                {
                    RetinaScreenURL = "https://example.com/b.png",
                    InferedName = "Hymn_B_1",
                },
            };
            FakeWebResourceElement fake = new FakeWebResourceElement(images);
            LSBParser parser = new LSBParser();
            parser.ServiceElements.Add(new ParsedLSBElement { LSBElement = fake });

            Dictionary<string, StagedAsset> staged = new Dictionary<string, StagedAsset>();
            Action<Bitmap, string, string, string> callback = PipelineRunner.CreateStagingCallback(staged);

            await parser.LoadWebAssets(callback);

            Assert.HasCount(2, staged, "both image lines staged");
            Assert.AreSame(bitmap, staged["Hymn_A_1"].Bitmap, "the bitmap is staged in memory — no project mutation");
            Assert.AreEqual("https://example.com/a.png", staged["Hymn_A_1"].Url);
            Assert.AreEqual("LSB", staged["Hymn_A_1"].Group);
            Assert.IsNull(staged["Hymn_B_1"].Bitmap, "null-bitmap line recorded with no bytes");
        }

        [TestMethod]
        public void Staging_BlankName_Dropped()
        {
            Dictionary<string, StagedAsset> staged = new Dictionary<string, StagedAsset>();
            Action<Bitmap, string, string, string> callback = PipelineRunner.CreateStagingCallback(staged);

            callback(null, "url", "", "LSB");
            callback(null, "url", "   ", "LSB");

            Assert.HasCount(0, staged, "blank asset names are dropped");
        }

        #endregion
    }
}
