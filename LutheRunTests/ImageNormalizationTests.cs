using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Net;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

using AngleSharp.Dom;

using LutheRun.Elements.Interface;
using LutheRun.Elements.LSB;
using LutheRun.Parsers;
using LutheRun.Parsers.DataModel;
using LutheRun.Pilot;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace LutheRun.Tests
{
    /// <summary>
    /// fix-import-image-sizes-v2.plan.md RW-1/RW-2/RW-3: the shared image-line pathway — procurement
    /// (D1: keep the LARGER of local vs downloaded by area; D2: offline short-circuit after K=3 hard
    /// failures), planning instead of import-time rescaling (high-res bytes kept as-is, nominal widths
    /// recorded as metadata for a single render-time resize), re-source of undersized lines from their
    /// largest web variant (never upscaled), degrade-without-drop on irreconcilable lines, and the
    /// per-element audit report + machine-readable metadata JSON. Hermetic: bitmaps are built in memory;
    /// the only network I/O goes to a local <see cref="LocalPngServer"/> or a dead port (D2).
    /// </summary>
    [TestClass]
    public class ImageNormalizationTests
    {
        #region helpers

        static Bitmap MakeBitmap(int width, int height)
        {
            var bmp = new Bitmap(width, height, PixelFormat.Format32bppArgb);
            using (Graphics g = Graphics.FromImage(bmp))
            {
                g.Clear(Color.White);
                g.FillRectangle(Brushes.Black, 10, 5, Math.Max(1, width - 20), Math.Max(1, height - 10));
            }
            return bmp;
        }

        static byte[] MakePngBytes(int width, int height)
        {
            using (Bitmap bmp = MakeBitmap(width, height))
            {
                using (MemoryStream ms = new MemoryStream())
                {
                    bmp.Save(ms, ImageFormat.Png);
                    return ms.ToArray();
                }
            }
        }

        /// <summary>The PNG bytes of an existing bitmap — for byte-level "unchanged" comparisons.</summary>
        static byte[] PngBytesOf(Bitmap bmp)
        {
            using (MemoryStream ms = new MemoryStream())
            {
                bmp.Save(ms, ImageFormat.Png);
                return ms.ToArray();
            }
        }

        /// <summary>A line with an in-memory bitmap and no web URLs — zero network I/O.</summary>
        static LSBElementHymn.HymnImageLine LineWithBitmap(string name, int width, int height)
        {
            return new LSBElementHymn.HymnImageLine
            {
                InferedName = name,
                Bitmap = MakeBitmap(width, height),
                LoadedFrom = "test:in-memory",
            };
        }

        /// <summary>
        /// A synthetic <c>IDownloadWebResource</c> element (same shape as the R8 test double in
        /// PipelineRunnerTests): <c>Images</c> is prepopulated and loading does nothing — used to
        /// exercise the parser's shared load+normalize pathway without parsing HTML.
        /// </summary>
        sealed class FakeImageElement : ILSBElement, IDownloadWebResource
        {
            readonly List<LSBElementHymn.HymnImageLine> _images;

            public FakeImageElement(IEnumerable<LSBElementHymn.HymnImageLine> images)
            {
                _images = images.ToList();
            }

            public string PostsetCmd { get; set; } = "";

            public string DebugString() => "FakeImageElement";

            public string XenonAutoGen(LSBImportOptions o, ref int d, int s, ParsedLSBElement f, Dictionary<string, string> e) => "";

            public IElement SourceHTML => null;

            public BlockType BlockType(LSBImportOptions importOptions) => Pilot.BlockType.HYMN;

            public Task GetResourcesFromLocalOrWeb(string path = "") => Task.CompletedTask;

            public IEnumerable<LSBElementHymn.HymnImageLine> Images => _images;
        }

        /// <summary>
        /// Minimal multi-file HTTP server: answers each request with the PNG bytes registered for
        /// its absolute path (404 otherwise). Binds a random localhost port — no admin rights needed.
        /// </summary>
        sealed class LocalPngServer : IDisposable
        {
            readonly HttpListener _listener;
            readonly Thread _thread;
            readonly Dictionary<string, byte[]> _files;

            public string Base { get; } = "";

            public LocalPngServer(Dictionary<string, byte[]> files)
            {
                _files = files;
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
                        Base = $"http://127.0.0.1:{port}/";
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
                _thread = new Thread(ServerLoop) { IsBackground = true, Name = "LocalPngServer" };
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
                        if (_files.TryGetValue(path, out byte[] bytes))
                        {
                            ctx.Response.StatusCode = 200;
                            ctx.Response.ContentType = "image/png";
                            ctx.Response.ContentLength64 = bytes.Length;
                            ctx.Response.OutputStream.Write(bytes, 0, bytes.Length);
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

        #endregion

        #region target selection + planning (no network)

        /// <summary>
        /// RW-2 rule 1: when a clear majority of lines carry the same nominal &lt;img width&gt;, that is
        /// the target — and v2 does NOT rescale anything: every line keeps its high-res bytes as-is,
        /// with the nominal width recorded per asset for a single render-time resize. No network I/O.
        /// </summary>
        [TestMethod]
        public async Task NominalConsensus_TargetIsNominalWidth_AllLinesKeptHighRes_MetadataRecorded_NoNetwork()
        {
            var a = LineWithBitmap("lineA", 900, 45);
            var b = LineWithBitmap("lineB", 1200, 60);
            a.NominalWidth = 800;
            b.NominalWidth = 800;

            LsbNormalizationElementReport entry = await LsbImageLineNormalizer.NormalizeAsync("Test Hymn", new[] { a, b });

            Assert.AreEqual(800, entry.TargetWidth);
            Assert.AreEqual(LsbImageLineNormalizer.ReasonNominal, entry.TargetReason);
            Assert.IsFalse(entry.HasIssues, "keeping high-res must not produce issues");
            // R1: no import-time rescaling — bitmaps are byte-identical to their inputs.
            Assert.AreEqual(900, a.Bitmap.Width);
            Assert.AreEqual(45, a.Bitmap.Height);
            Assert.AreEqual(1200, b.Bitmap.Width);
            Assert.AreEqual(60, b.Bitmap.Height);
            // Metadata: both asset names -> nominal 800.
            CollectionAssert.AreEqual(
                new Dictionary<string, int> { ["lineA"] = 800, ["lineB"] = 800 },
                entry.NominalWidthByAsset);
            Assert.IsTrue(entry.Lines.All(l => l.NominalWidth == 800), "every line record carries the nominal width");
            CollectionAssert.AllItemsAreNotNull(entry.Lines.Select(l => l.Action).ToList());
            Assert.IsTrue(entry.Lines.All(l => l.Action.Contains("kept high-res")),
                $"both lines were wider than the target and must be kept as-is: {string.Join("; ", entry.Lines.Select(l => l.Action))}");
        }

        /// <summary>
        /// RW-2 rule 2: with no nominal consensus, the most common loaded width (clear majority) is the
        /// target; wider lines keep their high-res bytes as-is and every line gets metadata.
        /// </summary>
        [TestMethod]
        public async Task NoNominal_MostCommonLoadedWidth_IsTarget()
        {
            var a = LineWithBitmap("lineA", 400, 20);
            var b = LineWithBitmap("lineB", 400, 20);
            var c = LineWithBitmap("lineC", 900, 45);

            LsbNormalizationElementReport entry = await LsbImageLineNormalizer.NormalizeAsync("Test Hymn", new[] { a, b, c });

            Assert.AreEqual(400, entry.TargetWidth);
            Assert.AreEqual(LsbImageLineNormalizer.ReasonMode, entry.TargetReason);
            Assert.IsFalse(entry.HasIssues);
            // v2: nothing is rescaled — every bitmap keeps its original size.
            Assert.AreEqual(400, a.Bitmap.Width);
            Assert.AreEqual(20, a.Bitmap.Height);
            Assert.AreEqual(400, b.Bitmap.Width);
            Assert.AreEqual(900, c.Bitmap.Width, "the wider line is kept high-res, not downscaled");
            Assert.AreEqual(45, c.Bitmap.Height);
            CollectionAssert.AreEqual(
                new Dictionary<string, int> { ["lineA"] = 400, ["lineB"] = 400, ["lineC"] = 400 },
                entry.NominalWidthByAsset);
        }

        /// <summary>
        /// RW-2 rule 3 + the re-source path: with no consensus at all the target is the largest loaded
        /// width (downscale-only by construction); a line smaller than the target is re-sourced from its
        /// LARGEST web variant (served here by a local HttpListener) and kept AS-IS — never upscaled,
        /// never downscaled.
        /// </summary>
        [TestMethod]
        public async Task NoConsensus_LargestIsTarget_UndersizedLineReSourcedAndKeptAsIs()
        {
            using (LocalPngServer server = new LocalPngServer(new Dictionary<string, byte[]>
                   {
                       ["/print/big.png"] = MakePngBytes(3002, 82),
                   }))
            {
                // D2: the tracker is static and shared — start each download-exercising test clean.
                LSBElementHymn.HymnImageLine.ResetDownloadFailureTracker();

                var small = LineWithBitmap("lineSmall", 150, 40);
                small.PrintURL = server.Base + "print/big.png"; // the largest available variant
                var large = LineWithBitmap("lineLarge", 3002, 82);

                LsbNormalizationElementReport entry = await LsbImageLineNormalizer.NormalizeAsync("Test Hymn", new[] { small, large });

                Assert.AreEqual(3002, entry.TargetWidth);
                Assert.AreEqual(LsbImageLineNormalizer.ReasonLargest, entry.TargetReason);
                Assert.IsFalse(entry.HasIssues, "the re-source must reconcile the undersized line");
                // v2: the re-sourced variant is kept as-is — no downscale happened.
                Assert.AreEqual(3002, small.Bitmap.Width, "undersized line re-sourced from its largest variant");
                Assert.AreEqual(82, small.Bitmap.Height);
                StringAssert.Contains(small.LoadedFrom, "(re-sourced for normalization)");
                StringAssert.Contains(small.LoadedFrom, server.Base + "print/big.png");
                // The large line is untouched.
                Assert.AreEqual(3002, large.Bitmap.Width);
                Assert.AreEqual(82, large.Bitmap.Height);
                // Metadata: both assets -> 3002.
                CollectionAssert.AreEqual(
                    new Dictionary<string, int> { ["lineSmall"] = 3002, ["lineLarge"] = 3002 },
                    entry.NominalWidthByAsset);
            }
        }

        /// <summary>
        /// Degrade, never drop: an undersized line with no usable web variant keeps its original bitmap and
        /// is flagged as an issue in the report (the import proceeds anyway). v2 (D5): it still carries
        /// its nominal width so its siblings stay consistent at render time.
        /// </summary>
        [TestMethod]
        public async Task UndersizedLine_NoWebVariant_DegradesKeepsOriginalBitmap()
        {
            var small = LineWithBitmap("lineSmall", 150, 40); // no URLs at all — LargestWebUrl is empty
            var large = LineWithBitmap("lineLarge", 3002, 82);

            LsbNormalizationElementReport entry = await LsbImageLineNormalizer.NormalizeAsync("Test Hymn", new[] { small, large });

            Assert.AreEqual(3002, entry.TargetWidth);
            Assert.IsTrue(entry.HasIssues);
            Assert.AreEqual(150, small.Bitmap.Width, "the original bitmap must be kept (never dropped)");
            LsbNormalizationLineRecord record = entry.Lines.Single(l => l.AssetName == "lineSmall");
            Assert.IsTrue(record.IsIssue);
            StringAssert.Contains(record.Action, "DEGRADED");
            // D5: the degraded line still carries its nominal width.
            Assert.AreEqual(3002, record.NominalWidth);
            Assert.AreEqual(3002, entry.NominalWidthByAsset["lineSmall"]);
        }

        /// <summary>A single line has no siblings to compare — it is kept as-is and no target/metadata is recorded.</summary>
        [TestMethod]
        public async Task SingleLine_NoNormalization()
        {
            var only = LineWithBitmap("lineOnly", 123, 7);

            LsbNormalizationElementReport entry = await LsbImageLineNormalizer.NormalizeAsync("Test Hymn", new[] { only });

            Assert.AreEqual(0, entry.TargetWidth);
            StringAssert.Contains(entry.TargetReason, "single line");
            Assert.IsFalse(entry.HasIssues);
            Assert.AreEqual(123, only.Bitmap.Width);
            Assert.AreEqual(7, only.Bitmap.Height);
            StringAssert.Contains(entry.Lines.Single().Action, "kept");
            // v2: single-line elements have no siblings to normalize — no metadata recorded.
            Assert.AreEqual(0, entry.NominalWidthByAsset.Count);
        }

        #endregion

        #region shared parser pathway (sourceurl chain + report assembly)

        /// <summary>
        /// The asset sourceurl chain is screen-first (<c>ScreenURL ?? RetinaScreenURL ?? LocalPath</c>) —
        /// identity/provenance for the asset, keeping auto-save recovery working. Exercised through the
        /// shared pathway (<c>LoadAssetsForElement</c>) with synthetic elements; also verifies the report
        /// is assembled per element (type-name fallback when the element has no caption) and that the
        /// machine-readable metadata JSON round-trips from it (RW-3).
        /// </summary>
        [TestMethod]
        public async Task SharedPathway_SourceUrlScreenFirst_ThenRetina_ThenLocalPath()
        {
            var screenAndRetina = LineWithBitmap("a", 10, 5);
            screenAndRetina.ScreenURL = "http://example/screen.png";
            screenAndRetina.RetinaScreenURL = "http://example/retina.png";
            screenAndRetina.LocalPath = "local-a.png";

            var retinaOnly = LineWithBitmap("b", 10, 5);
            retinaOnly.RetinaScreenURL = "http://example/retina-b.png";
            retinaOnly.LocalPath = "local-b.png";

            var localOnly = LineWithBitmap("c", 10, 5);
            localOnly.LocalPath = "local-c.png";

            LSBParser parser = new LSBParser();
            List<string> deliveredUrls = new List<string>();
            await parser.LoadAssetsForElement(
                (bitmap, sourceurl, name, group) => deliveredUrls.Add(sourceurl),
                new ILSBElement[]
                {
                    new FakeImageElement(new[] { screenAndRetina }),
                    new FakeImageElement(new[] { retinaOnly }),
                    new FakeImageElement(new[] { localOnly }),
                });

            CollectionAssert.AreEqual(
                new List<string> { "http://example/screen.png", "http://example/retina-b.png", "local-c.png" },
                deliveredUrls,
                "sourceurl must be screen-first, then retina, then the local path");

            Assert.IsNotNull(parser.NormalizationReport, "the shared pathway must always build a report");
            CollectionAssert.AreEqual(
                new List<string> { "FakeImageElement", "FakeImageElement", "FakeImageElement" },
                parser.NormalizationReport.Elements.Select(e => e.ElementName).ToList(),
                "elements without a caption fall back to their type name");

            // RW-3: the metadata JSON is built from the same report. These single-line fakes have no
            // normalization, so assets must be empty but the envelope well-formed.
            string metaJson = parser.NormalizationReport.BuildMetadataJson();
            using (var doc = JsonDocument.Parse(metaJson))
            {
                Assert.AreEqual(1, doc.RootElement.GetProperty("format").GetInt32());
                var assets = doc.RootElement.GetProperty("assets");
                Assert.AreEqual(JsonValueKind.Object, assets.ValueKind);
                Assert.AreEqual(0, assets.EnumerateObject().Count(), "single-line elements record no nominal widths");
            }
        }

        #endregion

        #region loader — D1 procurement (larger of local vs web) + D2 offline short-circuit

        /// <summary>
        /// The web fallback of the shared loader prefers the LARGEST size available for best quality
        /// (print &gt; retina &gt; screen) — verified against a local HttpListener serving three variants.
        /// </summary>
        [TestMethod]
        public void Loader_NoLocalFile_FallsBackToLargestVariantFirst()
        {
            using (LocalPngServer server = new LocalPngServer(new Dictionary<string, byte[]>
                   {
                       ["/print/big.png"] = MakePngBytes(300, 60),
                       ["/retina/med.png"] = MakePngBytes(200, 40),
                       ["/screen/small.png"] = MakePngBytes(100, 20),
                   }))
            {
                // D2: the tracker is static and shared — start each download-exercising test clean.
                LSBElementHymn.HymnImageLine.ResetDownloadFailureTracker();

                string dir = Path.Combine(Path.GetTempPath(), "imgnorm_" + Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(dir);

                var line = new LSBElementHymn.HymnImageLine
                {
                    InferedName = "line",
                    LocalPath = "does-not-exist-locally.png",
                    PrintURL = server.Base + "print/big.png",
                    RetinaScreenURL = server.Base + "retina/med.png",
                    ScreenURL = server.Base + "screen/small.png",
                };

                line.GetResourcesFromLocalOrWeb(dir).Wait();

                Assert.IsNotNull(line.Bitmap, "the web fallback must load a bitmap");
                Assert.AreEqual(300, line.Bitmap.Width, "print (largest) variant must be fetched first");
                Assert.AreEqual(60, line.Bitmap.Height);
                StringAssert.Contains(line.LoadedFrom, server.Base + "print/big.png", "provenance must record the URL actually fetched");
                Directory.Delete(dir, true);
            }
        }

        /// <summary>
        /// RW-1e / D1: when BOTH a local file and a web variant exist, the LARGER one by area wins — even
        /// though the local copy is read first. Provenance records the comparison and the winner.
        /// </summary>
        [TestMethod]
        public void Loader_LocalSmaller_WebLarger_DownloadedWins()
        {
            using (LocalPngServer server = new LocalPngServer(new Dictionary<string, byte[]>
                   {
                       ["/print/big.png"] = MakePngBytes(3002, 82),
                   }))
            {
                LSBElementHymn.HymnImageLine.ResetDownloadFailureTracker();

                string dir = Path.Combine(Path.GetTempPath(), "imgnorm_" + Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(dir);
                File.WriteAllBytes(Path.Combine(dir, "local.png"), MakePngBytes(480, 13));

                var line = new LSBElementHymn.HymnImageLine
                {
                    InferedName = "line",
                    LocalPath = "local.png",
                    PrintURL = server.Base + "print/big.png",
                };

                line.GetResourcesFromLocalOrWeb(dir).Wait();

                Assert.IsNotNull(line.Bitmap);
                Assert.AreEqual(3002, line.Bitmap.Width, "the larger web variant must win over the local copy");
                Assert.AreEqual(82, line.Bitmap.Height);
                StringAssert.Contains(line.LoadedFrom, "local+web: kept larger");
                StringAssert.Contains(line.LoadedFrom, "→ web");
                Directory.Delete(dir, true);
            }
        }

        /// <summary>
        /// RW-1e / D1: when the local copy is LARGER by area than the downloaded variant, it is kept and
        /// nothing replaces it (the download still happens — that's the accepted traffic of D1).
        /// </summary>
        [TestMethod]
        public void Loader_LocalLarger_WebSmaller_LocalWins()
        {
            using (LocalPngServer server = new LocalPngServer(new Dictionary<string, byte[]>
                   {
                       ["/screen/small.png"] = MakePngBytes(100, 20), // area 2000 < local's 6240
                   }))
            {
                LSBElementHymn.HymnImageLine.ResetDownloadFailureTracker();

                string dir = Path.Combine(Path.GetTempPath(), "imgnorm_" + Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(dir);
                File.WriteAllBytes(Path.Combine(dir, "local.png"), MakePngBytes(480, 13));

                var line = new LSBElementHymn.HymnImageLine
                {
                    InferedName = "line",
                    LocalPath = "local.png",
                    PrintURL = server.Base + "screen/small.png",
                };

                line.GetResourcesFromLocalOrWeb(dir).Wait();

                Assert.IsNotNull(line.Bitmap);
                Assert.AreEqual(480, line.Bitmap.Width, "the larger local copy must be kept");
                Assert.AreEqual(13, line.Bitmap.Height);
                StringAssert.Contains(line.LoadedFrom, "local+web: kept larger");
                StringAssert.Contains(line.LoadedFrom, "→ local");
                // Release the GDI+ file handle before deleting the temp dir (Windows keeps it open).
                try { line.Bitmap?.Dispose(); } catch { /* best effort */ }
                Directory.Delete(dir, true);
            }
        }

        /// <summary>
        /// RW-1e / D1: equal area is a deterministic tie — the local copy wins (no replacement).
        /// </summary>
        [TestMethod]
        public void Loader_EqualArea_LocalKept()
        {
            using (LocalPngServer server = new LocalPngServer(new Dictionary<string, byte[]>
                   {
                       ["/other.png"] = MakePngBytes(10, 20), // area 200 == local's 20x10
                   }))
            {
                LSBElementHymn.HymnImageLine.ResetDownloadFailureTracker();

                string dir = Path.Combine(Path.GetTempPath(), "imgnorm_" + Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(dir);
                File.WriteAllBytes(Path.Combine(dir, "local.png"), MakePngBytes(20, 10));

                var line = new LSBElementHymn.HymnImageLine
                {
                    InferedName = "line",
                    LocalPath = "local.png",
                    PrintURL = server.Base + "other.png",
                };

                line.GetResourcesFromLocalOrWeb(dir).Wait();

                Assert.IsNotNull(line.Bitmap);
                Assert.AreEqual(20, line.Bitmap.Width, "on an area tie the local copy is kept deterministically");
                Assert.AreEqual(10, line.Bitmap.Height);
                StringAssert.Contains(line.LoadedFrom, "→ local");
                // Release the GDI+ file handle before deleting the temp dir (Windows keeps it open).
                try { line.Bitmap?.Dispose(); } catch { /* best effort */ }
                Directory.Delete(dir, true);
            }
        }

        /// <summary>
        /// RW-1e / D2: offline short-circuit — with a dead port (no server), the first K=3 lines attempt
        /// and fail their download; every line after that skips the attempt entirely and uses its local
        /// copy immediately. All lines end up loaded from disk and the import never throws.
        /// </summary>
        [TestMethod]
        public void Loader_Offline_ShortCircuitAfterKFailures_UsesLocalCopies()
        {
            LSBElementHymn.HymnImageLine.ResetDownloadFailureTracker();

            string dir = Path.Combine(Path.GetTempPath(), "imgnorm_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            for (int i = 0; i < 5; i++)
            {
                File.WriteAllBytes(Path.Combine(dir, $"line{i}.png"), MakePngBytes(480, 13));
            }

            // Port 1 on loopback is closed — every attempt is a hard connection failure (the shared
            // client's retry policy burns ~7s per line before it surfaces; that's the cost D2 bounds).
            string deadUrl = "http://127.0.0.1:1/line.png";
            var lines = new List<LSBElementHymn.HymnImageLine>();
            for (int i = 0; i < 5; i++)
            {
                lines.Add(new LSBElementHymn.HymnImageLine
                {
                    InferedName = "line" + i,
                    LocalPath = $"line{i}.png",
                    PrintURL = deadUrl,
                });
            }

            // Await sequentially so the tracker's K-boundary is exercised deterministically.
            foreach (var line in lines)
            {
                line.GetResourcesFromLocalOrWeb(dir).Wait();
            }

            Assert.AreEqual(LSBElementHymn.HymnImageLine.DownloadFailureShortCircuitThreshold, 3, "K=3 is the documented threshold");
            Assert.IsTrue(LSBElementHymn.HymnImageLine.ShouldSkipDownload(),
                "after K consecutive hard failures the tracker must short-circuit further downloads");

            foreach (var line in lines)
            {
                Assert.IsNotNull(line.Bitmap, $"line '{line.InferedName}' must have loaded its local copy");
                Assert.AreEqual(480, line.Bitmap.Width);
                Assert.AreEqual(13, line.Bitmap.Height);
                Assert.IsTrue(line.LoadedFrom.StartsWith("local:"),
                    $"line '{line.InferedName}' must be served from disk (no successful download): {line.LoadedFrom}");
            }

            // Release the GDI+ file handles before deleting the temp dir (Windows keeps them open).
            foreach (var line in lines)
            {
                try { line.Bitmap?.Dispose(); } catch { /* best effort */ }
            }
            Directory.Delete(dir, true);
        }

        #endregion

        #region never-throw guarantees

        /// <summary>
        /// Never-throw guarantee: a disposed bitmap is audited as an issue (not an exception), and the
        /// healthy sibling line is untouched by its fault.
        /// </summary>
        [TestMethod]
        public async Task DisposedBitmap_NeverThrows()
        {
            var disposed = new LSBElementHymn.HymnImageLine
            {
                InferedName = "lineDisposed",
                Bitmap = MakeBitmap(10, 5),
                LoadedFrom = "test:in-memory",
            };
            disposed.Bitmap.Dispose();
            var healthy = LineWithBitmap("lineHealthy", 400, 20);

            LsbNormalizationElementReport entry = await LsbImageLineNormalizer.NormalizeAsync("Test Hymn", new[] { disposed, healthy });

            Assert.IsTrue(entry.HasIssues, "the disposed line must be audited as an issue");
            LsbNormalizationLineRecord record = entry.Lines.Single(l => l.AssetName == "lineDisposed");
            Assert.IsTrue(record.IsIssue);
            StringAssert.Contains(record.Action, "no usable bitmap");
            Assert.AreEqual(400, healthy.Bitmap.Width, "the healthy line is untouched by the sibling's fault");
        }

        #endregion

        #region report rendering + metadata JSON

        /// <summary>
        /// The stored/viewed text is the full per-element audit: header with counts, each element's target
        /// and reason, every line's provenance/sizes/action (with the nominal width when recorded), and
        /// either the issues list or an explicit none. Also pins the v2 rule wording and that a clean run
        /// yields well-formed metadata JSON with empty assets.
        /// </summary>
        [TestMethod]
        public void Report_ToText_FullAudit()
        {
            var report = new LsbNormalizationReport
            {
                SourceHtmlName = "service.html",
            };
            var element = new LsbNormalizationElementReport
            {
                ElementName = "Hymn 123",
                TargetWidth = 800,
                TargetReason = LsbImageLineNormalizer.ReasonNominal,
            };
            element.Lines.Add(new LsbNormalizationLineRecord
            {
                AssetName = "lineA",
                LoadedFrom = "web:http://example/a.png",
                OriginalWidth = 900,
                OriginalHeight = 45,
                FinalWidth = 900,
                FinalHeight = 45,
                NominalWidth = 800,
                Action = "kept high-res 900x45 — nominal width 800 recorded for render-time sizing",
            });
            element.Lines.Add(new LsbNormalizationLineRecord
            {
                AssetName = "lineB",
                LoadedFrom = "",
                OriginalWidth = 150,
                OriginalHeight = 40,
                FinalWidth = 150,
                FinalHeight = 40,
                NominalWidth = 3002,
                Action = "DEGRADED — kept original bitmap: no web variant available or download failed",
                IsIssue = true,
            });
            report.Elements.Add(element);

            Assert.IsTrue(report.HasIssues);
            Assert.AreEqual(1, report.IssueCount);

            string text = report.ToText();
            StringAssert.Contains(text, "LSB Import — Image Normalization Report");
            StringAssert.Contains(text, "Source HTML: service.html");
            StringAssert.Contains(text, "Elements audited: 1");
            StringAssert.Contains(text, "Lines audited: 2");
            StringAssert.Contains(text, "Issues: 1");
            // v2 rule wording: no import-time rescaling; single resize at render time.
            StringAssert.Contains(text, "image lines are NOT resized at import");
            StringAssert.Contains(text, "the single resize happens once at render time");
            StringAssert.Contains(text, "Element: Hymn 123");
            StringAssert.Contains(text, "Target width: 800 — nominal consensus (<img width> majority)");
            // Per-line lines carry the nominal width and the v2 action wording.
            StringAssert.Contains(text, "- lineA: web:http://example/a.png (900x45, nominal 800) — kept high-res 900x45 — nominal width 800 recorded for render-time sizing");
            StringAssert.Contains(text, "Issues (the import/re-import proceeded anyway):");
            StringAssert.Contains(text, "- Element 'Hymn 123', line 'lineB': DEGRADED");

            // The no-issue variant states it explicitly; a clean run's metadata JSON is well-formed
            // with empty assets when nothing was normalized.
            var clean = new LsbNormalizationReport();
            var cleanElement = new LsbNormalizationElementReport { ElementName = "Solo", TargetWidth = 0, TargetReason = "single line — no normalization" };
            cleanElement.Lines.Add(new LsbNormalizationLineRecord
            {
                AssetName = "only",
                LoadedFrom = "local:c:\\x.png",
                OriginalWidth = 123,
                OriginalHeight = 7,
                FinalWidth = 123,
                FinalHeight = 7,
                Action = "kept — single line, no siblings to compare",
            });
            clean.Elements.Add(cleanElement);
            Assert.IsFalse(clean.HasIssues);
            StringAssert.Contains(clean.ToText(), "Issues: none");

            string cleanMeta = clean.BuildMetadataJson();
            using (var doc = JsonDocument.Parse(cleanMeta))
            {
                Assert.AreEqual(1, doc.RootElement.GetProperty("format").GetInt32());
                var assets = doc.RootElement.GetProperty("assets");
                Assert.AreEqual(JsonValueKind.Object, assets.ValueKind);
                Assert.AreEqual(0, assets.EnumerateObject().Count(), "no normalized elements -> empty assets map");
            }
        }

        /// <summary>
        /// RW-3: BuildMetadataJson produces the exact versioned envelope {"format":1,"assets":{…}} — the
        /// union over all elements' NominalWidthByAsset, with non-positive/empty-key entries filtered.
        /// Never throws; an empty report yields a well-formed empty envelope.
        /// </summary>
        [TestMethod]
        public void BuildMetadataJson_RoundTrips_And_NeverThrows()
        {
            var report = new LsbNormalizationReport();
            var normalized = new LsbNormalizationElementReport { ElementName = "Hymn 1" };
            normalized.NominalWidthByAsset["assetA"] = 800;
            normalized.NominalWidthByAsset["assetB"] = 480;
            report.Elements.Add(normalized);
            var solo = new LsbNormalizationElementReport { ElementName = "Solo" }; // single-line: empty map
            report.Elements.Add(solo);

            string json = report.BuildMetadataJson();
            using (var doc = JsonDocument.Parse(json))
            {
                Assert.AreEqual(1, doc.RootElement.GetProperty("format").GetInt32());
                var assets = doc.RootElement.GetProperty("assets");
                // Union over elements: the single-line element contributes nothing.
                Assert.AreEqual(800, assets.GetProperty("assetA").GetInt32());
                Assert.AreEqual(480, assets.GetProperty("assetB").GetInt32());
                Assert.AreEqual(2, assets.EnumerateObject().Count());
            }

            // Empty report -> well-formed empty envelope (never throws).
            string empty = new LsbNormalizationReport().BuildMetadataJson();
            using (var doc = JsonDocument.Parse(empty))
            {
                Assert.AreEqual(1, doc.RootElement.GetProperty("format").GetInt32());
                Assert.AreEqual(JsonValueKind.Object, doc.RootElement.GetProperty("assets").ValueKind);
            }

            // Non-positive / empty-key entries are filtered out of the map.
            var junk = new LsbNormalizationReport();
            var el = new LsbNormalizationElementReport { ElementName = "Junk" };
            el.NominalWidthByAsset[""] = 500;      // empty key -> dropped
            el.NominalWidthByAsset["good"] = -1;  // non-positive -> dropped
            junk.Elements.Add(el);
            string junkJson = junk.BuildMetadataJson();
            using (var doc = JsonDocument.Parse(junkJson))
            {
                Assert.AreEqual(0, doc.RootElement.GetProperty("assets").EnumerateObject().Count());
            }
        }

        /// <summary>
        /// R1 at the import layer: for a mixed-size element (lines wider and narrower than the nominal
        /// consensus), NormalizeAsync must leave EVERY bitmap byte-identical to its input — no resample
        /// happens anywhere in the pathway.
        /// </summary>
        [TestMethod]
        public async Task NormalizeAsync_MixedSizes_DoesNotMutateAnyBitmap()
        {
            var a = LineWithBitmap("lineA", 900, 45);   // wider than the nominal consensus (800)
            a.NominalWidth = 800;
            var b = LineWithBitmap("lineB", 1200, 60);  // also wider
            b.NominalWidth = 800;
            var c = LineWithBitmap("lineC", 400, 30);   // narrower — no web URL: kept as-is (degraded)
            c.NominalWidth = 800;

            byte[] bytesA = PngBytesOf(a.Bitmap);
            byte[] bytesB = PngBytesOf(b.Bitmap);
            byte[] bytesC = PngBytesOf(c.Bitmap);

            LsbNormalizationElementReport entry = await LsbImageLineNormalizer.NormalizeAsync("Test Hymn", new[] { a, b, c });

            CollectionAssert.AreEqual(bytesA, PngBytesOf(a.Bitmap), "lineA (wider than nominal) must be byte-identical");
            CollectionAssert.AreEqual(bytesB, PngBytesOf(b.Bitmap), "lineB (wider than nominal) must be byte-identical");
            CollectionAssert.AreEqual(bytesC, PngBytesOf(c.Bitmap), "lineC (narrower, no web variant) keeps its original bytes");

            // The element still gets a target + metadata for all loaded lines.
            Assert.AreEqual(800, entry.TargetWidth);
            CollectionAssert.AreEqual(
                new Dictionary<string, int> { ["lineA"] = 800, ["lineB"] = 800, ["lineC"] = 800 },
                entry.NominalWidthByAsset);
        }

        #endregion
    }
}
