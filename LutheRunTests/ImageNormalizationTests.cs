using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Net;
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
    /// fix-import-image-sizes.plan.md FIX-7: the shared image-line normalization pathway —
    /// target selection (nominal consensus / most common loaded width / largest available),
    /// downscale-only rescaling, re-download of undersized lines from their largest web variant
    /// (never upscale), degrade-without-drop on irreconcilable lines, and the per-element audit
    /// report. Hermetic: bitmaps are built in memory; the only network I/O goes to a local
    /// <see cref="HttpListener"/> (the same pattern as <see cref="WebAssetLoadTests.LocalPngServer"/>).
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
        /// PipelineRunnerTests): <c>Images</c> is pre-populated and loading does nothing — used to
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

        #region target selection + rescaling (no network)

        /// <summary>
        /// FIX-3 rule 1: when a clear majority of lines carry the same nominal &lt;img width&gt;, that is
        /// the target — every line downscales to it and no network I/O happens at all.
        /// </summary>
        [TestMethod]
        public async Task NominalConsensus_TargetIsNominalWidth_AllLinesDownscaled_NoNetwork()
        {
            var a = LineWithBitmap("lineA", 900, 45);
            var b = LineWithBitmap("lineB", 1200, 60);
            a.NominalWidth = 800;
            b.NominalWidth = 800;

            LsbNormalizationElementReport entry = await LsbImageLineNormalizer.NormalizeAsync("Test Hymn", new[] { a, b });

            Assert.AreEqual(800, entry.TargetWidth);
            Assert.AreEqual(LsbImageLineNormalizer.ReasonNominal, entry.TargetReason);
            Assert.IsFalse(entry.HasIssues, "downscaling to the nominal consensus must not produce issues");
            Assert.AreEqual(800, a.Bitmap.Width);
            Assert.AreEqual(40, a.Bitmap.Height, "aspect preserved: 900x45 -> 800x40");
            Assert.AreEqual(800, b.Bitmap.Width);
            Assert.AreEqual(40, b.Bitmap.Height, "aspect preserved: 1200x60 -> 800x40");
            CollectionAssert.AllItemsAreNotNull(entry.Lines.Select(l => l.Action).ToList());
            Assert.IsTrue(entry.Lines.All(l => l.Action.Contains("downscaled")),
                $"both lines were wider than the target and must be downscaled: {string.Join("; ", entry.Lines.Select(l => l.Action))}");
        }

        /// <summary>
        /// FIX-3 rule 2: with no nominal consensus, the most common loaded width (clear majority) is the
        /// target; wider lines downscale to it, matching lines are kept.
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
            Assert.AreEqual(400, a.Bitmap.Width);
            Assert.AreEqual(400, b.Bitmap.Width);
            Assert.AreEqual(400, c.Bitmap.Width);
            Assert.AreEqual(20, c.Bitmap.Height, "aspect preserved: 900x45 -> 400x20");
        }

        /// <summary>
        /// FIX-3 rule 3 + the re-download path: with no consensus at all the target is the largest loaded
        /// width (downscale-only by construction); a line smaller than the target is re-sourced from its
        /// LARGEST web variant (served here by a local HttpListener) and never upscaled.
        /// </summary>
        [TestMethod]
        public async Task NoConsensus_LargestIsTarget_UndersizedLineReDownloadedFromLargestVariant()
        {
            using (LocalPngServer server = new LocalPngServer(new Dictionary<string, byte[]>
                   {
                       ["/print/big.png"] = MakePngBytes(3002, 82),
                   }))
            {
                var small = LineWithBitmap("lineSmall", 150, 40);
                small.PrintURL = server.Base + "print/big.png"; // the largest available variant
                var large = LineWithBitmap("lineLarge", 3002, 82);

                LsbNormalizationElementReport entry = await LsbImageLineNormalizer.NormalizeAsync("Test Hymn", new[] { small, large });

                Assert.AreEqual(3002, entry.TargetWidth);
                Assert.AreEqual(LsbImageLineNormalizer.ReasonLargest, entry.TargetReason);
                Assert.IsFalse(entry.HasIssues, "the re-download must reconcile the undersized line");
                Assert.AreEqual(3002, small.Bitmap.Width, "undersized line re-sourced from its largest variant");
                Assert.AreEqual(82, small.Bitmap.Height);
                StringAssert.Contains(small.LoadedFrom, "(re-downloaded for normalization)");
                StringAssert.Contains(small.LoadedFrom, server.Base + "print/big.png");
                Assert.AreEqual(3002, large.Bitmap.Width, "the largest line is already at the target — kept");
            }
        }

        /// <summary>
        /// Degrade, never drop: an undersized line with no usable web variant keeps its original bitmap and
        /// is flagged as an issue in the report (the import proceeds anyway).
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
        }

        /// <summary>A single line has no siblings to compare — it is kept as-is and no target is chosen.</summary>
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
        }

        #endregion

        #region shared parser pathway (sourceurl chain + report assembly)

        /// <summary>
        /// The asset sourceurl chain is screen-first (<c>ScreenURL ?? RetinaScreenURL ?? LocalPath</c>) —
        /// identity/provenance for the asset, keeping auto-save recovery working. Exercised through the
        /// shared pathway (<c>LoadAssetsForElement</c>) with synthetic elements; also verifies the report
        /// is assembled per element (type-name fallback when the element has no caption).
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
        }

        #endregion

        #region loader fallback (largest variant first) + never-throw guarantees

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
        /// Never-throw guarantees: a disposed bitmap is audited as an issue (not an exception), and
        /// <c>RescaleToWidth</c> only ever downscales — upscale/equal/invalid requests return null so the
        /// caller keeps the original bitmap in place.
        /// </summary>
        [TestMethod]
        public async Task DisposedBitmap_NeverThrows_And_RescaleGuards()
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

            // Direct rescale guards.
            using (Bitmap source = MakeBitmap(200, 40))
            {
                Bitmap down = LsbImageLineNormalizer.RescaleToWidth(source, 100);
                Assert.IsNotNull(down, "a true downscale must succeed");
                Assert.AreEqual(100, down.Width);
                Assert.AreEqual(20, down.Height, "aspect preserved: 200x40 -> 100x20");
                down.Dispose();

                Assert.IsNull(LsbImageLineNormalizer.RescaleToWidth(source, 300), "upscaling is never performed");
                Assert.IsNull(LsbImageLineNormalizer.RescaleToWidth(source, 200), "equal width is not a downscale");
                Assert.IsNull(LsbImageLineNormalizer.RescaleToWidth(source, 0), "zero target is invalid");
                Assert.IsNull(LsbImageLineNormalizer.RescaleToWidth(source, -5), "negative target is invalid");
                Assert.IsNull(LsbImageLineNormalizer.RescaleToWidth(null!, 100), "null source degrades to null");

                Bitmap disposedSource = MakeBitmap(200, 40);
                disposedSource.Dispose();
                Assert.IsNull(LsbImageLineNormalizer.RescaleToWidth(disposedSource, 100), "disposed source degrades to null");
            }
        }

        #endregion

        #region report rendering

        /// <summary>
        /// The stored/viewed text is the full per-element audit: header with counts, each element's target
        /// and reason, every line's provenance/sizes/action, and either the issues list or an explicit none.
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
                FinalWidth = 800,
                FinalHeight = 40,
                Action = "downscaled 900x45 → 800x40",
            });
            element.Lines.Add(new LsbNormalizationLineRecord
            {
                AssetName = "lineB",
                LoadedFrom = "",
                OriginalWidth = 150,
                OriginalHeight = 40,
                FinalWidth = 150,
                FinalHeight = 40,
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
            StringAssert.Contains(text, "Element: Hymn 123");
            StringAssert.Contains(text, "Target width: 800 — nominal consensus (<img width> majority)");
            StringAssert.Contains(text, "- lineA: web:http://example/a.png (900x45 → 800x40) — downscaled 900x45 → 800x40");
            StringAssert.Contains(text, "Issues (the import/re-import proceeded anyway):");
            StringAssert.Contains(text, "- Element 'Hymn 123', line 'lineB': DEGRADED");

            // The no-issue variant states it explicitly.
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
        }

        #endregion
    }
}
