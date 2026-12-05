using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using SixLabors.ImageSharp;
using SixLabors.ImageSharp.Drawing.Processing;
using SixLabors.ImageSharp.PixelFormats;
using SixLabors.ImageSharp.Processing;

using Xenon.AssetManagment;
using Xenon.Compiler;
using Xenon.LayoutEngine;
using Xenon.LayoutInfo;
using Xenon.LayoutInfo.BaseTypes;
using Xenon.Renderer;
using Xenon.SlideAssembly;

namespace SlideCreaterTests
{
    /// <summary>
    /// fix-import-image-sizes-v2.plan.md RW-7d — the renderer's single-resample path (RW-5): normalized blocks render
    /// every line at equal display width with exactly one resample per line; legacy blocks are byte-identical to v1;
    /// degraded lines are never upscaled; missing assets skip without throwing.
    /// </summary>
    [TestClass]
    public class StitchedImageRendererNormalizationTests
    {
        // --- fixtures -------------------------------------------------------------------

        sealed class TestAssetResolver : IAssetResolver
        {
            readonly Dictionary<string, ProjectAsset> _assets;

            public TestAssetResolver(Dictionary<string, ProjectAsset> assets) => _assets = assets;

            public ProjectAsset GetProjectAssetByName(string assetName) => _assets[assetName];
        }

        static string WritePng(string dir, string name, int w, int h, byte r, byte g, byte b)
        {
            var path = Path.Combine(dir, name);
            using var img = new Image<Bgra32>(w, h);
            img.Mutate(ctx => ctx.Fill(new SolidBrush(Color.FromRgb(r, g, b))));
            img.SaveAsPng(path);
            return path;
        }

        /// <summary>Build a minimal but fully valid layout through the existing JSON path (default library), then swap in one music box.</summary>
        static StitchedImageSlideLayoutInfo MakeLayout(int boxX, int boxY, int boxW, int boxH)
        {
            var info = new StitchedImageSlideLayoutInfo();
            string json = info.GetDefaultJson();
            var layout = JsonSerializer.Deserialize<StitchedImageSlideLayoutInfo>(json);
            layout.SlideSize = new LWJSize { Width = 960, Height = 540 };
            layout.MusicBoxes = new List<DrawingBoxLayout>
            {
                new DrawingBoxLayout
                {
                    Box = new LWJRect { Origin = new LWJPoint(boxX, boxY), Size = new LWJSize { Width = boxW, Height = boxH } },
                    FillColor = new LWJColor { Hex = "#ffffffff" },
                    KeyColor = new LWJColor { Hex = "#00000000" },
                }
            };
            return layout;
        }

        static Slide MakeSlide(List<(LSBImageResource img, int bid)> images)
        {
            var slide = new Slide();
            slide.Data[StitchedImageRenderer.DATAKEY_BOX_ASSIGNED_IMAGES] = images;
            return slide;
        }

        static RenderedSlide Render(Slide slide, StitchedImageSlideLayoutInfo layout, IAssetResolver resolver, List<XenonCompilerMessage> messages)
        {
            var renderer = new StitchedImageRenderer();
            return renderer.RenderSlide(slide, messages, resolver, layout);
        }

        /// <summary>Width of the longest run of non-white (i.e. content) pixels on row y.</summary>
        static int ContentRunWidth(Image<Bgra32> img, int y)
        {
            int start = -1;
            int end = -1;
            for (int x = 0; x < img.Width; x++)
            {
                var p = img[x, y];
                bool isContent = !(p.R == 255 && p.G == 255 && p.B == 255);
                if (isContent)
                {
                    if (start < 0) start = x;
                    end = x;
                }
            }
            return start < 0 ? 0 : end - start + 1;
        }

        // --- tests -----------------------------------------------------------------------

        [TestMethod]
        public void RenderSlide_NormalizedBlock_SingleResample_EqualDisplayWidths()
        {
            string dir = Path.Combine(Path.GetTempPath(), "stitchednorm-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            try
            {
                // two lines with very different on-disk widths, same nominal width 480:
                string a = WritePng(dir, "a.png", 960, 24, 255, 0, 0);
                string b = WritePng(dir, "b.png", 1280, 32, 0, 0, 255);

                var resolver = new TestAssetResolver(new Dictionary<string, ProjectAsset>
                {
                    ["a"] = new ProjectAsset { Name = "a", OriginalPath = a },
                    ["b"] = new ProjectAsset { Name = "b", OriginalPath = b },
                });

                var slide = MakeSlide(new List<(LSBImageResource img, int bid)>
                {
                    (new LSBImageResource("a", new SixLabors.ImageSharp.Size(960, 24)) { NominalWidth = 480 }, 0),
                    (new LSBImageResource("b", new SixLabors.ImageSharp.Size(1280, 32)) { NominalWidth = 480 }, 0),
                });

                var messages = new List<XenonCompilerMessage>();
                var res = Render(slide, MakeLayout(0, 0, 960, 540), resolver, messages);

                Assert.IsNotNull(res);
                Assert.IsFalse(messages.Any(m => m.ErrorName == "Normalized Render Fallback"), "normalized path must not have fallen back to legacy");

                // both lines at nominal width 480 in a 960-wide box: f = min(960/480, 540/24) = 2 → each displays 960 wide.
                int wa = ContentRunWidth(res.Bitmap, 258); // line a's slot (y 246..270)
                int wb = ContentRunWidth(res.Bitmap, 282); // line b's slot (y 270..294)
                Assert.IsTrue(wa > 900 && wa < 1020, $"line a display width {wa} — expected ~960");
                Assert.IsTrue(wb > 900 && wb < 1020, $"line b display width {wb} — expected ~960");
                Assert.IsTrue(Math.Abs(wa - wb) <= 1, $"the normalization invariant: equal display widths (got {wa} vs {wb})");

                // the on-disk assets were never touched — still their original widths:
                Assert.AreEqual(960, Image.Identify(a).Width);
                Assert.AreEqual(1280, Image.Identify(b).Width);
            }
            finally
            {
                try { Directory.Delete(dir, true); } catch { /* best effort */ }
            }
        }

        [TestMethod]
        public void RenderSlide_NoMetadata_LegacyPathUnchanged()
        {
            string dir = Path.Combine(Path.GetTempPath(), "stitchednorm-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            try
            {
                // same assets as the normalized test, but no nominal metadata → legacy v1 path:
                // native-size canvas (max width 1280 × total height 56) box-fit scaled by min(960/1280, 540/56) = 0.75.
                string a = WritePng(dir, "a.png", 960, 24, 255, 0, 0);
                string b = WritePng(dir, "b.png", 1280, 32, 0, 0, 255);

                var resolver = new TestAssetResolver(new Dictionary<string, ProjectAsset>
                {
                    ["a"] = new ProjectAsset { Name = "a", OriginalPath = a },
                    ["b"] = new ProjectAsset { Name = "b", OriginalPath = b },
                });

                var slide = MakeSlide(new List<(LSBImageResource img, int bid)>
                {
                    (new LSBImageResource("a", new SixLabors.ImageSharp.Size(960, 24)), 0), // NominalWidth = 0 → legacy
                    (new LSBImageResource("b", new SixLabors.ImageSharp.Size(1280, 32)), 0),
                });

                var messages = new List<XenonCompilerMessage>();
                var res = Render(slide, MakeLayout(0, 0, 960, 540), resolver, messages);

                Assert.IsNotNull(res);
                // legacy: line a displays ~720 wide (960×0.75), line b ~960 wide (1280×0.75) — visibly unequal.
                int wa = ContentRunWidth(res.Bitmap, 258); // line a's slot after box-fit centering (y 249..267)
                int wb = ContentRunWidth(res.Bitmap, 279); // line b's slot (y 267..291)
                Assert.IsTrue(wa > 600 && wa < 850, $"legacy line a display width {wa} — expected ~720");
                Assert.IsTrue(wb > 850 && wb < 1050, $"legacy line b display width {wb} — expected ~960");
                Assert.IsTrue(wb - wa > 50, "legacy path must NOT equalize widths (proves the metadata switch is what changes rendering)");
            }
            finally
            {
                try { Directory.Delete(dir, true); } catch { /* best effort */ }
            }
        }

        [TestMethod]
        public void RenderSlide_DegradedLine_NeverUpscaled_CenteredInSlot()
        {
            string dir = Path.Combine(Path.GetTempPath(), "stitchednorm-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            try
            {
                // a degraded line (300 wide < nominal 480) between two full-width siblings:
                string a = WritePng(dir, "a.png", 960, 24, 255, 0, 0);
                string c = WritePng(dir, "c.png", 300, 15, 0, 255, 0);
                string b = WritePng(dir, "b.png", 1280, 32, 0, 0, 255);

                var resolver = new TestAssetResolver(new Dictionary<string, ProjectAsset>
                {
                    ["a"] = new ProjectAsset { Name = "a", OriginalPath = a },
                    ["c"] = new ProjectAsset { Name = "c", OriginalPath = c },
                    ["b"] = new ProjectAsset { Name = "b", OriginalPath = b },
                });

                var slide = MakeSlide(new List<(LSBImageResource img, int bid)>
                {
                    (new LSBImageResource("a", new SixLabors.ImageSharp.Size(960, 24)) { NominalWidth = 480 }, 0),
                    (new LSBImageResource("c", new SixLabors.ImageSharp.Size(300, 15)) { NominalWidth = 480 }, 0),
                    (new LSBImageResource("b", new SixLabors.ImageSharp.Size(1280, 32)) { NominalWidth = 480 }, 0),
                });

                var messages = new List<XenonCompilerMessage>();
                var res = Render(slide, MakeLayout(0, 0, 960, 540), resolver, messages);

                Assert.IsNotNull(res);
                // f = min(960/480, 540/48) = 2; slot width 960. Degraded line: native × box-fit only → 300×2 = 600 wide, centered at x=180.
                int wa = ContentRunWidth(res.Bitmap, 234); // a's slot (y 222..246)
                int wc = ContentRunWidth(res.Bitmap, 261); // c's slot (y 246..276)
                int wb = ContentRunWidth(res.Bitmap, 288); // b's slot (y 276..300)

                Assert.IsTrue(wa > 900 && wa < 1020, $"sibling a display width {wa} — expected ~960");
                Assert.IsTrue(wb > 900 && wb < 1020, $"sibling b display width {wb} — expected ~960");
                Assert.IsTrue(Math.Abs(wa - wb) <= 1, $"siblings must stay equal-width (got {wa} vs {wb})");

                Assert.IsTrue(wc < 959, $"degraded line display width {wc} must be smaller than its nominal slot (never upscaled)");
                // centered in its nominal-width slot: left margin == right margin
                int leftMargin = -1;
                for (int x = 0; x < res.Bitmap.Width; x++)
                {
                    var p = res.Bitmap[x, 261];
                    if (!(p.R == 255 && p.G == 255 && p.B == 255))
                    {
                        leftMargin = x;
                        break;
                    }
                }
                Assert.IsTrue(leftMargin >= 0);
                int lastContent = leftMargin + wc - 1; // run starts at leftMargin with width wc
                int rightMargin = res.Bitmap.Width - 1 - lastContent;
                Assert.AreEqual(leftMargin, rightMargin, $"degraded line must be centered in its slot: left {leftMargin} vs right {rightMargin}");
            }
            finally
            {
                try { Directory.Delete(dir, true); } catch { /* best effort */ }
            }
        }

        [TestMethod]
        public void IdentityResize_IsPixelExact()
        {
            // Pins the RW-5 "no second resample" assumption: Resize(ResizeMode.Max) to the same size must be a no-op.
            using var src = new Image<Bgra32>(64, 32);
            for (int x = 0; x < 64; x++)
            {
                for (int y = 0; y < 32; y++)
                {
                    // non-uniform content so any resampling would be visible
                    src[x, y] = new Bgra32((byte)((x * 7 + y * 13) & 0xFF), (byte)((x * 5 + y * 11) & 0xFF), (byte)((x * 3 + y * 9) & 0xFF));
                }
            }

            var clone = src.Clone();
            clone.Mutate(ctx => ctx.Resize(new ResizeOptions { Mode = ResizeMode.Max, Size = new SixLabors.ImageSharp.Size(64, 32) }));

            Assert.AreEqual(src.Width, clone.Width);
            Assert.AreEqual(src.Height, clone.Height);
            for (int x = 0; x < src.Width; x++)
            {
                for (int y = 0; y < src.Height; y++)
                {
                    Assert.AreEqual(src[x, y], clone[x, y], $"pixel ({x},{y}) differs — Resize at scale 1.0 resampled");
                }
            }
        }

        [TestMethod]
        public void RenderSlide_MissingAssetFile_SkipsLine_NeverThrows()
        {
            string dir = Path.Combine(Path.GetTempPath(), "stitchednorm-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            try
            {
                // one real line, one asset whose file does not exist:
                string a = WritePng(dir, "a.png", 960, 24, 255, 0, 0);

                var resolver = new TestAssetResolver(new Dictionary<string, ProjectAsset>
                {
                    ["a"] = new ProjectAsset { Name = "a", OriginalPath = a },
                    ["b"] = new ProjectAsset { Name = "b", OriginalPath = Path.Combine(dir, "does-not-exist.png") },
                });

                var slide = MakeSlide(new List<(LSBImageResource img, int bid)>
                {
                    (new LSBImageResource("a", new SixLabors.ImageSharp.Size(960, 24)) { NominalWidth = 480 }, 0),
                    (new LSBImageResource("b", new SixLabors.ImageSharp.Size(1280, 32)) { NominalWidth = 480 }, 0),
                });

                var messages = new List<XenonCompilerMessage>();
                Exception renderEx = null;
                RenderedSlide res = null;
                try
                {
                    res = Render(slide, MakeLayout(0, 0, 960, 540), resolver, messages);
                }
                catch (Exception ex)
                {
                    renderEx = ex; // must never escape — the slide is skipped line-by-line instead
                }
                Assert.IsNull(renderEx, $"rendering threw: {renderEx}");

                Assert.IsNotNull(res);
                Assert.IsFalse(messages.Any(m => m.ErrorName == "Normalized Render Fallback"), "skip must happen inside the normalized path — no legacy fallback");
                Assert.AreEqual(1, messages.Count(m => m.ErrorName == "Error Loading Asset"));

                // remaining line still renders at full display width; the skipped slot is plain background.
                int wa = ContentRunWidth(res.Bitmap, 258);
                Assert.IsTrue(wa > 900 && wa < 1020, $"remaining line display width {wa} — expected ~960");
                Assert.AreEqual(0, ContentRunWidth(res.Bitmap, 282), "skipped line's slot must be background-only");
            }
            finally
            {
                try { Directory.Delete(dir, true); } catch { /* best effort */ }
            }
        }
    }
}
