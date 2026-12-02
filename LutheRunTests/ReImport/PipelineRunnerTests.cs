using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

using AngleSharp.Dom;
using AngleSharp.Html.Parser;

using CommonVersionInfo;
using LutheRun.Elements.Interface;
using LutheRun.Elements.LSB;
using LutheRun.Generators;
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
    /// state-based verification → the concatenation-consistency gate (element-tracking-v2.plan.md §D1)
    /// → a fully populated <c>ReImportResult</c>.
    /// <para>
    /// Coverage: (a) the pinned-options run over fixture1 reproduces the legacy (unmarked) golden
    /// byte-for-byte (G1, element-tracking-v2.plan.md §D1 — the v2 generated text carries no tracking
    /// markers; unit boundaries come from the emission chunk list) — hermetic, since the fixtures
    /// contain no image hymns (<c>LoadWebAssets</c> therefore does zero network I/O); (b) the R7 lock
    /// — concurrent runs both complete valid;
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
                parser.EmissionChunks,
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
        public async Task Run_Fixture1_PinnedOptions_ReproducesLegacyGolden()
        {
            string fixture = FixturePath("fixture1-full-service.html");
            OptionsSnapshot options = OptionsSnapshot.Capture(BuildPinnedOptions());
            ImportSnapshot snapshot = await BuildSnapshot("fixture1-full-service.html");
            var sink = new ProgressSink();

            ReImportResult result = await new PipelineRunner().RunAsync(fixture, options, snapshot, progress: sink);

            Assert.IsTrue(result.Succeeded, string.Join("; ", result.Errors));
            // G1 (element-tracking-v2.plan.md §D1): the v2 generated text is unmarked — byte-identical to
            // the legacy golden. Unit boundaries come from the emission chunk list, not markers.
            string expected = File.ReadAllText(FixturePath("fixture1-legacy.xenon"));
            Assert.AreEqual(expected, result.NewText, "fixture1: output differs from the legacy (unmarked) golden");

            // BASE side: the snapshot's exact text round-trips into the result; its tracked units become
            // the BASE-side chunk list (no marker parsing — element-tracking-v2.plan.md §D3).
            Assert.AreEqual(snapshot.BaseText, result.BaseText, "BASE text must round-trip from the snapshot");
            Assert.IsTrue(result.BaseElements.Count > 0, "BASE chunks built from the snapshot's tracked units");
            Assert.IsTrue(result.NewElements.Count > 0, "NEW-side chunks built from the emission chunk list");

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

            string expected = File.ReadAllText(FixturePath("fixture1-legacy.xenon"));
            Assert.AreEqual(expected, results[0].NewText, "run A: element IDs must not be interleaved with run B (R7)");
            Assert.AreEqual(expected, results[1].NewText, "run B: element IDs must not be interleaved with run A (R7)");
        }

        [TestMethod]
        public async Task Run_UnparseableHtml_FailsCleanly_NoThrow()
        {
            string badHtml = Path.Combine(TempDir(), "not-a-service.html");
            File.WriteAllText(badHtml, "this is not an LSB service page at all");

            OptionsSnapshot options = OptionsSnapshot.Capture(BuildPinnedOptions());
            // A minimal v2 snapshot: the guard only needs formatVersion + base text; one tracked unit
            // so the BASE-side chunk list is non-empty even though the run itself fails.
            ImportSnapshot snapshot = new ImportSnapshot
            {
                BaseText = File.ReadAllText(FixturePath("fixture1-legacy.xenon")),
                TrackedUnits = new List<TrackedUnit>
                {
                    new TrackedUnit { Kind = TrackedUnit.KindElement, Id = "el-abcd", StartLine = 1, EndLine = 2 },
                },
            };

            ReImportResult result = await new PipelineRunner().RunAsync(badHtml, options, snapshot);

            // ParseHTML swallows exceptions (LSBParser.cs:101) — the failure is a state, not a throw.
            Assert.IsFalse(result.Succeeded);
            Assert.IsTrue(result.Errors.Count > 0, "a failure reason must be recorded");
            Assert.AreEqual("", result.NewText, "no text is accepted from a failed run");
            Assert.IsTrue(result.BaseElements.Count > 0, "BASE chunks still come from the snapshot's tracked units");
        }

        #endregion

        #region aux files (reimport-multifile.plan.md D5)

        /// <summary>
        /// A local panel-lookup server for hermetic online-mode runs (the same pattern as
        /// <c>WebAssetLoadTests.LocalPngServer</c>): serves the resource map at
        /// <c>/ResourceMap.json</c> and each aux file's text under its own path. Binds a random
        /// localhost port (no admin rights needed for loopback prefixes).
        /// </summary>
        sealed class LocalPanelServer : IDisposable
        {
            readonly HttpListener _listener;
            readonly Thread _thread;
            readonly Dictionary<string, string> _resources;

            public string BaseUrl { get; } = "";

            /// <summary>The resource-map JSON served at <c>/ResourceMap.json</c> (set after construction — it embeds <see cref="BaseUrl"/>).</summary>
            public string LookupJson { get; set; } = "[]";

            public LocalPanelServer(Dictionary<string, string> resources)
            {
                _resources = resources;
                Exception? last = null;
                for (int i = 0; i < 10 && _listener == null; i++)
                {
                    int port = Random.Shared.Next(20000, 60000);
                    var l = new HttpListener();
                    l.Prefixes.Add($"http://127.0.0.1:{port}/");
                    try
                    {
                        l.Start();
                        _listener = l;
                        BaseUrl = $"http://127.0.0.1:{port}";
                    }
                    catch (Exception ex)
                    {
                        last = ex;
                        l.Close();
                    }
                }
                if (_listener == null)
                {
                    throw new InvalidOperationException("could not bind a local test server", last);
                }
                _thread = new Thread(ServerLoop) { IsBackground = true, Name = "LocalPanelServer" };
                _thread.Start();
            }

            void ServerLoop()
            {
                while (_listener.IsListening)
                {
                    HttpListenerContext ctx;
                    try
                    {
                        ctx = _listener.GetContext();
                    }
                    catch
                    {
                        return; // listener stopped
                    }
                    try
                    {
                        string path = ctx.Request.Url?.AbsolutePath ?? "";
                        if (path == "/ResourceMap.json")
                        {
                            Respond(ctx, Encoding.UTF8.GetBytes(LookupJson));
                        }
                        else if (_resources.TryGetValue(path, out string text))
                        {
                            Respond(ctx, Encoding.UTF8.GetBytes(text));
                        }
                        else
                        {
                            ctx.Response.StatusCode = 404;
                        }
                    }
                    catch
                    {
                        // client went away; nothing to do
                    }
                    finally
                    {
                        try
                        {
                            ctx.Response.Close();
                        }
                        catch
                        {
                            // best effort
                        }
                    }
                }
            }

            static void Respond(HttpListenerContext ctx, byte[] body)
            {
                ctx.Response.StatusCode = 200;
                ctx.Response.ContentType = "application/octet-stream";
                ctx.Response.ContentLength64 = body.Length;
                ctx.Response.OutputStream.Write(body, 0, body.Length);
            }

            public void Dispose()
            {
                try
                {
                    _listener.Stop();
                }
                catch
                {
                    // best effort
                }
                try
                {
                    _listener.Close();
                }
                catch
                {
                    // best effort
                }
            }
        }

        [TestMethod]
        public async Task Run_OnlineMode_PanelFetchLands_AuxFilesCarriedInResult()
        {
            // Phase A acceptance: the pipeline result carries the run's generated aux files — a fixture
            // HTML exercising online sub-panels, hermetic via the lookup-URL override (a local server
            /// serves the map + the panel text; no external host is involved).
            string panelText = string.Join(Environment.NewLine, new[] { "#define PANEL_A", "#var(\"panel.Title\", \"Panels\")" });
            using (LocalPanelServer server = new LocalPanelServer(new Dictionary<string, string> { ["/panels.xenon"] = panelText }))
            {
                server.LookupJson = "[{\"url\":\"" + server.BaseUrl + "/panels.xenon\",\"filename\":\"LSBImport-Panels.xenon\"}]";

                LSBImportOptions options = BuildPinnedOptions();
                options.OverrideRunWithSubPanelsToUseOnlineVersions = true; // the online sub-panel fetch path
                OptionsSnapshot captured = OptionsSnapshot.Capture(options);
                ImportSnapshot snapshot = await BuildSnapshot("fixture1-full-service.html");

                XenonGenerator.PanelLookupUrlOverride = server.BaseUrl + "/ResourceMap.json";
                ReImportResult result;
                try
                {
                    result = await new PipelineRunner().RunAsync(FixturePath("fixture1-full-service.html"), captured, snapshot);
                }
                finally
                {
                    XenonGenerator.PanelLookupUrlOverride = null; // never leak into other tests
                }

                Assert.IsTrue(result.Succeeded, string.Join("; ", result.Errors));
                Assert.HasCount(1, result.NewAuxFiles, "the run's aux files land in the result");
                Assert.AreEqual(panelText, result.NewAuxFiles["LSBImport-Panels.xenon"], "aux text verbatim (line endings normalized)");
                Assert.IsEmpty(result.Warnings, "a successful fetch records no warning");
            }
        }

        [TestMethod]
        public async Task Run_OnlineMode_FetchFails_WarningRecorded_RunStillSucceeds()
        {
            // Q7: online mode was requested but zero files landed (the generator swallows the network
            // failure) — the run still succeeds; a warning explains why existing panel files will show
            // as REMOVED in the diff ("kept by default, delete if intentional"). A dead local port is
            // used so no external host is involved (the client's retry policy adds a few seconds).
            LSBImportOptions options = BuildPinnedOptions();
            options.OverrideRunWithSubPanelsToUseOnlineVersions = true;
            OptionsSnapshot captured = OptionsSnapshot.Capture(options);
            ImportSnapshot snapshot = await BuildSnapshot("fixture1-full-service.html");

            XenonGenerator.PanelLookupUrlOverride = "http://127.0.0.1:9/ResourceMap.json"; // port 9 (discard): connection refused
            ReImportResult result;
            try
            {
                result = await new PipelineRunner().RunAsync(FixturePath("fixture1-full-service.html"), captured, snapshot);
            }
            finally
            {
                XenonGenerator.PanelLookupUrlOverride = null; // never leak into other tests
            }

            Assert.IsTrue(result.Succeeded, string.Join("; ", result.Errors));
            Assert.HasCount(0, result.NewAuxFiles);
            Assert.HasCount(1, result.Warnings);
            StringAssert.Contains(result.Warnings[0], "online panel fetch failed");
        }

        [TestMethod]
        public async Task Run_LocalPanelMode_BundledPrefabLands_AuxFileCarried()
        {
            // reimport-multifile.plan.md D5: offline sub-panel mode (the default) still lands an aux file —
            // Serviceifier's std-panel-defs prefab writes the bundled panel definitions during compile
            // (hermetic: no network). The result carries it, and no Q7 warning is recorded (no online
            // fetch was requested).
            OptionsSnapshot captured = OptionsSnapshot.Capture(BuildPinnedOptions());
            ImportSnapshot snapshot = await BuildSnapshot("fixture1-full-service.html");

            ReImportResult result = await new PipelineRunner().RunAsync(FixturePath("fixture1-full-service.html"), captured, snapshot);

            Assert.IsTrue(result.Succeeded, string.Join("; ", result.Errors));
            Assert.HasCount(1, result.NewAuxFiles, "the bundled panel definitions land as one aux file");
            Assert.IsNotEmpty(result.NewAuxFiles["LSBImport-Panels.xenon"]);
            Assert.IsEmpty(result.Warnings, "no online fetch was requested → no Q7 warning");
        }

        [TestMethod]
        public async Task Run_NoSubPanels_NoAuxFiles_EmptyDictNoWarnings()
        {
            // Single-file regression gate (reimport-multifile.plan.md D5): sub-panels off in both modes —
            // the run generates no aux files at all: the result's aux set is empty and no warning is
            // recorded (exactly today's behavior). Note RunWithSubPanels=true without the online override
            // still lands the bundled panel file (see Run_LocalPanelMode_… above) — this is the true
            // zero-aux case.
            LSBImportOptions options = BuildPinnedOptions();
            options.RunWithSubPanels = false;
            OptionsSnapshot captured = OptionsSnapshot.Capture(options);
            ImportSnapshot snapshot = await BuildSnapshot("fixture1-full-service.html");

            ReImportResult result = await new PipelineRunner().RunAsync(FixturePath("fixture1-full-service.html"), captured, snapshot);

            Assert.IsTrue(result.Succeeded, string.Join("; ", result.Errors));
            Assert.HasCount(0, result.NewAuxFiles);
            Assert.IsEmpty(result.Warnings);
        }

        #endregion

        #region guard (§D4.1, §10.5)

        [TestMethod]
        public void Guard_FailureModes()
        {
            string fixture = FixturePath("fixture1-full-service.html");
            ImportSnapshot ok = new ImportSnapshot { BaseText = "text" }; // default formatVersion is the current one (2)
            ImportSnapshot v1 = new ImportSnapshot { FormatVersion = 1, BaseText = "text" }; // v1 was never released — refused, no migration
            ImportSnapshot wrongVersion = new ImportSnapshot { FormatVersion = 99, BaseText = "text" };
            ImportSnapshot noBase = new ImportSnapshot { BaseText = "" };
            string missing = Path.Combine(TempDir(), "missing.html");

            Assert.IsNotNull(PipelineRunner.GuardError("", null), "no path → guard fails");
            Assert.IsNotNull(PipelineRunner.GuardError(missing, ok), "missing HTML → guard fails");
            Assert.IsNotNull(PipelineRunner.GuardError(fixture, null), "no snapshot → guard fails (§10.5: no re-baseline)");
            Assert.IsNotNull(PipelineRunner.GuardError(fixture, v1), "formatVersion-1 snapshot → guard fails (v1 was never released; no migration)");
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

        #region R2-5: source DOM bridge (ui-improvement.plan.md)

        /// <summary>A minimal <c>ILSBElement</c> for the bridge tests (unknown types fingerprint on type + index alone).</summary>
        sealed class BridgeTestElement : ILSBElement
        {
            public string PostsetCmd { get; set; } = "";
            public string DebugString() => "";
            public string XenonAutoGen(LSBImportOptions importOptions, ref int indentDepth, int indentSpace, ParsedLSBElement fullInfo, Dictionary<string, string> extraFiles) => "";
            public IElement SourceHTML => null!;
            public BlockType BlockType(LSBImportOptions importOptions) => Pilot.BlockType.HYMN;
        }

        /// <summary>
        /// A one-element service element with a live source DOM node, plus the generator src key the
        /// emission chunk carries (the <see cref="ElementFingerprinter.ShortSrc"/> of the element at
        /// intra-type index <paramref name="intraTypeIndex"/> — the bridge's join key).
        /// </summary>
        static (ParsedLSBElement se, IElement dom, string src) MakeBridgedElement(
            string domId, string innerHtml, int intraTypeIndex = 0)
        {
            var parser = new HtmlParser();
            IDocument doc = parser.ParseDocument("<html><body><div id=\"" + domId + "\">" + innerHtml + "</div></body></html>");
            IElement el = doc.All.First(e => e.Id == domId);

            BridgeTestElement element = new BridgeTestElement();
            ParsedLSBElement se = new ParsedLSBElement
            {
                ElementOrder = 1,
                LSBElement = element,
                Generator = "test",
                SourceElements = new[] { el },
            };

            string src = ElementFingerprinter.ShortSrc(
                ElementFingerprinter.Fingerprint(element, intraTypeIndex));
            return (se, el, src);
        }

        static ImportChunk MakeChunk(string src)
        {
            return new ImportChunk
            {
                Id = "el-" + src.Substring(0, 4),
                SourceFingerprint = src,
            };
        }

        [TestMethod]
        public void Bridge_MatchedChunk_GetsSourceAndPreview()
        {
            (ParsedLSBElement se, IElement dom, string src) = MakeBridgedElement("a", "hello bridge");
            ImportChunk chunk = MakeChunk(src);

            PipelineRunner.BridgeSourceElements(new[] { chunk }, new[] { se });

            Assert.AreSame(dom, chunk.Source, "the live source DOM element lands on the chunk");
            Assert.AreEqual(dom.OuterHtml, chunk.SourceHtmlPreview, "the preview is the source outer HTML");
        }

        [TestMethod]
        public void Bridge_MultiSourceElement_FullMarkupCarriesAllSources()
        {
            // The CopyTitle titlepage shape (Serviceifier.cs:425): ONE element consolidating
            // several source DOM nodes (date caption + occasion caption + acknowledgments),
            // no ParentSourceElement. chunk.Source is a single node (the type holds one
            // IElement) — the FULL markup must therefore live in SourceHtml / SourceHtmlPreview,
            // which the diff window's NEW-side preview renders. Without that, the NEW column
            // showed only the first block while the BASE column showed all three.
            var parser = new HtmlParser();
            IDocument doc = parser.ParseDocument(
                "<html><body>" +
                "<div id=\"date\">15 November 2026</div>" +
                "<div id=\"occasion\">25th Sunday after Pentecost</div>" +
                "<div id=\"acks\">Unless otherwise indicated</div>" +
                "</body></html>");
            IElement date = doc.All.First(e => e.Id == "date");
            IElement occasion = doc.All.First(e => e.Id == "occasion");
            IElement acks = doc.All.First(e => e.Id == "acks");

            BridgeTestElement element = new BridgeTestElement();
            ParsedLSBElement se = new ParsedLSBElement
            {
                ElementOrder = 1,
                LSBElement = element,
                Generator = "test",
                SourceElements = new IElement[] { date, occasion, acks },
            };
            ImportChunk chunk = MakeChunk(
                ElementFingerprinter.ShortSrc(ElementFingerprinter.Fingerprint(element, 0)));

            PipelineRunner.BridgeSourceElements(new[] { chunk }, new[] { se });

            Assert.AreSame(
                date, chunk.Source,
                "Source bridges the FIRST source node (a single IElement can't hold three)");
            Assert.AreEqual(
                date.OuterHtml + occasion.OuterHtml + acks.OuterHtml,
                chunk.SourceHtml,
                "SourceHtml must concatenate ALL source nodes (the titlepage regression)");
            Assert.AreEqual(
                chunk.SourceHtml, chunk.SourceHtmlPreview,
                "below the 4 KB bound the preview is the full markup");
            Assert.IsTrue(
                chunk.SourceHtml.IndexOf("Unless otherwise indicated", StringComparison.Ordinal) >= 0,
                "the third block — the one chunk.Source.OuterHtml drops — must be in the captured markup");
        }

        [TestMethod]
        public void Bridge_NullOrEmptyArguments_NoThrow()
        {
            (ParsedLSBElement se, _, string src) = MakeBridgedElement("a", "x");
            ImportChunk chunk = MakeChunk(src);

            // A throw fails the test (the codebase's no-throw pattern).
            PipelineRunner.BridgeSourceElements(null, null);
            PipelineRunner.BridgeSourceElements(new[] { chunk }, null);
            PipelineRunner.BridgeSourceElements(null, new[] { se });
            PipelineRunner.BridgeSourceElements(new[] { chunk }, new ParsedLSBElement[0]);
            // A null-LSBElement entry (raw XenonCode only) is skipped, not thrown on.
            ParsedLSBElement raw = new ParsedLSBElement { ElementOrder = 1, Generator = "test" };
            PipelineRunner.BridgeSourceElements(new[] { chunk }, new[] { raw });

            Assert.IsNull(chunk.Source, "a chunk with no bridgeable element stays unbridged");
        }

        [TestMethod]
        public void Bridge_UnmatchedChunk_Unchanged()
        {
            (ParsedLSBElement se, IElement dom, string src) = MakeBridgedElement("a", "x");
            ImportChunk chunk = MakeChunk("0123456789abcdef");

            PipelineRunner.BridgeSourceElements(new[] { chunk }, new[] { se });

            Assert.IsNull(chunk.Source, "an unmatched chunk is not bridged");
            Assert.IsTrue(string.IsNullOrEmpty(chunk.SourceHtmlPreview), "an unmatched chunk's preview stays empty");
        }

        [TestMethod]
        public void Bridge_MalformedChunk_Skipped()
        {
            (ParsedLSBElement se, IElement dom, string src) = MakeBridgedElement("a", "x");
            ImportChunk chunk = MakeChunk(src);
            chunk.Malformed = true;

            PipelineRunner.BridgeSourceElements(new[] { chunk }, new[] { se });

            Assert.IsNull(chunk.Source, "malformed chunks are never auto-bridged (plan §7 R2)");
        }

        [TestMethod]
        public void Bridge_AlreadyBridged_StaysUnchanged()
        {
            (ParsedLSBElement se, IElement dom, string src) = MakeBridgedElement("a", "x");
            (ParsedLSBElement se2, IElement dom2, _) = MakeBridgedElement("b", "y");
            ImportChunk chunk = MakeChunk(src);
            chunk.Source = dom2;
            chunk.SourceHtmlPreview = "kept";

            PipelineRunner.BridgeSourceElements(new[] { chunk }, new[] { se });

            Assert.AreSame(dom2, chunk.Source, "an already-populated chunk is left alone (idempotent)");
            Assert.AreEqual("kept", chunk.SourceHtmlPreview);
        }

        [TestMethod]
        public void Bridge_FilteredAndAutoGenElements_NotIndexed()
        {
            (ParsedLSBElement se, IElement dom, string src) = MakeBridgedElement("a", "x");
            se.FilterFromOutput = true;
            ImportChunk chunkA = MakeChunk(src);

            (ParsedLSBElement se2, IElement dom2, string src2) = MakeBridgedElement("b", "y");
            se2.Generator = "XenonAutoGen";
            ImportChunk chunkB = MakeChunk(src2);

            PipelineRunner.BridgeSourceElements(new[] { chunkA, chunkB }, new[] { se, se2 });

            Assert.IsNull(chunkA.Source, "FilterFromOutput elements are not emitted (XenonGenerator.cs:332) — no bridge");
            Assert.IsNull(chunkB.Source, "XenonAutoGen pseudo-elements are never el- chunks — no bridge");
        }

        [TestMethod]
        public void Bridge_PreviewTruncatedAt4KB_ButSourceIsFullDom()
        {
            string longInner = string.Concat(Enumerable.Repeat("lorem ipsum dolor sit amet ", 200)); // ~6.4 KB
            (ParsedLSBElement se, IElement dom, string src) = MakeBridgedElement("big", longInner);
            Assert.IsTrue(dom.OuterHtml.Length > 4 * 1024, "test setup: outer html must exceed the 4 KB bound");
            ImportChunk chunk = MakeChunk(src);

            PipelineRunner.BridgeSourceElements(new[] { chunk }, new[] { se });

            Assert.AreSame(dom, chunk.Source, "Source is the live DOM (unbounded) — serialization is the UI's concern");
            Assert.AreEqual(4 * 1024, chunk.SourceHtmlPreview.Length, "the preview is cut at exactly the 4 KB bound");
            Assert.AreEqual(dom.OuterHtml.Substring(0, 4 * 1024), chunk.SourceHtmlPreview, "the preview is the prefix of the source outer HTML");
        }

        [TestMethod]
        public void Bridge_IntraTypeCounter_DistinguishesSameTypeElements()
        {
            // Two elements of the same fake type: the second is indexed at intra-type index 1
            // (the generator's counter) — each chunk must land on its own element's DOM.
            (ParsedLSBElement seA, IElement el1, string srcA) = MakeBridgedElement("e1", "first");
            (ParsedLSBElement seB, IElement el2, string srcB) = MakeBridgedElement("e2", "second", intraTypeIndex: 1);
            Assert.AreNotEqual(srcA, srcB, "test setup: the intra-type index must change the src key");
            ImportChunk chunkA = MakeChunk(srcA);
            ImportChunk chunkB = MakeChunk(srcB);

            PipelineRunner.BridgeSourceElements(new[] { chunkA, chunkB }, new[] { seA, seB });

            Assert.AreSame(el1, chunkA.Source, "the first element's chunk bridges to the first element's DOM");
            Assert.AreSame(el2, chunkB.Source, "the second element's chunk bridges to the second element's DOM");
        }

        [TestMethod]
        public async Task Bridge_EndToEnd_Fixture1_ElChunksCarrySourceDom()
        {
            // The production path: RunAsync must bridge the parser's live DOM onto the NEW-side
            // emission chunks — the Import Debugger's correlation. Before R2-5, chunk.Source and
            // chunk.SourceHtmlPreview had no production writers and the diff window's NEW-side
            // preview (FullNewHtml) was always empty.
            string fixture = FixturePath("fixture1-full-service.html");
            OptionsSnapshot options = OptionsSnapshot.Capture(BuildPinnedOptions());
            ImportSnapshot snapshot = await BuildSnapshot("fixture1-full-service.html");

            ReImportResult result = await new PipelineRunner().RunAsync(fixture, options, snapshot);

            Assert.IsTrue(result.Succeeded, string.Join("; ", result.Errors));

            var elChunks = result.NewElements
                .Where(c => c != null && !c.Malformed && c.Id != null && c.Id.StartsWith("el-", StringComparison.Ordinal))
                .ToList();
            Assert.IsTrue(elChunks.Count > 0, "fixture1 has element chunks");

            var bridged = elChunks
                .Where(c => c.Source != null && !string.IsNullOrEmpty(c.SourceHtmlPreview))
                .ToList();
            Assert.IsTrue(bridged.Count > 0,
                "the bridge must populate Source/SourceHtmlPreview on at least one el- chunk");

            foreach (ImportChunk c in bridged)
            {
                Assert.IsTrue(c.Source.OuterHtml.Length > 0, "bridged Source must serialize");
                Assert.IsTrue(c.SourceHtmlPreview.Length <= 4 * 1024, "preview capped at the 4 KB bound");
            }
        }

        #endregion
    }
}
