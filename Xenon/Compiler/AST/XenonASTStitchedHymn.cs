using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

using Xenon.Compiler.LanguageDefinition;
using Xenon.Compiler.SubParsers;
using Xenon.Helpers;
using Xenon.LayoutEngine;
using Xenon.LayoutInfo;
using Xenon.Renderer;
using Xenon.SlideAssembly;

namespace Xenon.Compiler.AST
{
    class XenonASTStitchedHymn : IXenonASTCommand
    {

        public List<(string name, int bid)> ImageAssets { get; set; } = new List<(string, int)>();
        public string Title { get; set; }
        public string HymnName { get; set; }
        public string Number { get; set; }
        public string CopyrightInfo { get; set; }
        public bool StitchAll { get; set; }
        public bool ManualStitch { get; set; }

        public string ParseDef { get; set; }
        public string Stitching { get; set; }

        public IXenonASTElement Parent { get; private set; }


        public int MinMusicHeight { get; set; } = 95;
        public int MaxWordHeight { get; set; } = 45;

        /// <summary>
        /// The line classifier chosen at Compile time (fix-import-image-sizes-v2.plan.md RW-4e). Null until
        /// compiled — Generate falls back to a default relative-height classifier with the node's thresholds.
        /// </summary>
        internal IStitchedLineClassifier Classifier { get; set; }

        private string CopyrightTune
        {
            get
            {
                var split = CopyrightInfo.Split(":", StringSplitOptions.RemoveEmptyEntries);
                if (split.Length == 3)
                {
                    return "Tune: " + split[0];
                }
                else
                {
                    return CopyrightInfo;
                }
            }
        }

        private string CopyrightText
        {
            get
            {
                var split = CopyrightInfo.Split(":", StringSplitOptions.RemoveEmptyEntries);
                if (split.Length == 3)
                {
                    return "Text: " + split[2];
                }
                else
                {
                    return CopyrightInfo;
                }
            }
        }

        private string NumberNameID
        {
            get
            {
                var s = (string.IsNullOrWhiteSpace(Number) ? "" : (Number + "-")) + HymnName;
                s = s.Replace(" ", "_");
                return s;
            }
        }

        public int _SourceLine { get; set; }

        public IXenonASTElement Compile(Lexer Lexer, XenonErrorLogger Logger, IXenonASTElement Parent)
        {
            XenonASTStitchedHymn hymn = new XenonASTStitchedHymn();
            hymn._SourceLine = Lexer.Peek().linenum;

            Lexer.GobbleWhitespace();

            var args = Lexer.ConsumeArgList(true, "title", "name", "number", "copyright");

            hymn.Title = args["title"];
            hymn.HymnName = args["name"];
            hymn.Number = args["number"];
            hymn.CopyrightInfo = args["copyright"];

            Lexer.GobbleWhitespace();

            if (Lexer.Inspect("("))
            {
                // RW-4e (fix-import-image-sizes-v2.plan.md): lineClassifier / minSplitRatio join the legacy
                // numeric params as optional source-text configuration for the pluggable line classifier.
                var fargs = Lexer.ConsumeOptionalNamedArgsUnenclosed_WithFlags(new string[] { "minMusicHeight", "maxWordHeight", "lineClassifier", "minSplitRatio" });

                if (fargs.flags.Contains("stitchall"))
                {
                    hymn.StitchAll = true;
                }
                else if (fargs.flags.Contains("manualstitch"))
                {
                    hymn.ManualStitch = true;
                }

                if (fargs.args.TryGetValue("minMusicHeight", out var val) && int.TryParse(val.tvalue, out int mmh))
                {
                    hymn.MinMusicHeight = mmh;
                }
                if (fargs.args.TryGetValue("maxWordHeight", out val) && int.TryParse(val.tvalue, out int mwh))
                {
                    hymn.MaxWordHeight = mwh;
                }

                // RW-4e (fix-import-image-sizes-v2.plan.md): classifier selection. Precedence (deterministic):
                // explicit lineClassifier > presence of either legacy numeric param ⇒ absolute (backward compat
                // for hand-edited sources — D8) > default relative. Malformed values are ignored safely.
                bool hasLegacyParams = fargs.args.ContainsKey("minMusicHeight") || fargs.args.ContainsKey("maxWordHeight");
                string classifierName = null;
                if (fargs.args.TryGetValue("lineClassifier", out var lcVal))
                {
                    string cn = lcVal.tvalue?.Trim();
                    if (!string.IsNullOrEmpty(cn) &&
                        (cn.Equals("relative", StringComparison.OrdinalIgnoreCase) || cn.Equals("absolute", StringComparison.OrdinalIgnoreCase)))
                    {
                        classifierName = cn.ToLowerInvariant();
                    }
                }
                double minSplitRatio = 2.0;
                if (fargs.args.TryGetValue("minSplitRatio", out var msrVal) && double.TryParse(msrVal.tvalue, out double msv) && msv > 0)
                {
                    minSplitRatio = msv;
                }

                if (classifierName == "absolute" || (classifierName != "relative" && hasLegacyParams))
                {
                    // LEGACY — v1 absolute thresholds, behavior-pinned for sources that set the numeric params.
                    hymn.Classifier = new AbsoluteThresholdLineClassifier
                    {
                        MinMusicHeight = hymn.MinMusicHeight,
                        MaxWordHeight = hymn.MaxWordHeight,
                    };
                }
                else
                {
                    // NEW DEFAULT (D8) — resolution-invariant relative-height split; single-line elements fall
                    // back to the legacy thresholds with this node's configured values.
                    hymn.Classifier = new RelativeHeightLineClassifier(
                        new AbsoluteThresholdLineClassifier
                        {
                            MinMusicHeight = hymn.MinMusicHeight,
                            MaxWordHeight = hymn.MaxWordHeight,
                        },
                        minSplitRatio);
                }

                Lexer.GobbleWhitespace();
            }

            // RW-4e (fix-import-image-sizes-v2.plan.md): no parameter group at all → default relative
            // classifier, so the node is always self-describing about which split it will use.
            if (hymn.Classifier == null)
            {
                hymn.Classifier = new RelativeHeightLineClassifier(
                    new AbsoluteThresholdLineClassifier
                    {
                        MinMusicHeight = hymn.MinMusicHeight,
                        MaxWordHeight = hymn.MaxWordHeight,
                    });
            }

            Lexer.GobbleandLog("{", "Expected opening '{'");
            while (!Lexer.InspectEOF() && !Lexer.Inspect("}"))
            {
                Lexer.GobbleWhitespace();

                if (Lexer.Inspect("parsedef") && hymn.ManualStitch)
                {
                    Lexer.Gobble("parsedef");
                    Lexer.Gobble("[");
                    hymn.ParseDef = Lexer.ConsumeUntil("]");
                    Lexer.Gobble("]");
                    Lexer.Gobble(";");
                    continue;
                }
                if (Lexer.Inspect("stitching") && hymn.ManualStitch)
                {
                    Lexer.Gobble("stitching");
                    Lexer.Gobble("[");
                    hymn.Stitching = Lexer.ConsumeUntil("]");
                    Lexer.Gobble("]");
                    Lexer.Gobble(";");
                    continue;
                }

                // optionally parse for box id
                int id = 0;

                if (Lexer.Inspect("["))
                {
                    Lexer.Consume();
                    var sid = Lexer.ConsumeUntil("]");
                    Lexer.Gobble("]");
                    int.TryParse(sid, out id);
                }

                string assetline = Lexer.ConsumeUntil(";");
                hymn.ImageAssets.Add((assetline, id));
                Lexer.GobbleandLog(";", "Expected ';' at end of asset dependency");
                Lexer.GobbleWhitespace();
            }
            Lexer.GobbleandLog("}", "Expected closing '}'");

            hymn.Parent = Parent;
            return hymn;
        }
        public void DecompileFormatted(StringBuilder sb, ref int indentDepth, int indentSize)
        {
            sb.Append("".PadLeft(indentDepth * indentSize));
            sb.Append("#");
            sb.Append(LanguageKeywords.Commands[LanguageKeywordCommand.StitchedImage]);
            sb.Append($"(\"{Title}\", \"{HymnName}\", \"{Number}\", \"{CopyrightInfo}\")");

            if (StitchAll)
            {
                sb.Append("(stitchall)");
            }

            sb.AppendLine();
            sb.Append("".PadLeft(indentDepth * indentSize));
            sb.AppendLine("{");
            indentDepth++;

            foreach (var asset in ImageAssets)
            {
                sb.Append("".PadLeft(indentDepth * indentSize));
                sb.Append(asset);
                sb.AppendLine(";");
            }

            indentDepth--;
            sb.AppendLine("}".PadLeft(indentDepth * indentSize));
        }


        public List<Slide> Generate(Project project, IXenonASTElement _Parent, XenonErrorLogger Logger)
        {
            List<Slide> slides = new List<Slide>();
            Logger.Log(new XenonCompilerMessage() { ErrorMessage = $"Generating StitchedHymn {HymnName}", ErrorName = "Generation Debug Log", Generator = "XenonASTStitchedHymn:Generate()", Inner = "", Level = XenonCompilerMessageType.Debug, Token = ("", IXenonASTCommand.GetParentExpression(this)._SourceLine) });
            // main steps
            // 1. Figure out how many lines/stanzas and how many stanzas there are
            // 2. Figure out if we can squish everything on one slide, or if we need to go stanza by stanza

            // 1. Go through every asset and check its size.
            //      if its height is less than 45px its text, if its more than 85 its music
            //      might need to be inefficient here and open the file to check the height. Don't think we've got that info yet

            Dictionary<string, SixLabors.ImageSharp.Size> ImageSizes = new Dictionary<string, SixLabors.ImageSharp.Size>();

            foreach (var item in ImageAssets)
            {
                string assetpath = project.Assets.Find(a => a.Name == item.name)?.CurrentPath ?? "";
                try
                {
                    if (!string.IsNullOrEmpty(assetpath))
                    {

                        SixLabors.ImageSharp.ImageInfo metadata = SixLabors.ImageSharp.Image.Identify(assetpath);
                        ImageSizes[item.name] = new SixLabors.ImageSharp.Size(metadata.Width, metadata.Height);
                    }
                    else
                    {
                        Logger.Log(new XenonCompilerMessage() { ErrorMessage = "Generating StitchedHymn", ErrorName = "Failed to load image asset", Generator = "XenonASTStitchedHymn:Generate()", Inner = $"{item}", Level = XenonCompilerMessageType.Warning, Token = ("", IXenonASTCommand.GetParentExpression(this)._SourceLine) });
                        Debug.WriteLine($"Error opening image to check size: {item}");
                    }
                }
                catch (Exception ex)
                {
                    Logger.Log(new XenonCompilerMessage() { ErrorMessage = "Generating StitchedHymn", ErrorName = "Failed to load image asset", Generator = "XenonASTStitchedHymn:Generate()", Inner = $"{ex}", Level = XenonCompilerMessageType.Warning, Token = ("", IXenonASTCommand.GetParentExpression(this)._SourceLine) });
                    Debug.WriteLine($"Error opening image to check size: {ex}");
                    // hmmm....
                }
            }

            // RW-4b (fix-import-image-sizes-v2.plan.md): read the import-time normalization metadata once per
            // Generate call — assetName → nominal width, used to attach widths to line resources and to size
            // over-height warnings in display terms. Never throws; missing/corrupt input -> empty dict.
            Dictionary<string, int> nominalByAsset = ReadNominalWidths(project);

            // RW-4c: small helper that copies a line's nominal width from the metadata onto its resource.
            LSBImageResource Res(string name, SixLabors.ImageSharp.Size size) =>
                new LSBImageResource(name, size) { NominalWidth = nominalByAsset.TryGetValue(name, out int nw) ? nw : 0 };

            // RW-4f: nominal-aware sizes — for each asset with a known nominal width W > 0, the display
            // geometry once every line is at width W: (W, max(1, round(h·W/w))). Used only by the
            // over-height warnings and the one-slide-vs-per-verse check below.
            Dictionary<string, SixLabors.ImageSharp.Size> effectiveSizes = new Dictionary<string, SixLabors.ImageSharp.Size>();
            foreach (var kv in ImageSizes)
            {
                if (nominalByAsset.TryGetValue(kv.Key, out int nw) && nw > 0 && kv.Value.Width > 0)
                {
                    int eh = Math.Max(1, (int)Math.Round((double)kv.Value.Height * nw / kv.Value.Width));
                    effectiveSizes[kv.Key] = new SixLabors.ImageSharp.Size(nw, eh);
                }
                else
                {
                    effectiveSizes[kv.Key] = kv.Value;
                }
            }

            // create stanzainfo for everything
            // loop over every image
            // when we find a music line we find all text related to it (everything after until next music line)
            // create a bunch of verse lines for everything
            // when we get to end build into stanzas
            // this doesn't account for refrains.... we can detect refrain by height as well (even taller for 'Refrain' text included)
            // not sure how to detect how long refrain is... might be able to assume refrains have only one line, and stanzas would have multiple...
            // also not sure how to handle optional refrains....
            // refrains at the end can just all be refrain??
            // refrains at the beginnnig will be harder
            // expecially hymns that repeat it again after last verse too...
            // ....
            // perhaps we'll do a best effort (focused on making the default [read: no-refrain] cases work)
            // we'll try sorting out refrains - but we'll flag it, and add a comment line for manual inspection

            if (StitchAll)
            {
                // just a bunch of image lines...
                // can stop right here and build a slide
                Slide slide = new Slide();
                slide.Name = $"stitchedhymn";
                slide.Number = project.NewSlideNumber;
                slide.Asset = "";
                slide.Lines = new List<SlideLine>();
                slide.Format = SlideFormat.StitchedImage;
                slide.MediaType = MediaType.Image;

                slide.Data[StitchedImageRenderer.DATAKEY_TITLE] = Title;
                slide.Data[StitchedImageRenderer.DATAKEY_NAME] = HymnName;
                slide.Data[StitchedImageRenderer.DATAKEY_NUMBER] = Number;
                slide.Data[StitchedImageRenderer.DATAKEY_COPYRIGHT] = CopyrightInfo;
                if (CopyrightText != CopyrightTune)
                {
                    slide.Data[StitchedImageRenderer.DATAKEY_COPYRIGHT_TEXT] = CopyrightText;
                    slide.Data[StitchedImageRenderer.DATAKEY_COPYRIGHT_TUNE] = CopyrightTune;
                }

                //slide.Data[StitchedImageRenderer.DATAKEY_IMAGES] = ImageSizes.Select(i => new LSBImageResource(i.Key, i.Value)).ToList();
                slide.Data[StitchedImageRenderer.DATAKEY_BOX_ASSIGNED_IMAGES] = ImageSizes.Select(i => (Res(i.Key, i.Value), ImageAssets.First(x => x.name == i.Key).bid)).ToList();

                slide.AddPostset(_Parent, true, true);

                (this as IXenonASTCommand).ApplyLayoutOverride(project, Logger, slide, LanguageKeywordCommand.StitchedImage);
                //project.Slides.Add(slide);
                slides.Add(slide);
                WarnVerseOverheightStitchAll(Logger, effectiveSizes); // RW-4f: nominal-aware display geometry

                return slide.ToList();

            }


            // check for manual stitching
            // either direct or implicit

            if (_Parent?.TryGetScopedVariable($"sewing.{this.NumberNameID}.parsedef", out var parsedef).found == true && _Parent?.TryGetScopedVariable($"sewing.{this.NumberNameID}.stitching", out var stitchdef).found == true)
            {
                // allow override and log
                if (ManualStitch)
                {
                    Logger.Log(new XenonCompilerMessage
                    {
                        ErrorName = "Variable Masked",
                        ErrorMessage = "Manual stitching is overriden locally",
                        Generator = nameof(XenonASTStitchedHymn) + ":" + nameof(Generate),
                        Inner = $"Parent scope defines stitching for this hymn {NumberNameID}, but is being locally overriden",
                        Level = XenonCompilerMessageType.Warning,
                    });
                }
                else
                {
                    // pull in the stitching an make it 'manual'
                    ManualStitch = true;
                    ParseDef = parsedef;
                    Stitching = stitchdef;
                }
            }

            if (ManualStitch)
            {
                return BuildFromManualStitch(project, _Parent, Logger, ImageSizes, nominalByAsset);
            }


            bool unconfidentaboutlinetype = false;
            List<string> badlines = new List<string>();
            LSBImageResource linemusic = null;
            List<LSBImageResource> linetexts = new List<LSBImageResource>();
            List<(LSBImageResource music, List<LSBImageResource> words)> CollatedLines = new List<(LSBImageResource music, List<LSBImageResource> words)>();

            // RW-4d (fix-import-image-sizes-v2.plan.md): the pluggable classifier replaces v1's hardcoded
            // height comparisons; Unconfident lines are dropped from collation + logged exactly as before.
            IStitchedLineClassifier clf = Classifier ?? new RelativeHeightLineClassifier(
                new AbsoluteThresholdLineClassifier { MinMusicHeight = MinMusicHeight, MaxWordHeight = MaxWordHeight });
            var sizesInOrder = new List<SixLabors.ImageSharp.Size>(ImageAssets.Count);
            foreach (var a in ImageAssets)
            {
                // A missing size means the asset failed to load above — classify it as degenerate so the loop
                // below can degrade gracefully instead of throwing.
                sizesInOrder.Add(ImageSizes.TryGetValue(a.name, out var sz) ? sz : new SixLabors.ImageSharp.Size(0, 0));
            }
            IReadOnlyList<StitchedLineKind> kinds = clf.Classify(sizesInOrder);

            for (int i = 0; i < ImageAssets.Count; i++)
            {
                string name = ImageAssets[i].name;
                if (!ImageSizes.TryGetValue(name, out var size))
                {
                    // Asset failed to load above — no size to classify. Degrade: unconfident line (logged below).
                    unconfidentaboutlinetype = true;
                    badlines.Add($"'{ImageAssets[i]}'[{i}](no size)");
                    continue;
                }

                StitchedLineKind kind = kinds[i];
                if (kind == StitchedLineKind.Music)
                {
                    // check for new music line
                    if (size.Height > 130 && i == 0)
                    {
                    }
                    // add previous lines
                    if (linemusic != null)
                    {
                        CollatedLines.Add((linemusic, linetexts));
                    }

                    // create new stuff
                    linemusic = Res(name, size);
                    linetexts = new List<LSBImageResource>();
                }
                // is text. attach to previous line
                else if (kind == StitchedLineKind.Word)
                {
                    linetexts.Add(Res(name, size));
                }
                else
                {
                    unconfidentaboutlinetype = true;
                    badlines.Add($"'{ImageAssets[i]}'[{i}]{size.Height}h");
                }
            }
            if (linemusic != null)
            {
                CollatedLines.Add((linemusic, linetexts));
            }

            if (unconfidentaboutlinetype)
            {
                Logger.Log(new XenonCompilerMessage() { ErrorMessage = $"Unconfident about linetype of lines {string.Join(", ", badlines)} for hymn {HymnName}{Environment.NewLine}Consider providing optional param (minSplitRatio=X) or (lineClassifier=absolute). Defaults to the relative-height split with minSplitRatio=2.0", ErrorName = "Autogen Unconfident", Generator = "XenonASTStitchedHymn:Generate()", Inner = "", Level = XenonCompilerMessageType.Warning, Token = ("", IXenonASTCommand.GetParentExpression(this)._SourceLine) });
            }
            //if (unconfidentaboutlinetype)
            //{
            //Logger.Log(new XenonCompilerMessage() { ErrorMessage = $"Unconfident about refrain for hymn {HymnName}", ErrorName = "Autogen Unconfident", Generator = "XenonASTStitchedHymn:Generate()", Inner = "", Level = XenonCompilerMessageType.Warning, Token = ("", int.MaxValue) });
            //}

            // now we go through collated lines and try and understand if they're regular verses/ if we got into refrains
            // and then uncollate and turn into verse based format


            // check all collated lines. If some lines have more words than others, then we'd suspect it's a refrain - not part of verse
            // (NOTE) LSB has an option to output stz#'s if not all are selected. Might be able to assume all hymns have multiple verses. then could use this to indicate if not the case

            // TODO: do something about refrains

            // for now handle
            /* Case 1 Hymns: only verse
             * Case 2 Hymns: verse, refrain
             */

            // check for a case 2 hymn
            var firstcollated = CollatedLines.FirstOrDefault();
            int numverses = firstcollated.words?.Count ?? 0;

            if (numverses == 0)
            {
                // just a bunch of image lines...
                // can stop right here and build a slide
                Slide slide = new Slide();
                slide.Name = $"stitchedhymn";
                slide.Number = project.NewSlideNumber;
                slide.Asset = "";
                slide.Lines = new List<SlideLine>();
                slide.Format = SlideFormat.StitchedImage;
                slide.MediaType = MediaType.Image;

                slide.Data[StitchedImageRenderer.DATAKEY_TITLE] = Title;
                slide.Data[StitchedImageRenderer.DATAKEY_NAME] = HymnName;
                slide.Data[StitchedImageRenderer.DATAKEY_NUMBER] = Number;
                slide.Data[StitchedImageRenderer.DATAKEY_COPYRIGHT] = CopyrightInfo;
                if (CopyrightText != CopyrightTune)
                {
                    slide.Data[StitchedImageRenderer.DATAKEY_COPYRIGHT_TEXT] = CopyrightText;
                    slide.Data[StitchedImageRenderer.DATAKEY_COPYRIGHT_TUNE] = CopyrightTune;
                }

                //slide.Data[StitchedImageRenderer.DATAKEY_IMAGES] = ImageAssets.Select(i => new LSBImageResource(i.name, ImageSizes[i.name])).ToList();
                // RW-4f: skip assets that failed to load above (already logged) instead of crashing the compile.
                slide.Data[StitchedImageRenderer.DATAKEY_BOX_ASSIGNED_IMAGES] = ImageAssets.Where(a => ImageSizes.ContainsKey(a.name)).Select(i => (Res(i.name, ImageSizes[i.name]), i.bid)).ToList();

                slide.AddPostset(_Parent, true, true);

                (this as IXenonASTCommand).ApplyLayoutOverride(project, Logger, slide, LanguageKeywordCommand.StitchedImage);
                //project.Slides.Add(slide);
                WarnVerseOverheight(Logger, effectiveSizes); // RW-4f: nominal-aware display geometry

                return slide.ToList();
            }

            List<(LSBImageResource music, List<LSBImageResource> words)> VerseCollatedLines = new List<(LSBImageResource music, List<LSBImageResource> words)>();
            List<(LSBImageResource music, List<LSBImageResource> words)> RefrainCollatedLines = new List<(LSBImageResource music, List<LSBImageResource> words)>();
            bool foundrefrain = false;
            // NOTE: approach fails if refrain comes first
            foreach (var cl in CollatedLines)
            {
                if (cl.words.Count != numverses && cl.words.Count == 1)
                {
                    // after this everything is refrain???
                    foundrefrain = true;
                }
                if (foundrefrain)
                {
                    RefrainCollatedLines.Add(cl);
                }
                else
                {
                    VerseCollatedLines.Add(cl);
                }
            }

            // build into a StitchedImageHymnVerses
            List<StitchedImageHymnStanza> stanzas = new List<StitchedImageHymnStanza>();
            for (int i = 0; i < numverses; i++)
            {
                List<LSBPairedHymnLine> verselines = new List<LSBPairedHymnLine>();
                for (int j = 0; j < VerseCollatedLines.Count; j++)
                {
                    if (VerseCollatedLines[j].words.Count > i)
                    {
                        LSBPairedHymnLine line = new LSBPairedHymnLine(VerseCollatedLines[j].music, VerseCollatedLines[j].words[i]);
                        verselines.Add(line);
                    }
                    else
                    {
                        Logger.Log(new XenonCompilerMessage() { ErrorMessage = $"Unconfident generating verses for {HymnName}", ErrorName = "Autogen Unconfident", Generator = "XenonASTStitchedHymn:Generate()", Inner = $"Found unpaired line. Expected to find matching words for music line {j}.", Level = XenonCompilerMessageType.Warning, Token = ("", IXenonASTCommand.GetParentExpression(this)._SourceLine) });
                    }
                }
                StitchedImageHymnStanza stanza = new StitchedImageHymnStanza(verselines);
                stanzas.Add(stanza);
            }

            List<LSBPairedHymnLine> refrainlines = new List<LSBPairedHymnLine>();
            for (int i = 0; i < RefrainCollatedLines.Count; i++)
            {
                refrainlines.Add(new LSBPairedHymnLine(RefrainCollatedLines[i].music, RefrainCollatedLines[i].words[0]));
            }
            StitchedImageHymnStanza refrain = new StitchedImageHymnStanza(refrainlines);

            StitchedImageHymnVerses hymn = new StitchedImageHymnVerses() { Refrain = refrain, RepeatingPostRefrain = foundrefrain, Verses = stanzas };

            // At this point we should probably double check that total lines of refrain and all verses is the same number of lines we started with
            // if not- then we probably split it into verses/refrains incorrectly
            if (!hymn.PerformSanityCheck(ImageAssets.Count()))
            {
                Logger.Log(new XenonCompilerMessage() { ErrorMessage = $"Unconfident splitting verses/refrains for {HymnName}", ErrorName = "Autogen Unconfident", Generator = "XenonASTStitchedHymn:Generate()", Inner = $"Provided {ImageAssets.Count()} source images. Generated Hymn only uses {hymn.ComputeSourceLinesUsed()}", Level = XenonCompilerMessageType.Warning, Token = ("", IXenonASTCommand.GetParentExpression(this)._SourceLine) });
            }

            // 2. add the height of all the images. if height > 1200??? then we'll do it by stanza
            // RW-4f (fix-import-image-sizes-v2.plan.md): use nominal-aware display geometry — once every line is at its
            // recorded nominal width, each asset's display height is h·W/w. Assets that failed to load above have no
            // size and are skipped (degrade: they contribute nothing rather than crashing the compile).
            const int MaxHeightForImages = 1200;
            int height = 0;
            foreach (var lineitem in ImageAssets)
            {
                if (!effectiveSizes.TryGetValue(lineitem.name, out var esz))
                {
                    continue;
                }
                height += esz.Height;
            }

            if (height < MaxHeightForImages)
            {
                // do it all on one slide
                Slide slide = new Slide();
                slide.Name = $"stitchedhymn";
                slide.Number = project.NewSlideNumber;
                slide.Asset = "";
                slide.Lines = new List<SlideLine>();
                slide.Format = SlideFormat.StitchedImage;
                slide.MediaType = MediaType.Image;

                slide.Data[StitchedImageRenderer.DATAKEY_TITLE] = Title;
                slide.Data[StitchedImageRenderer.DATAKEY_NAME] = HymnName;
                slide.Data[StitchedImageRenderer.DATAKEY_NUMBER] = Number;
                slide.Data[StitchedImageRenderer.DATAKEY_COPYRIGHT] = CopyrightInfo;
                if (CopyrightText != CopyrightTune)
                {
                    slide.Data[StitchedImageRenderer.DATAKEY_COPYRIGHT_TEXT] = CopyrightText;
                    slide.Data[StitchedImageRenderer.DATAKEY_COPYRIGHT_TUNE] = CopyrightTune;
                }

                (this as IXenonASTCommand).ApplyLayoutOverride(project, Logger, slide, LanguageKeywordCommand.StitchedImage);
                // TODO: find a better way to do this perhaps?
                StitchedImageSlideLayoutInfo layout = (new StitchedImageRenderer() as ISlideRenderer<StitchedImageSlideLayoutInfo>).LayoutResolver.GetLayoutInfo(slide);


                //slide.Data[StitchedImageRenderer.DATAKEY_IMAGES] = hymn.OrderAllAsOne();
                slide.Data[StitchedImageRenderer.DATAKEY_BOX_ASSIGNED_IMAGES] = hymn.OrderAllAsOne(layout.AutoBoxSplitOnRefrain);


                slide.AddPostset(_Parent, true, true);
                slides.Add(slide);
            }
            else
            {
                // go verse by verse
                int versenum = 0;

                // if we want to lock all slides to same size, we need to find max size and then specify it for all generated slides


                foreach (var verse in hymn.Verses)
                {
                    Slide slide = new Slide();
                    slide.Name = $"stitchedhymn";
                    slide.Number = project.NewSlideNumber;
                    slide.Asset = "";
                    slide.Lines = new List<SlideLine>();
                    slide.Format = SlideFormat.StitchedImage;
                    slide.MediaType = MediaType.Image;

                    slide.Data[StitchedImageRenderer.DATAKEY_TITLE] = Title;
                    slide.Data[StitchedImageRenderer.DATAKEY_NAME] = HymnName;
                    slide.Data[StitchedImageRenderer.DATAKEY_NUMBER] = Number;
                    slide.Data[StitchedImageRenderer.DATAKEY_COPYRIGHT] = CopyrightInfo;
                    slide.Data["render.info.verse.id"] = versenum; // this should prevent the tuples of image lines being treated as = between render and only showing first/last verses??
                    if (CopyrightText != CopyrightTune)
                    {
                        slide.Data[StitchedImageRenderer.DATAKEY_COPYRIGHT_TEXT] = CopyrightText;
                        slide.Data[StitchedImageRenderer.DATAKEY_COPYRIGHT_TUNE] = CopyrightTune;
                    }

                    //slide.Data[StitchedImageRenderer.DATAKEY_IMAGES] = hymn.OrderVerse(versenum++);
                    List<(LSBImageResource, int)> imgs = new List<(LSBImageResource, int)>();
                    imgs = hymn.OrderVerse(versenum++);

                    slide.AddPostset(_Parent, versenum == 0, hymn.Verses.Count == versenum && !hymn.RepeatingPostRefrain);
                    (this as IXenonASTCommand).ApplyLayoutOverride(project, Logger, slide, LanguageKeywordCommand.StitchedImage);
                    StitchedImageSlideLayoutInfo layout = (new StitchedImageRenderer() as ISlideRenderer<StitchedImageSlideLayoutInfo>).LayoutResolver.GetLayoutInfo(slide);

                    if (hymn.RepeatingPostRefrain && layout.AutoBoxSplitOnRefrain)
                    {
                        imgs.AddRange(hymn.OrderRefrain(layout.AutoBoxSplitOnRefrain));
                        slide.Data[StitchedImageRenderer.DATAKEY_BOX_ASSIGNED_IMAGES] = new List<(LSBImageResource, int)>(imgs);
                        slides.Add(slide);
                    }
                    else
                    {

                        slide.Data[StitchedImageRenderer.DATAKEY_BOX_ASSIGNED_IMAGES] = new List<(LSBImageResource, int)>(imgs);
                        slides.Add(slide);

                        if (hymn.RepeatingPostRefrain)
                        {
                            Slide refrainslide = new Slide();
                            refrainslide.Name = $"stitchedhymn";
                            refrainslide.Number = project.NewSlideNumber;
                            refrainslide.Asset = "";
                            refrainslide.Lines = new List<SlideLine>();
                            refrainslide.Format = SlideFormat.StitchedImage;
                            refrainslide.MediaType = MediaType.Image;

                            refrainslide.Data[StitchedImageRenderer.DATAKEY_TITLE] = Title;
                            refrainslide.Data[StitchedImageRenderer.DATAKEY_NAME] = HymnName;
                            refrainslide.Data[StitchedImageRenderer.DATAKEY_NUMBER] = Number;
                            refrainslide.Data[StitchedImageRenderer.DATAKEY_COPYRIGHT] = CopyrightInfo;
                            slide.Data["render.info.verse.id"] = $"{versenum}-refrain"; // this should prevent the tuples of image lines being treated as = between render and only showing first/last verses??
                            if (CopyrightText != CopyrightTune)
                            {
                                refrainslide.Data[StitchedImageRenderer.DATAKEY_COPYRIGHT_TEXT] = CopyrightText;
                                refrainslide.Data[StitchedImageRenderer.DATAKEY_COPYRIGHT_TUNE] = CopyrightTune;
                            }

                            (this as IXenonASTCommand).ApplyLayoutOverride(project, Logger, refrainslide, LanguageKeywordCommand.StitchedImage);

                            refrainslide.Data[StitchedImageRenderer.DATAKEY_BOX_ASSIGNED_IMAGES] = hymn.OrderRefrain(layout.AutoBoxSplitOnRefrain);


                            refrainslide.AddPostset(_Parent, false, hymn.Verses.Count == versenum);

                            slides.Add(refrainslide);
                        }
                    }
                }

            }
            return slides;
        }

        /// <summary>
        /// RW-4b (fix-import-image-sizes-v2.plan.md): read the import-time normalization metadata from the project's
        /// ExtraMetadata — assetName → nominal width. The key string is duplicated here as a literal because Xenon must not
        /// reference LutheRun; it mirrors LsbNormalizationReport.MetadataExtraMetadataKey ("xtra/lsbimport-image-normalization.json").
        /// Never throws: missing/corrupt input yields an empty dictionary (assets render at native size, v1 behavior).
        /// </summary>
        private static Dictionary<string, int> ReadNominalWidths(Project project)
        {
            var result = new Dictionary<string, int>();
            try
            {
                if (project?.ExtraMetadata == null || !project.ExtraMetadata.TryGetValue("xtra/lsbimport-image-normalization.json", out string metaJson))
                {
                    return result;
                }

                using JsonDocument doc = JsonDocument.Parse(metaJson);
                if (!doc.RootElement.TryGetProperty("format", out var fmt) || fmt.ValueKind != JsonValueKind.Number || fmt.GetInt32() != 1)
                {
                    return result; // unknown format — ignore safely
                }
                if (!doc.RootElement.TryGetProperty("assets", out var assets) || assets.ValueKind != JsonValueKind.Object)
                {
                    return result;
                }

                foreach (var prop in assets.EnumerateObject())
                {
                    int w = 0;
                    if (prop.Value.ValueKind == JsonValueKind.Number && prop.Value.TryGetInt32(out w) && w > 0)
                    {
                        result[prop.Name] = w;
                    }
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine("Failed to read normalization metadata: " + ex);
            }
            return result;
        }

        private List<Slide> BuildFromManualStitch(Project project, IXenonASTElement _Parent, XenonErrorLogger logger, Dictionary<string, SixLabors.ImageSharp.Size> imageSizes, Dictionary<string, int> nominalByAsset)
        {
            // NO CLUE HOW to handle box assigned images???
            // just dump them into the first box

            // 1. build the defs
            // 2. validate/apply the defs to the set of assets
            // 3. then just iterate and spit out slides
            SewPattern pattern = new SewPattern(ParseDef, Stitching, ImageAssets.Select(x => x.name).ToList());
            var seq = pattern.GenerateStitchedSequence();

            List<Slide> slides = new List<Slide>();

            foreach (var slideToMake in seq)
            {
                // just a bunch of image lines...
                // can stop right here and build a slide
                Slide slide = new Slide();
                slide.Name = $"stitchedhymn_manual";
                slide.Number = project.NewSlideNumber;
                slide.Asset = "";
                slide.Lines = new List<SlideLine>();
                slide.Format = SlideFormat.StitchedImage;
                slide.MediaType = MediaType.Image;

                slide.Data[StitchedImageRenderer.DATAKEY_TITLE] = Title;
                slide.Data[StitchedImageRenderer.DATAKEY_NAME] = HymnName;
                slide.Data[StitchedImageRenderer.DATAKEY_NUMBER] = Number;
                slide.Data[StitchedImageRenderer.DATAKEY_COPYRIGHT] = CopyrightInfo;
                if (CopyrightText != CopyrightTune)
                {
                    slide.Data[StitchedImageRenderer.DATAKEY_COPYRIGHT_TEXT] = CopyrightText;
                    slide.Data[StitchedImageRenderer.DATAKEY_COPYRIGHT_TUNE] = CopyrightTune;
                }

                // only support box id 0
                slide.Data[StitchedImageRenderer.DATAKEY_BOX_ASSIGNED_IMAGES] = slideToMake.Select(i => (new LSBImageResource(i, imageSizes[i]) { NominalWidth = nominalByAsset.TryGetValue(i, out int nw) ? nw : 0 }, 0)).ToList();

                slide.AddPostset(_Parent, true, true);

                (this as IXenonASTCommand).ApplyLayoutOverride(project, logger, slide, LanguageKeywordCommand.StitchedImage);
                //project.Slides.Add(slide);
                //WarnVerseOverheight(logger, ImageSizes);
                slides.Add(slide);
            }

            //return slide.ToList();
            return slides;
        }

        private void WarnVerseOverheight(XenonErrorLogger Logger, Dictionary<string, SixLabors.ImageSharp.Size> sizes)
        {
            // RW-4f: `sizes` is the nominal-aware display geometry (effectiveSizes); skip assets that failed to load.
            var loaded = ImageAssets.Where(i => sizes.TryGetValue(i.name, out _)).Select(i => sizes[i.name]).ToList();
            if (loaded.Count == 0)
            {
                return; // nothing to measure — degrade silently
            }
            var heightaprox = 200 + loaded.Sum(s => s.Height);
            var mwidth = loaded.Max(s => s.Width);
            if (heightaprox > 1200)
            {
                Logger.Log(new XenonCompilerMessage() { ErrorMessage = $"Hymn over height: {HymnName}. Hymn interpreted to have only one verse,w with all lines on the same slide. Expected to have {heightaprox} height.", ErrorName = "Verse Overheight", Generator = "XenonASTStitchedHymn:Generate()", Inner = "", Level = XenonCompilerMessageType.Warning, Token = ("", IXenonASTCommand.GetParentExpression(this)._SourceLine) });
            }
            WarnAspectRatio(mwidth, heightaprox, Logger);
        }

        private void WarnVerseOverheightStitchAll(XenonErrorLogger Logger, Dictionary<string, SixLabors.ImageSharp.Size> sizes)
        {
            // RW-4f: `sizes` is the nominal-aware display geometry (effectiveSizes).
            if (!sizes.Any())
            {
                return; // nothing to measure — degrade silently
            }
            var heightaprox = 200 + sizes.Values.Sum(s => s.Height);
            var mwidth = sizes.Values.Max(s => s.Width);
            if (heightaprox > 1200)
            {
                Logger.Log(new XenonCompilerMessage() { ErrorMessage = $"Hymn over height: {HymnName}. Hymn requested with 'stichall' flag, but hymn is expected to have {heightaprox} height.", ErrorName = "StitchAll Overheight", Generator = "XenonASTStitchedHymn:Generate()", Inner = "", Level = XenonCompilerMessageType.Warning, Token = ("", IXenonASTCommand.GetParentExpression(this)._SourceLine) });
            }
            WarnAspectRatio(mwidth, heightaprox, Logger);
        }

        private void WarnAspectRatio(int maxwidth, int height, XenonErrorLogger Logger)
        {
            double ratio = (double)maxwidth / (double)height;
            if (ratio < 0.6) // maybe this is ok??
            {
                Logger.Log(new XenonCompilerMessage() { ErrorMessage = $"Hymn Incorrect Aspect Ratio: {HymnName}. Hymn is expected to have an aspect ratio of {maxwidth}:{height}={ratio:0.00}.", ErrorName = "Verse Incorrect Aspect Ratio", Generator = "XenonASTStitchedHymn:Generate()", Inner = "", Level = XenonCompilerMessageType.Warning, Token = ("", IXenonASTCommand.GetParentExpression(this)._SourceLine) });
            }
        }

        public void GenerateDebug(Project project)
        {
            Debug.WriteLine("<XenonASTStitchedHymn>");
            Debug.WriteLine($"Title={Title}");
            Debug.WriteLine($"HymnName={HymnName}");
            Debug.WriteLine($"Number={Number}");
            Debug.WriteLine($"Copyright={CopyrightInfo}");
            foreach (var asset in ImageAssets)
            {
                Debug.WriteLine($"ImageAsset={asset}");
            }
            Debug.WriteLine("</XenonASTStitchedHymn>");
        }

        public XenonCompilerSyntaxReport Recognize(Lexer Lexer)
        {
            throw new NotImplementedException();
        }

    }
}
