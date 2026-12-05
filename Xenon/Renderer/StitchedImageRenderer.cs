using OpenQA.Selenium.Internal;

using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;
using SixLabors.ImageSharp.Processing;
using SixLabors.ImageSharp.Processing.Processors.Transforms;

using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;

using Xenon.Compiler;
using Xenon.Helpers;
using Xenon.LayoutEngine;
using Xenon.LayoutInfo;
using Xenon.LayoutInfo.BaseTypes;
using Xenon.Renderer.Helpers.ImageSharp;
using Xenon.SlideAssembly;

namespace Xenon.Renderer
{
    class StitchedImageRenderer : ISlideRenderer<StitchedImageSlideLayoutInfo>, ISlideRenderer, ISlideLayoutPrototypePreviewer<ASlideLayoutInfo>
    {

        public static string DATAKEY_IMAGES { get => "ordered-images"; }
        public static string DATAKEY_BOX_ASSIGNED_IMAGES { get => "box-assigned-ordered-images"; }
        public static string DATAKEY_TITLE { get => "title"; }
        public static string DATAKEY_NAME { get => "name"; }
        public static string DATAKEY_NUMBER { get => "number"; }
        public static string DATAKEY_COPYRIGHT { get => "copyright"; }
        public static string DATAKEY_COPYRIGHT_TEXT { get => "copyright-text"; }
        public static string DATAKEY_COPYRIGHT_TUNE { get => "copyright-tune"; }

        public RenderedSlide RenderSlide(Slide slide, List<Compiler.XenonCompilerMessage> messages, IAssetResolver projassets, StitchedImageSlideLayoutInfo layout)
        {
            RenderedSlide res = new RenderedSlide();
            res.MediaType = MediaType.Image;
            res.AssetPath = "";
            res.RenderedAs = string.IsNullOrWhiteSpace(layout?.SlideType) ? "Full" : layout.SlideType;

            CommonSlideRenderer.Render(out var ibmp, out var ikbmp, layout);

            if (layout.Shapes != null)
            {
                foreach (var shape in layout.Shapes)
                {
                    CommonPolygonRenderer.Render(ibmp, ikbmp, shape);
                }
            }

            //List<(LSBImageResource, int)> imageresources = (List<(LSBImageResource, int)>)slide.Data.GetOrDefault(DATAKEY_IMAGES, new List<(LSBImageResource, int)>());
            string title = (string)slide.Data.GetOrDefault(DATAKEY_TITLE, "");
            string hymnname = (string)slide.Data.GetOrDefault(DATAKEY_NAME, "");
            string number = (string)slide.Data.GetOrDefault(DATAKEY_NUMBER, "");


            List<(LSBImageResource img, int bid)> allimageresources = (List<(LSBImageResource, int)>)slide.Data.GetOrDefault(DATAKEY_BOX_ASSIGNED_IMAGES, new List<(LSBImageResource img, int bid)>());

            // handle each drawing box
            int b = 0;
            foreach (var musicbox in layout.AllMusicBoxes)
            {
                List<LSBImageResource> imageresources = allimageresources.Where(x => x.bid == b).Select(x => x.img).ToList();


                if (!imageresources.Any())
                {
                    continue;
                }

                // RW-5a (fix-import-image-sizes-v2.plan.md): block-level decision — the normalized single-resample path
                // runs only when every line of the block carries the same nominal width (import-time metadata); otherwise
                // the legacy native-size canvas + box-fit resize below runs verbatim (byte-identical to v1).
                bool normalized = imageresources.Count > 0
                    && imageresources.All(i => i.NominalWidth > 0)
                    && imageresources.Select(i => i.NominalWidth).Distinct().Count() == 1;
                int nominalW = normalized ? imageresources[0].NominalWidth : 0;

                if (normalized)
                {
                    try
                    {
                        RenderNormalizedBlock(ibmp, ikbmp, musicbox, imageresources, nominalW, projassets, messages);
                        b++;
                        continue;
                    }
                    catch (Exception ex)
                    {
                        // RW-5 robustness: never throw out of RenderSlide — log and fall back to the legacy rendering
                        // of this block so the slide is still produced.
                        messages.Add(new Compiler.XenonCompilerMessage() { ErrorMessage = "Normalized render failed; fell back to legacy rendering", ErrorName = "Normalized Render Fallback", Generator = "StitchedImageRenderer", Inner = ex.Message, Level = Compiler.XenonCompilerMessageType.Warning, Token = new Token("stitched-normalized-fallback", int.MaxValue) });
                    }
                }

                int width = imageresources.Select(i => i.Size.Width).Max();
                int height = imageresources.Select(i => i.Size.Height).Aggregate((a, b) => a + b);

                Image<Bgra32> hibmp = new Image<Bgra32>(width, height);

                // draw all images
                int hoff = 0;
                foreach (var image in imageresources)
                {
                    // load image
                    try
                    {
                        Image<Bgra32> src = Image.Load<Bgra32>(projassets.GetProjectAssetByName(image.AssetRef).CurrentPath);
                        //Bitmap b = new Bitmap(projassets.GetProjectAssetByName(image.AssetRef).CurrentPath);
                        int x = (width - src.Width) / 2;
                        //g.DrawImage(b, x, hoff, b.Width, b.Height);
                        hibmp.Mutate(ctx =>
                        {
                            ctx.DrawImage(src, new Point(x, hoff), 1f);
                        });

                        hoff += src.Height;
                    }
                    catch (NullReferenceException ex)
                    {
                        messages.Add(new Compiler.XenonCompilerMessage() { ErrorMessage = "Error loading image (not found)", ErrorName = "Error Loading Asset", Generator = "StitchedImageRenderer", Inner = ex.Message, Level = Compiler.XenonCompilerMessageType.Error, Token = image.AssetRef });
                    }
                    catch (Exception ex)
                    {
                        messages.Add(new Compiler.XenonCompilerMessage() { ErrorMessage = "Error loading image (unknown)", ErrorName = "Error Loading Asset", Generator = "StitchedImageRenderer", Inner = ex.Message, Level = Compiler.XenonCompilerMessageType.Error, Token = image.AssetRef });
                        return null;
                    }
                }

                /* we'll now let this logic be done generically by adv drawing box */

                /*
                // we'll manualy scale and center the hymn to its final size
                hibmp.Mutate(ctx => ctx.Resize(new ResizeOptions { Mode = ResizeMode.Max, Size = musicbox.Box.Size.Size }));
                // draw it back onto a full'sized blank
                Image<Bgra32> hibmpctr = new Image<Bgra32>(musicbox.Box.Size.Width, musicbox.Box.Size.Height);
                int xoff = Math.Clamp(Math.Abs((hibmp.Width - musicbox.Box.Size.Width)) / 2, 0, musicbox.Box.Size.Width);
                int yoff = Math.Clamp(Math.Abs((hibmp.Height - musicbox.Box.Size.Height)) / 2, 0, musicbox.Box.Size.Height);
                hibmpctr.Mutate(ctx => ctx.DrawImage(hibmp, new Point(xoff, yoff), 1f));
                // then let the render just position it inside the box
                */


                // invert??
                if (musicbox.InvertAll)
                {
                    //hibmpctr.Mutate(ctx => ctx.Invert());
                    hibmp.Mutate(ctx => ctx.Invert());
                }

                //CommonDrawingBoxRenderer.Render(ibmp, ikbmp, musicbox, hibmpctr);
                CommonDrawingBoxRenderer.Render(ibmp, ikbmp, musicbox, hibmp);

                b++;
            }

            // draw titles
            CommonTextBoxRenderer.Render(ibmp, ikbmp, layout.NameBox, hymnname);
            CommonTextBoxRenderer.Render(ibmp, ikbmp, layout.TitleBox, title);
            CommonTextBoxRenderer.Render(ibmp, ikbmp, layout.NumberBox, number);

            // draw copyright
            if (slide.Data.TryGetValue(DATAKEY_COPYRIGHT_TUNE, out var copyrighttune) && slide.Data.TryGetValue(DATAKEY_COPYRIGHT_TEXT, out var copyrighttext))
            {
                // change behaviour- let the textbox renderer just render out 2 lines
                string copyright = string.Join(Environment.NewLine, copyrighttune, copyrighttext);
                CommonTextBoxRenderer.Render(ibmp, ikbmp, layout.CopyrightBox, copyright);
            }
            else
            {
                string copyright = (string)slide.Data.GetOrDefault(DATAKEY_COPYRIGHT, "");
                CommonTextBoxRenderer.Render(ibmp, ikbmp, layout.CopyrightBox, copyright);
            }

            res.Bitmap = ibmp;
            res.KeyBitmap = ikbmp;
            return res;
        }

        /// <summary>
        /// RW-5b (fix-import-image-sizes-v2.plan.md): single-resample rendering for a block whose lines all carry the same
        /// nominal width. Each line is resampled exactly once — from its original on-disk resolution to its final display size
        /// (normalization × box-fit combined) — into a canvas already sized to the music box, so CommonDrawingBoxRenderer.Render's
        /// internal Resize(ResizeMode.Max) is an identity operation and no second resample occurs. Degraded lines (native width &lt; nominal)
        /// are never upscaled: they render at native size × box-fit scale, centered in their nominal-width slot. Missing assets skip the line
        /// with a logged message — the slide still renders. Throws only on unexpected faults; RenderSlide catches those and falls back to
        /// the legacy rendering of the block (never throws out of RenderSlide).
        /// </summary>
        private static void RenderNormalizedBlock(Image<Bgra32> ibmp, Image<Bgra32> ikbmp, DrawingBoxLayout musicbox, List<LSBImageResource> imageresources, int nominalW, IAssetResolver projassets, List<Compiler.XenonCompilerMessage> messages)
        {
            int boxW = musicbox.Box.Rectangle.Size.Width;   // same fields CommonDrawingBoxRenderer uses
            int boxH = musicbox.Box.Rectangle.Size.Height;

            // nominal geometry — what the block looks like once every line is at width W
            int hnomTotal = 0;
            foreach (var i in imageresources)
            {
                hnomTotal += Math.Max(1, (int)Math.Round(i.Size.Height * (double)nominalW / i.Size.Width));
            }

            // box-fit factor — exactly what ResizeMode.Max would compute on a nominalW × hnomTotal canvas
            double f = Math.Min((double)boxW / nominalW, (double)boxH / hnomTotal);

            Image<Bgra32> hibmp = new Image<Bgra32>(boxW, boxH);   // EXACT box size → Render()'s resize is identity (pinned by test 5e)
            int slotW = Math.Max(1, (int)Math.Round(nominalW * f));

            int ox = 0;
            switch (musicbox.HorizontalAlignment)
            {
                case LWJHAlign.Center:
                case LWJHAlign.Centered:
                    ox = (boxW - slotW) / 2;
                    break;
                case LWJHAlign.Right:
                    ox = boxW - slotW;
                    break;
            }

            int oy = 0;
            switch (musicbox.VerticalAlignment)
            {
                case LWJVAlign.Center:
                    oy = (boxH - Math.Max(1, (int)Math.Round(hnomTotal * f))) / 2;
                    break;
                case LWJVAlign.Bottom:
                    oy = boxH - Math.Max(1, (int)Math.Round(hnomTotal * f));
                    break;
            }

            int y = oy;
            foreach (var image in imageresources)
            {
                Image<Bgra32> src;
                try
                {
                    src = Image.Load<Bgra32>(projassets.GetProjectAssetByName(image.AssetRef).CurrentPath);
                }
                catch (Exception ex)
                {
                    messages.Add(new Compiler.XenonCompilerMessage() { ErrorMessage = "Error loading image", ErrorName = "Error Loading Asset", Generator = "StitchedImageRenderer", Inner = ex.Message, Level = Compiler.XenonCompilerMessageType.Error, Token = new Token(image.AssetRef, int.MaxValue) });
                    continue; // skip the line, never abort the slide
                }

                double s = f * nominalW / src.Width;          // THE combined effective resize: normalization × box-fit
                int dw, dh, x = ox;
                if (src.Width >= nominalW)
                {
                    // the normal case — one downscale from original quality
                    dw = Math.Max(1, (int)Math.Round(src.Width * s));
                    dh = Math.Max(1, (int)Math.Round(src.Height * s));
                }
                else
                {
                    // degraded line: never stretched to its nominal slot — native size × box-fit only, centered in it
                    dw = Math.Max(1, (int)Math.Round(src.Width * f));
                    dh = Math.Max(1, (int)Math.Round(src.Height * f));
                    x = ox + (slotW - dw) / 2;
                }

                // THE single resample: scale the line once to its final display size, then draw at 1:1.
                if (dw != src.Width || dh != src.Height)
                {
                    src.Mutate(ctx => ctx.Resize(new ResizeOptions { Mode = ResizeMode.Max, Size = new SixLabors.ImageSharp.Size(dw, dh) }));
                }

                // keep the draw inside the canvas — rounding drift is sub-pixel and clipping preserves "never throw"
                if (y >= boxH || x >= boxW)
                {
                    continue;
                }
                int drawX = Math.Min(x, boxW - 1);
                int drawY = Math.Min(y, boxH - 1);
                hibmp.Mutate(ctx => ctx.DrawImage(src, new Point(drawX, drawY), 1f));
                y += dh;
            }

            if (musicbox.InvertAll)
            {
                hibmp.Mutate(ctx => ctx.Invert());
            }

            CommonDrawingBoxRenderer.Render(ibmp, ikbmp, musicbox, hibmp);   // identity resize + alignment + key inference — no content resample
        }

        public Task<RenderedSlide> VisitSlideForRendering(Slide slide, IAssetResolver assetResolver, ISlideRendertimeInfoProvider info, List<XenonCompilerMessage> Messages, RenderedSlide result)
        {
            if (slide.Format == SlideFormat.StitchedImage)
            {
                StitchedImageSlideLayoutInfo layout = (this as ISlideRenderer<StitchedImageSlideLayoutInfo>).LayoutResolver.GetLayoutInfo(slide);
                var render = RenderSlide(slide, Messages, assetResolver, layout);
                return Task.FromResult(render);
            }
            return Task.FromResult(result);
        }

        public Task<(Image<Bgra32> main, Image<Bgra32> key)> GetPreviewForLayout(string layoutInfo)
        {
            StitchedImageSlideLayoutInfo layout = JsonSerializer.Deserialize<StitchedImageSlideLayoutInfo>(layoutInfo);

            CommonSlideRenderer.Render(out var ibmp, out var ikbmp, layout);

            if (layout.Shapes != null)
            {
                foreach (var shape in layout.Shapes)
                {
                    CommonPolygonRenderer.Render(ibmp, ikbmp, shape);
                }
            }

            foreach (var musicbox in layout.AllMusicBoxes)
            {
                CommonDrawingBoxRenderer.RenderLayoutPreview(ibmp, ikbmp, musicbox);
            }

            CommonTextBoxRenderer.RenderLayoutPreview(ibmp, ikbmp, layout.TitleBox);
            CommonTextBoxRenderer.RenderLayoutPreview(ibmp, ikbmp, layout.NameBox);
            CommonTextBoxRenderer.RenderLayoutPreview(ibmp, ikbmp, layout.NumberBox);
            CommonTextBoxRenderer.RenderLayoutPreview(ibmp, ikbmp, layout.CopyrightBox);

            return Task.FromResult((ibmp, ikbmp));
        }

        public bool IsValidLayoutJson(string json)
        {
            return ISlideLayoutPrototypePreviewer<StitchedImageSlideLayoutInfo>._InternalDefaultIsValidLayoutJson(json);
        }

        ILayoutInfoResolver<StitchedImageSlideLayoutInfo> ISlideRenderer<StitchedImageSlideLayoutInfo>.LayoutResolver { get => new StitchedImageSlideLayoutInfo(); }
    }
}
