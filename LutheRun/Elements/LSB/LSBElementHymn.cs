using AngleSharp.Dom;

using LutheRun.Elements.Interface;
using LutheRun.Parsers;
using LutheRun.Parsers.DataModel;
using LutheRun.Pilot;

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

using Xenon.Helpers;

namespace LutheRun.Elements.LSB
{
    class LSBElementHymn : ILSBElement, ICaptionElement, IDownloadWebResource
    {

        public string PostsetCmd { get; set; } = "";
        public string Caption { get; private set; } = "";
        public string SubCaption { get; private set; } = "";
        public string Copyright { get; private set; } = "";

        private bool HasText { get; set; } = false;
        private int imageIndex = 0;

        public bool IsCommunionHymn { get; set; } = false;

        public IEnumerable<HymnImageLine> Images => ImageUrls;

        private List<HymnTextVerse> TextVerses = new List<HymnTextVerse>();
        private List<HymnImageLine> ImageUrls = new List<HymnImageLine>();

        public IElement SourceHTML { get; private set; }

        public BlockType BlockType(LSBImportOptions importOptions)
        {
            return Pilot.BlockType.HYMN;
        }


        public int Lines
        {
            get
            {
                return Images.Count();
            }
        }

        public bool HasSeperateTextLines(string localpath = "")
        {
            int textlines = 0;

            Task.Run(() => GetResourcesFromLocalOrWeb(localpath)).Wait();
            foreach (var image in ImageUrls)
            {
                if (image.Loaded)
                {
                    //var tb = Xenon.Helpers.GraphicsHelper.TrimBitmap(image.Bitmap, Color.FromArgb(0, 0, 0, 0), false);
                    if (image.Bitmap.Height < 45)
                    {
                        textlines += 1;
                    }
                }
            }

            return textlines > 0;

        }

        /// <summary>
        /// The total absolute deviation of each line's trimmed width from the first line's, in
        /// nominal-width units (fix-import-image-sizes-v2.plan.md RW-1d): each trimmed width is divided by its
        /// line's NominalWidth (&gt;0) before accumulating, so the value is invariant to the resolution at which
        /// assets were procured (screen/retina/print). Lines without a nominal keep their raw pixel widths.
        /// The caller compares this against a threshold proportional to the number of lines (~0.02 per line —
        /// the old 10px-per-line threshold expressed in nominal-width units at the typical v1 nominal width of
        /// ~480px) to decide "one thing" vs "lots of sung liturgy".
        /// </summary>
        public double LineWidthVariance(string localpath = "")
        {
            double variance = 0;
            double width = 0;
            bool first = true;
            Task.Run(() => GetResourcesFromLocalOrWeb(localpath)).Wait();
            foreach (var image in ImageUrls)
            {
                // need to perform some image manipulation. crop based on black&white to find true size
                if (image.Loaded)
                {
                    var iwidth = (double)image.Bitmap.TrimBitmap(Color.FromArgb(0, 0, 0, 0), false).Width;
                    // Normalize by the line's nominal width so the value is resolution-invariant.
                    if (image.NominalWidth > 0)
                    {
                        iwidth /= image.NominalWidth;
                    }
                    if (first)
                    {
                        width = iwidth;
                        first = false;
                    }
                    else
                    {
                        variance += Math.Abs(iwidth - width);
                    }
                }
            }
            return variance;
        }

        public static LSBElementHymn Parse(IElement element)
        {
            // all hymns have caption and subcaption
            var res = new LSBElementHymn();
            res.SourceHTML = element;
            res.Caption = element.QuerySelectorAll(".caption-text").FirstOrDefault()?.TextContent ?? "";
            res.SubCaption = element.QuerySelectorAll(".subcaption-text").FirstOrDefault()?.TextContent ?? "";

            // then parse the lsb-content (could be either text or image)
            var content = element.Children.Where(c => c.LocalName == "lsb-content").FirstOrDefault();

            if (content == null)
            {
                return res;
            }

            // what about a full text hymn that's been custom imported?
            if (content?.Children.All(x => x.ClassList.Contains("body") || x.ClassList.Contains("copyright")) == true)
            {
                BuildTextVersesFromBodyElement(res, content, true);
                return res;
            }

            foreach (var child in content?.Children)
            {
                if (child.ClassList.Contains("numbered-stanza"))
                {
                    res.HasText = true;
                    HymnTextVerse verse = new HymnTextVerse();
                    verse.Number = child.QuerySelectorAll(".stanza-number").FirstOrDefault()?.TextContent ?? "";
                    //var s = Regex.Replace(child.TextContent, @"^\d+", "");
                    //verse.Lines = s.Split(new string[] { "\r\n", "\r", "\n", Environment.NewLine, ".", ",", ":", ";", "!", "?", "    " }, StringSplitOptions.RemoveEmptyEntries).ToList();
                    //res.TextVerses.Add(verse);
                    verse.Lines = child.ParseNumberedStanzaText();
                    res.TextVerses.Add(verse);
                }
                if (child.ClassList.Contains("doxological-numbered-stanza"))
                {
                    res.HasText = true;
                    HymnTextVerse verse = new HymnTextVerse();
                    verse.Number = child.QuerySelectorAll(".stanza-number").FirstOrDefault()?.TextContent ?? "";
                    verse.Lines = child.ParseDoxologicalNumberedStanzaText();
                    verse.Doxological = true;
                    res.TextVerses.Add(verse);
                }
                else if (child.ClassList.Contains("image"))
                {
                    HymnImageLine imageline = new HymnImageLine();
                    var picture = child.Children.First();
                    var sources = picture?.Children.Where(c => c.LocalName == "source");
                    foreach (var source in sources)
                    {
                        if (source.Attributes["media"].Value == "print")
                        {
                            imageline.PrintURL = source.Attributes["srcset"].Value;
                        }
                        else if (source.Attributes["media"].Value == "screen")
                        {
                            string src = source.Attributes["srcset"].Value;
                            var urls = src.Split(", ");
                            foreach (var url in urls)
                            {
                                // A srcset entry is "<url> [descriptor]" — strip any size
                                // descriptor (e.g. " 2x", " 1x") so the URL stays fetchable.
                                string clean = url.Trim().Split(' ').First();
                                if (url.Contains("retina"))
                                {
                                    imageline.RetinaScreenURL = clean;
                                }
                                else
                                {
                                    imageline.ScreenURL = clean;
                                }
                            }
                        }
                    }
                    var img = picture.Children.FirstOrDefault(c => c.LocalName == "img");
                    imageline.LocalPath = img?.Attributes["src"].Value;
                    int.TryParse(img?.Attributes["width"]?.Value, out int nw);
                    int.TryParse(img?.Attributes["height"]?.Value, out int nh);
                    imageline.NominalWidth = nw;
                    imageline.NominalHeight = nh;
                    imageline.InferedName = $"Hymn_{res.Caption.Replace(",", "")}_{res.imageIndex++}_{LSBParser.elementID}";
                    res.ImageUrls.Add(imageline);
                }
                else if (child.ClassList.Contains("copyright"))
                {
                    res.Copyright = res.Copyright + child.StrippedText();
                }
                else if (child.ClassList.Contains("body"))
                {
                    bool flowControl = BuildTextVersesFromBodyElement(res, child);
                    if (!flowControl)
                    {
                        continue;
                    }

                }
            }

            return res;
        }

        private static bool BuildTextVersesFromBodyElement(LSBElementHymn res, IElement child, bool knownToBeText = false)
        {
            List<string> unnumberedlines = new List<string>();
            if (!knownToBeText)
            {
                // this often is a bit 'over eager' to find anything that looks like text...
                // so lets make it check that there's actually something that looks vaugley like words beforew we start going after it
                unnumberedlines = child.ParagraphText2();
                if (unnumberedlines.All(x => string.IsNullOrWhiteSpace(x)) || unnumberedlines.FirstOrDefault()?.StartsWith('<') == true) // yeah... probably not anything we'd need to worry about
                {
                    return false;
                }
            }
            else
            {
                unnumberedlines = child.Children.Where(x => x.LocalName == "p").Select(x => x.TextContent).ToList();
            }


                res.HasText = true;


            List<HymnTextVerse> verses = new List<HymnTextVerse>();

            HymnTextVerse verse = new HymnTextVerse();
            int vnum = 1;
            verse.Number = vnum.ToString();
            verse.Lines = new List<string>();

            foreach (var line in unnumberedlines)
            {
                if (string.IsNullOrWhiteSpace(line))
                {
                    verses.Add(verse);
                    vnum += 1;
                    verse = new HymnTextVerse();
                    verse.Lines = new List<string>();
                    verse.Number = vnum.ToString();
                    continue;
                }
                else
                {
                    verse.Lines.Add(line);
                }
            }
            if (verse.Lines.Any())
            {
                verses.Add(verse);
            }
            res.TextVerses.AddRange(verses);
            return true;
        }

        public string DebugString()
        {
            if (HasText)
            {
                return $"/// XENON DEBUG::Parsed as LSB_ELEMENT_HYMN_WITH_TEXT. Caption:'{Caption}' SubCaption:'{SubCaption}''";
            }
            return "";
        }

        public string XenonAutoGen(LSBImportOptions lSBImportOptions, ref int indentDepth, int indentSpaces, ParsedLSBElement fullInfo, Dictionary<string, string> ExtraFiles)
        {
            if (lSBImportOptions.UsePIPHymns)
            {
                return XenonAutoGen_PIP(ref indentDepth, indentSpaces, lSBImportOptions);
            }
            return XenonAutoGen_Simple(ref indentDepth, indentSpaces);
        }

        public string XenonAutoGen_Simple(ref int indentDepth, int indentSpaces)
        {
            // Assumes that any text verses will always be at the end.
            StringBuilder sb = new StringBuilder();
            //sb.AppendLine("/// <XENON_AUTO_GEN>");

            // may want to get a bit more advanced for split image/text hymns to apply first only on image and last only on text
            // for now we'll just put it on both

            var imagehymn = XenonAutoGenImageHymn(ref indentDepth, indentSpaces);
            var texthymn = XenonAutoGenTextHymn(ref indentDepth, indentSpaces);

            if (!string.IsNullOrEmpty(imagehymn))
            {
                sb.AppendLine(imagehymn + PostsetCmd);
            }
            if (!string.IsNullOrEmpty(texthymn))
            {
                sb.AppendLine(texthymn + PostsetCmd);
            }
            //sb.AppendLine("/// </XENON_AUTO_GEN>");
            return sb.ToString();
        }

        private string XenonAutoGen_PIP(ref int indentDepth, int indentSpaces, LSBImportOptions lSBImportOptions)
        {
            // Assumes that any text verses will always be at the end.
            StringBuilder sb = new StringBuilder();
            //sb.AppendLine("/// <XENON_AUTO_GEN>");

            // may want to get a bit more advanced for split image/text hymns to apply postset first only on image and postset last only on text
            // for now we'll just put it on both

            string wrappername = "PrePIPScriptBlock_Hymn-std";

            if (lSBImportOptions.RunPIPHymnsLikeAProWithoutStutters)
            {
                if (IsCommunionHymn && !lSBImportOptions.ImSoProICanRunPIPHymsWithoutStuttersEvenDuringCommunion)
                {
                    // intentionally do nothing here, because I'm too lazy to d'morgan this block of logic
                }
                else
                {
                    wrappername = "PrePIPScriptBlock_Hymn-fast";
                }
            }



            if (!lSBImportOptions.WrapConsecuitivePackages)
            {
                var name = System.Reflection.Assembly.GetAssembly(typeof(ExternalPrefabGenerator))
                                          .GetManifestResourceNames()
                                          .FirstOrDefault(x => x.Contains(wrappername));

                var stream = System.Reflection.Assembly.GetAssembly(typeof(ExternalPrefabGenerator))
                    .GetManifestResourceStream(name);

                // wrap it into a scripted block
                using (StreamReader sr = new StreamReader(stream))
                {
                    string pcmd = sr.ReadToEnd();
                    pcmd = Regex.Replace(pcmd, Regex.Escape("$>"), "".PadLeft(indentSpaces));

                    pcmd = Regex.Replace(pcmd, Regex.Escape("$PIPFILL"), IsCommunionHymn ? "ORGAN" : "BACK");
                    pcmd = Regex.Replace(pcmd, Regex.Escape("$PIPCAM"), IsCommunionHymn ? "ORGAN" : "BACK");
                    pcmd = Regex.Replace(pcmd, Regex.Escape("$POSTCAM"), IsCommunionHymn ? "ORGAN" : "CENTER");

                    sb.AppendLine(pcmd.IndentBlock(indentDepth, indentSpaces));
                }
                indentDepth++;

                sb.AppendLine();
            }

            var imagehymn = XenonAutoGenImageHymn(ref indentDepth, indentSpaces);
            if (!string.IsNullOrEmpty(imagehymn))
            {
                sb.AppendLine(imagehymn + PostsetCmd);
            }
            var texthymn = XenonAutoGenTextHymn(ref indentDepth, indentSpaces);
            if (!string.IsNullOrEmpty(texthymn))
            {
                sb.AppendLine(texthymn + PostsetCmd);
            }

            if (!lSBImportOptions.WrapConsecuitivePackages)
            {
                indentDepth--;
                sb.AppendLine("}".Indent(indentDepth, indentSpaces));
            }

            return sb.ToString();
        }


        private string XenonAutoGenTextHymn(ref int indentDepth, int indentSpaces)
        {
            StringBuilder sb = new StringBuilder();
            if (HasText)
            {
                var match = Regex.Match(Caption, @"(?<number>\d+)?(?<name>.*)");
                string title = "Hymn";
                string name = match.Groups["name"]?.Value.Trim() ?? "";
                string number = match.Groups["number"]?.Value.Trim().Length > 0 ? "LSB " + match.Groups["number"]?.Value.Trim() : "";
                string tune = "";
                string copyright = Copyright;
                sb.AppendLine($"#texthymn(\"{title}\", \"{name}\", \"{tune}\", \"{number}\", \"{copyright}\")".Indent(indentDepth, indentSpaces));
                sb.AppendLine("{".Indent(indentDepth, indentSpaces));

                indentDepth++;
                foreach (var verse in TextVerses)
                {
                    //string verseinsert = verse.Number != string.Empty ? $"(Verse {verse.Number})" : "";
                    string verseinsert = string.Empty;
                    if (verse.Number != string.Empty)
                    {
                        string vformat = verse.Number.Trim();
                        if (Regex.Match(vformat, @"\d+").Success)
                        {
                            vformat = $"Verse {vformat}";
                        }
                        verseinsert = $"({vformat})";
                    }
                    if (verse.Doxological)
                    {
                        verseinsert += "[doxological]";
                    }
                    sb.AppendLine($"#verse{verseinsert}".Indent(indentDepth, indentSpaces));
                    sb.AppendLine("{".Indent(indentDepth, indentSpaces));
                    indentDepth++;
                    foreach (var line in verse.Lines)
                    {
                        sb.AppendLine(line.Trim().Indent(indentDepth, indentSpaces));
                    }
                    indentDepth--;
                    sb.AppendLine("}".Indent(indentDepth, indentSpaces));
                }
                indentDepth--;
                sb.Append("}".Indent(indentDepth, indentSpaces));
            }
            return sb.ToString();
        }

        private string XenonAutoGenImageHymn(ref int indentDepth, int indentSpaces)
        {
            StringBuilder sb = new StringBuilder();
            if (ImageUrls.Count() > 0)
            {
                var match = Regex.Match(Caption, @"(?<number>\d+)?(?<name>.*)");

                HymnCaptionExtractor.ExtractAsHymnInfo(this, out var title, out var name, out var number);
                string copyright = Copyright;

                sb.AppendLine($"#stitchedimage(\"{title}\", \"{name}\", \"{number}\", \"{copyright}\")".Indent(indentDepth, indentSpaces));
                sb.AppendLine("{".Indent(indentDepth, indentSpaces));
                indentDepth++;
                foreach (var imageline in ImageUrls)
                {
                    sb.AppendLine($"{imageline.InferedName};".Indent(indentDepth, indentSpaces));
                }
                indentDepth--;
                sb.Append("}".Indent(indentDepth, indentSpaces));
            }
            return sb.ToString();
        }

        /// <summary>
        /// Resolves an image path from a saved HTML file (a <c>src</c>/<c>srcset</c> value,
        /// relative to the HTML file) to an existing file on disk. Returns <c>null</c> when
        /// the file is not found locally.
        /// </summary>
        /// <remarks>
        /// HTML saved from a browser percent-encodes spaces in folder/file names ("%20"),
        /// while the name on disk has real spaces — so the unescaped form is tried as well
        /// ("My%20Service_files/a.png" → "My Service_files/a.png").
        /// Absolute http(s) URLs are not local files; the caller should download those.
        /// </remarks>
        internal static string ResolveLocalImageFile(string localpath, string relativePath)
        {
            if (string.IsNullOrWhiteSpace(relativePath))
            {
                return null;
            }
            if (Uri.TryCreate(relativePath, UriKind.Absolute, out Uri uri) &&
                (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps))
            {
                return null;
            }

            string candidate = Path.GetFullPath(Path.Combine(localpath, relativePath));
            if (File.Exists(candidate))
            {
                return candidate;
            }

            string unescaped = Uri.UnescapeDataString(relativePath);
            if (unescaped != relativePath)
            {
                candidate = Path.GetFullPath(Path.Combine(localpath, unescaped));
                if (File.Exists(candidate))
                {
                    return candidate;
                }
            }

            return null;
        }

        public Task GetResourcesFromLocalOrWeb(string localpath = "")
        {
            var tasks = ImageUrls.Select(async imageurls =>
            {
                if (!imageurls.Loaded)
                {
                    await imageurls.GetResourcesFromLocalOrWeb(localpath);
                }
            });
            return Task.WhenAll(tasks);
        }

        class HymnTextVerse
        {
            public bool Doxological { get; set; } = false;
            public string Number { get; set; } = "";
            public List<string> Lines { get; set; } = new List<string>();
        }

        internal class HymnImageLine : IDownloadWebResource
        {
            public string LocalPath { get; set; } = "";
            public string PrintURL { get; set; } = "";
            public string ScreenURL { get; set; } = "";
            public string RetinaScreenURL { get; set; } = "";
            public string InferedName { get; set; } = "";
            public Bitmap Bitmap { get; set; }
            public bool Loaded { get; private set; } = false;

            /// <summary>Nominal (screen-variant) width LSB wrote on the &lt;img&gt; tag. 0 = absent.</summary>
            public int NominalWidth { get; set; } = 0;

            /// <summary>Nominal (screen-variant) height LSB wrote on the &lt;img&gt; tag. 0 = absent.</summary>
            public int NominalHeight { get; set; } = 0;

            /// <summary>Provenance of the loaded bytes — "local:&lt;path&gt;" or "web:&lt;url&gt;" (normalization report audit).</summary>
            public string LoadedFrom { get; set; } = "";

            /// <summary>The largest available web variant for this line (print &gt; retina &gt; screen) — the best-quality source.</summary>
            internal string LargestWebUrl => PrintURL.Length > 0 ? PrintURL : RetinaScreenURL.Length > 0 ? RetinaScreenURL : ScreenURL;

            public IEnumerable<HymnImageLine> Images => throw new NotImplementedException();

            public static HymnImageLine Parse(IElement element, string name)
            {
                HymnImageLine imageline = new HymnImageLine();
                var picture = element.Children.First();
                var sources = picture?.Children.Where(c => c.LocalName == "source");
                foreach (var source in sources)
                {
                    if (source.Attributes["media"].Value == "print")
                    {
                        imageline.PrintURL = source.Attributes["srcset"].Value;
                    }
                    else if (source.Attributes["media"].Value == "screen")
                    {
                        string src = source.Attributes["srcset"].Value;
                        var urls = src.Split(", ");
                        foreach (var url in urls)
                        {
                            // A srcset entry is "<url> [descriptor]" — strip any size
                            // descriptor (e.g. " 2x", " 1x") so the URL stays fetchable.
                            string clean = url.Trim().Split(' ').First();
                            if (url.Contains("retina"))
                            {
                                imageline.RetinaScreenURL = clean;
                            }
                            else
                            {
                                imageline.ScreenURL = clean;
                            }
                        }
                    }
                }
                var img = picture.Children.FirstOrDefault(c => c.LocalName == "img");
                int.TryParse(img?.Attributes["width"]?.Value, out int nw);
                int.TryParse(img?.Attributes["height"]?.Value, out int nh);
                imageline.NominalWidth = nw;
                imageline.NominalHeight = nh;
                imageline.InferedName = name;
                return imageline;
            }

            /// <summary>
            /// D2 offline short-circuit (fix-import-image-sizes-v2.plan.md): counts consecutive hard connection
            /// failures within one import run so that after K=3 the remaining lines skip the download attempt
            /// entirely and use local copies immediately. Reset at parse start (<see cref="LSBParser.ParseHTML"/>).
            /// Never throws; a reset means a later online run behaves normally.
            /// </summary>
            private static int _consecutiveHardFailures = 0;

            internal const int DownloadFailureShortCircuitThreshold = 3;

            internal static bool ShouldSkipDownload() => Volatile.Read(ref _consecutiveHardFailures) >= DownloadFailureShortCircuitThreshold;

            internal static void RecordHardFailure() => Interlocked.Increment(ref _consecutiveHardFailures);

            internal static void ResetDownloadFailureTracker() => Interlocked.Exchange(ref _consecutiveHardFailures, 0);

            public Task GetResourcesFromLocalOrWeb(string localpath = "")
            {

                return Task.Run(async () =>
                            {
                                Bitmap b = null;          // the procured bitmap (local or web)
                                bool foundlocal = false;

                                // 1. Load local file if it resolves (fast; offline never blocks on a download that can't
                                //    succeed before the local read).
                                string file = ResolveLocalImageFile(localpath, LocalPath);
                                if (file != null)
                                {
                                    try
                                    {
                                        Debug.WriteLine($"Loading image from local file {file}.");
                                        b = new Bitmap(file);
                                        LoadedFrom = "local:" + file;
                                        foundlocal = true;
                                    }
                                    catch (Exception ex)
                                    {
                                        Debug.WriteLine($"Failed to load local file {file} because {ex}. Falling back to web.");
                                        try { b?.Dispose(); } catch { /* best effort */ }
                                        b = null;
                                        LoadedFrom = "";
                                    }
                                }

                                // 2. D1: when a URL exists, ALSO download the largest web variant (print > retina > screen)
                                //    and keep whichever is LARGER by area — even if local loaded. Honors D2's offline
                                //    short-circuit (skip the attempt entirely once K consecutive hard failures are seen).
                                string url = LargestWebUrl;
                                Bitmap webBmp = null;
                                if (!string.IsNullOrEmpty(url) && !ShouldSkipDownload())
                                {
                                    try
                                    {
                                        Debug.WriteLine($"Fetching image {url} from web.");

                                        using (Stream rstream = await WebHelpers.httpClient.GetStreamAsync(url))
                                        {
                                            webBmp = new Bitmap(rstream);
                                        }
                                        ResetDownloadFailureTracker(); // a success breaks the consecutive-failure run
                                    }
                                    catch (Exception ex)
                                    {
                                        Debug.WriteLine($"Failed trying to download: {url}\r\n{ex}");
                                        if (IsHardConnectionFailure(ex))
                                        {
                                            RecordHardFailure();
                                        }
                                    }
                                }

                                // 3. Choose by area; tie → local. Neither loaded → soft-fail as today (no bitmap).
                                if (webBmp != null)
                                {
                                    try
                                    {
                                        int lw = b?.Width ?? 0, lh = b?.Height ?? 0;   // local dims (before any dispose)
                                        int ww = webBmp.Width, wh = webBmp.Height;      // web dims
                                        long localArea = (long)lw * lh;
                                        long webArea = (long)ww * wh;

                                        if (!foundlocal || b == null)
                                        {
                                            // Only the web copy is available.
                                            b = webBmp;
                                            LoadedFrom = "web:" + url;
                                            webBmp = null;
                                        }
                                        else if (webArea > localArea)
                                        {
                                            try { b.Dispose(); } catch { /* best effort */ }
                                            b = webBmp;
                                            LoadedFrom = $"local+web: kept larger — local {lw}x{lh} vs web {ww}x{wh} → web";
                                            webBmp = null;
                                        }
                                        else
                                        {
                                            // Keep local (tie or smaller).
                                            try { webBmp.Dispose(); } catch { /* best effort */ }
                                            webBmp = null;
                                            LoadedFrom = $"local+web: kept larger — local {lw}x{lh} vs web {ww}x{wh} → local";
                                        }
                                    }
                                    finally
                                    {
                                        // If we bailed out mid-way (exception) and the web bitmap wasn't kept, don't leak it.
                                        if (webBmp != null && !ReferenceEquals(webBmp, b))
                                        {
                                            try { webBmp.Dispose(); } catch { /* best effort */ }
                                            webBmp = null;
                                        }
                                    }
                                }

                                try
                                {
                                    if (b != null)
                                    {
                                        Bitmap = b;
                                        Loaded = true;
                                    }
                                }
                                catch (Exception ex)
                                {
                                    Debug.WriteLine($"Failed setting image for: {LocalPath}\r\n{ex}");
                                }
                            });
            }

            /// <summary>
            /// True when the exception chain indicates a genuine connectivity problem (a SocketException, or an
            /// HttpRequestException with no status code) rather than an HTTP-level failure — the latter means we
            /// reached the server and the retry policy already did its job. Used by D2's offline short-circuit.
            /// </summary>
            static bool IsHardConnectionFailure(Exception ex)
            {
                for (var e = ex; e != null; e = e.InnerException)
                {
                    if (e is System.Net.Http.HttpRequestException hre)
                    {
                        // Reached the server (has a status code)? Not a hard failure.
                        return hre.StatusCode == null;
                    }
                    if (e is SocketException)
                    {
                        return true;
                    }
                }
                return false;
            }

            /// <summary>
            /// Downloads the largest available web variant of this line (print > retina > screen) -
            /// the best-quality source for normalization when a loaded bitmap is smaller than the
            /// target width and must be re-sourced instead of upscaled. Returns null on failure
            /// (never throws).
            /// </summary>
            public async Task<Bitmap> DownloadLargestVariantAsync()
            {
                string url = LargestWebUrl;
                // D2 (fix-import-image-sizes-v2.plan.md RW-1): honor the offline short-circuit — a run that went
                // offline mid-normalization must not keep retrying a dead connection.
                if (string.IsNullOrEmpty(url) || ShouldSkipDownload())
                {
                    return null;
                }
                try
                {
                    using (Stream rstream = await WebHelpers.httpClient.GetStreamAsync(url))
                    {
                    ResetDownloadFailureTracker(); // a success breaks the consecutive-failure run
                    return new Bitmap(rstream);
                    }
                }
                catch (Exception ex)
                {
                    Debug.WriteLine($"Failed trying to download largest variant: {url}\r\n{ex}");
                    // D2: count hard connection failures so the shared short-circuit can kick in.
                    if (IsHardConnectionFailure(ex))
                    {
                        RecordHardFailure();
                    }
                    return null;
                }
            }
        }


    }

    public static class HymnCaptionExtractor
    {
        public static void ExtractAsHymnInfo(ICaptionElement element, out string title, out string name, out string number)
        {
            var match = Regex.Match(element.Caption, @"(?<number>\d+)?(?<name>.*)");
            title = "Hymn";
            name = match.Groups["name"]?.Value.Trim() ?? "";
            number = match.Groups["number"]?.Value.Trim().Length > 0 ? "LSB " + match.Groups["number"]?.Value.Trim() : "";
        }
    }

}
