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
using System.Text;
using System.Threading.Tasks;

using static LutheRun.Elements.LSB.LSBElementHymn;

namespace LutheRun.Elements.LSB
{
    class LSBElementLiturgySung : ILSBElement, IDownloadWebResource
    {
        public string PostsetCmd { get; set; }
        private HymnImageLine Image;

        public IEnumerable<HymnImageLine> Images => Image.ItemAsEnumerable();

        public IElement SourceHTML { get; private set; }

        public BlockType BlockType(LSBImportOptions importOptions)
        {
            return Pilot.BlockType.LITURGY_CORPERATE;
        }

        public static LSBElementLiturgySung Parse(IElement element)
        {
            LSBElementLiturgySung res = new LSBElementLiturgySung();
            res.SourceHTML = element;
            HymnImageLine imageline = new HymnImageLine();
            var pictures = element?.Children.Where(c => c.LocalName == "picture");
            int localid = 0;
            foreach (var picture in pictures)
            {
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
                    var img = picture.Children.FirstOrDefault(c => c.LocalName == "img");
                    imageline.LocalPath = img?.Attributes["src"].Value;
                    int.TryParse(img?.Attributes["width"]?.Value, out int nw);
                    int.TryParse(img?.Attributes["height"]?.Value, out int nh);
                    imageline.NominalWidth = nw;
                    imageline.NominalHeight = nh;
                    // guid for uniqueness was a bad idea since we don't seem to be able to recreate them...
                    // for now use the parser's unique id generation (though not ideal code style)
                    imageline.InferedName = $"LiturgySung_{LSBParser.elementID}-{localid++}";
                    res.Image = imageline;
                }
            }
            return res;
        }

        public string DebugString()
        {
            return $"/// XENON DEBUG::Parsed as LSB_ELEMENT_SUNG_LITUGY.";
        }

        public async Task GetResourcesFromLocalOrWeb(string localpath = "")
        {
            // D1 (fix-import-image-sizes-v2.plan.md RW-1): delegate to the shared line loader so this
            // single-image liturgy element procures exactly like a hymn line — prefer the larger of local vs
            // downloaded by area, honoring D2's offline short-circuit. No normalization is applied (single
            // image, no siblings); it keeps the legacy render path.
            await Image.GetResourcesFromLocalOrWeb(localpath);
        }

        public string XenonAutoGen(LSBImportOptions lSBImportOptions, ref int indentDepth, int indentSpaces, ParsedLSBElement fullInfo, Dictionary<string, string> ExtraFiles)
        {
            StringBuilder sb = new StringBuilder();

            //sb.AppendLine("/// <XENON_AUTO_GEN>");
            sb.AppendLine($"#litimage({Image.InferedName}){PostsetCmd}".Indent(indentDepth, indentSpaces));
            //sb.AppendLine("/// </XENON_AUTO_GEN>");

            return sb.ToString();
        }
    }
}
