using AngleSharp.Text;

using LutheRun.Elements.LSB;
using LutheRun.Parsers;
using LutheRun.Parsers.DataModel;
using LutheRun.Pilot;
using LutheRun.ReImport;

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

using Xenon.Helpers;

namespace LutheRun.Generators
{
    class SeasonKeyDefinition
    {
        public string start { get; set; } = "";
        public string note { get; set; } = "";
        public Dictionary<string, string> macros { get; set; } = new Dictionary<string, string>();
        public Dictionary<string, string> extras { get; set; } = new Dictionary<string, string>();

        [JsonIgnore]
        public DateTime? StartDate
        {
            get
            {
                if (DateTime.TryParse(start, out var date))
                {
                    return date;
                }
                return null;
            }
        }
    }

    internal static class XenonGenerator
    {
        internal static (Dictionary<string, string> macros, Dictionary<string, string> extras, DateTime extractedDate, string season, bool success) ApplySeasonalMacroText(List<ParsedLSBElement> service)
        {
            bool success = false;
            string season = "unknown";
            Dictionary<string, string> newmacros = new Dictionary<string, string>();
            Dictionary<string, string> extras = new Dictionary<string, string>();
            // determine service date

            // try and find a caption/heading the looks like a date (this may not be the strongest way to do it...)
            var candidateStrings = service.Select(x => (x.LSBElement as LSBElementCaption)?.Caption).Where(x => !string.IsNullOrEmpty(x)).ToList();

            // clean up 'date' strings to remove times
            // it seems that Pastor likes to include '-- time' after for some services...
            // this doesn't parse, so we'll remove that. I think this will also give us the time too (bonus!)
            candidateStrings = candidateStrings.Select(x => x.Replace("-", "")).ToList();

            var candidateDates = new List<DateTime>();

            foreach (var cdstring in candidateStrings)
            {
                if (DateTime.TryParse(cdstring, out var date))
                {
                    candidateDates.Add(date);
                }
            }

            DateTime ldate;
            if (candidateDates.Any())
            {
                ldate = candidateDates.FirstOrDefault();
            }
            else
            {
                ldate = GuessNextServiceDateFromNow();
            }

            var keydates = GetKeySeasonDatesAsync();


            // try and find the 'most relevant' key date
            // this will be the earliest date that's equal to or later than the service
            var sdate = keydates.OrderByDescending(x => x.StartDate).FirstOrDefault(x => x.StartDate <= ldate);

            if (sdate != null)
            {
                success = true;
                season = sdate.note;
                // add all macros
                foreach (var macro in sdate.macros)
                {
                    newmacros[macro.Key] = macro.Value;
                }
                foreach (var extra in sdate.extras)
                {
                    extras[extra.Key] = extra.Value;
                }
            }

            return (newmacros, extras, ldate, season, success);
        }

        private static List<SeasonKeyDefinition> GetKeySeasonDatesAsync()
        {
            // try and find info for this date
            const string dateLookupURL = "https://raw.githubusercontent.com/kjgriffin/LivestreamServiceSuite/seasons/BlobData/seasons.json";

            List<SeasonKeyDefinition> res = new List<SeasonKeyDefinition>();

            try
            {
                Debug.WriteLine($"Fetching image {dateLookupURL} from web.");
                var resp = WebHelpers.httpClient.GetAsync(dateLookupURL).Result?.Content;
                var json = resp.ReadAsStringAsync().Result;
                res = JsonSerializer.Deserialize<List<SeasonKeyDefinition>>(json);
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"Failed trying to download: {dateLookupURL}\r\n{ex}");
            }

            return res;
        }

        internal static DateTime GuessNextServiceDateFromNow()
        {
            DateTime refNow = DateTime.Now;
            DateTime nextSunday = DateTime.Now;
            int sanity = 0;
            while (nextSunday.DayOfWeek != DayOfWeek.Sunday && sanity++ < 10)
            {
                nextSunday.AddDays(1);
            }

            return nextSunday;
        }



        class PanelResourceMap
        {
            public string url { get; set; }
            public string filename { get; set; }
        }

        /// <summary>The default panel resource-map lookup URL (the online sub-panel definitions).</summary>
        const string DefaultPanelLookupURL = "https://raw.githubusercontent.com/kjgriffin/LivestreamServiceSuite/panel-defs/BlobData/ResourceMap.json";

        /// <summary>
        /// Test seam (reimport-multifile.plan.md Phase A acceptance): when set, the online panel fetch
        /// uses this lookup URL instead of <see cref="DefaultPanelLookupURL"/> — tests serve the map and
        /// its resources from a local <c>HttpListener</c>, keeping the path hermetic. Production code
        /// never sets it; null → the default GitHub raw URL.
        /// </summary>
        internal static string PanelLookupUrlOverride { get; set; }

        private static List<(string fname, string fcontent)> GetExtraSourceFilesAsync()
        {
            // try and find info for this date
            string panelLookupURL = PanelLookupUrlOverride ?? DefaultPanelLookupURL;

            List<PanelResourceMap> res = new List<PanelResourceMap>();

            try
            {
                Debug.WriteLine($"Fetching resource {panelLookupURL} from web.");
                var resp = WebHelpers.httpClient.GetAsync(panelLookupURL).Result?.Content;
                var json = resp.ReadAsStringAsync().Result;
                res = JsonSerializer.Deserialize<List<PanelResourceMap>>(json);
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"Failed trying to download: {panelLookupURL}\r\n{ex}");
            }

            List<(string, string)> result = new List<(string, string)>();
            foreach (var resource in res)
            {
                try
                {
                    Debug.WriteLine($"Fetching resource {resource.url} from web.");
                    var resp = WebHelpers.httpClient.GetAsync(resource.url).Result?.Content;
                    var str = resp.ReadAsStringAsync().Result.ReplaceLineEndings();
                    result.Add((resource.filename, str));
                }
                catch (Exception ex)
                {
                    Debug.WriteLine($"Failed trying to download: {panelLookupURL}\r\n{ex}");
                }
            }

            return result;
        }


        public static string CompileToXenon(string ServiceFileName, LSBImportOptions options, List<ParsedLSBElement> fullservice, Dictionary<string, string> extraFileContents)
        {
            StringBuilder sb = new StringBuilder();
            foreach (var chunk in CompileToXenonWithChunks(ServiceFileName, options, fullservice, extraFileContents))
            {
                // The emitted text is the verbatim concatenation of the emission chunks' bodies —
                // no in-source tracking markers. Element tracking lives out-of-band in the import
                // snapshot's trackedUnits index (element-tracking-v2.plan.md §D1), so a fresh import
                // reproduces the legacy unmarked byte sequence exactly (G1).
                sb.Append(chunk.Content);
            }
            return sb.ToString();
        }

        /// <summary>
        /// Runs the emission — the online aux-file fetch when requested, then the mapped-to-source
        /// chunk build — and returns the ordered emission chunks: the single source of truth for the
        /// emitted text (element-tracking-v2.plan.md §D1). The generated text is always the verbatim
        /// concatenation of the chunk bodies; tracking metadata is derived from this list out-of-band,
        /// never embedded in the source.
        /// </summary>
        public static List<EmissionChunk> CompileToXenonWithChunks(string ServiceFileName, LSBImportOptions options, List<ParsedLSBElement> fullservice, Dictionary<string, string> extraFileContents)
        {
            if (options.OverrideRunWithSubPanelsToUseOnlineVersions)
            {
                // add extra crap
                var extras = GetExtraSourceFilesAsync();
                foreach (var extra in extras)
                {
                    extraFileContents[extra.fname] = extra.fcontent;
                }
            }

            return CompileToXenonMappedToSource(ServiceFileName, options, fullservice, extraFileContents);
        }

        public const string PEW_DEF = "PEW-BIBLES";
        public const string GRAND_PIANO_COMMUNION = "GRAND_PIANO_COMMUNION";
        internal static List<EmissionChunk> CompileToXenonMappedToSource(string serviceFileName, LSBImportOptions options, List<ParsedLSBElement> fullservice, Dictionary<string, string> extraFileContents)
        {
            // The ordered list of emission chunks is the single source of truth for the emitted
            // text (element-tracking-v2.plan.md §D1). Each chunk carries a stable unit id and an
            // exact byte body; CompileToXenon concatenates the bodies verbatim — byte-for-byte
            // identical to the legacy unmarked output (G1) — and the import snapshot's trackedUnits
            // index is derived from this list out-of-band.
            List<EmissionChunk> chunks = new List<EmissionChunk>();

            int indentDepth = 0;
            int indentSpace = 4;

            bool themed = options.UseThemedHymns || options.UseThemedCreeds;

            // ---- sys:header (always present) — the banner + #DEFINE lines ----
            StringBuilder headerSb = new StringBuilder();
            headerSb.Append($"\r\n////////////////////////////////////\r\n// XENON AUTO GEN: From Service File '{System.IO.Path.GetFileName(serviceFileName)}'\r\n////////////////////////////////////\r\n\r\n");

            headerSb.AppendLine($"{(options.ReadingTextNIVOverride ? "" : "// ")}#DEFINE {PEW_DEF}");
            if (options.FasterCommunionHymnIntros)
            {
                headerSb.AppendLine($"// #DEFINE {GRAND_PIANO_COMMUNION}");
            }

            // ---- sys:open + sys:seasonal (themed services only) ----
            StringBuilder openSb = null;
            StringBuilder seasonalSb = null;
            if (themed)
            {
                openSb = new StringBuilder();
                openSb.AppendLine();
                openSb.AppendLine("#scope(LSBService)".Indent(indentDepth, indentSpace));
                openSb.AppendLine("{".Indent(indentDepth, indentSpace));
                indentDepth++;
                openSb.AppendLine();
                openSb.AppendLine($"#var(\"stitchedimage.Layout\", \"{options.ServiceThemeLib}::SideBar\")".Indent(indentDepth, indentSpace));
                openSb.AppendLine($"#var(\"texthymn.Layout\", \"{options.ServiceThemeLib}::SideBar\")".Indent(indentDepth, indentSpace));
                openSb.AppendLine();

                Dictionary<string, string> macros = options.Macros;
                var smreq = XenonGenerator.ApplySeasonalMacroText(fullservice);

                seasonalSb = new StringBuilder();
                seasonalSb.AppendLine($"// See: https://github.com/kjgriffin/LivestreamServiceSuite/wiki/Themes".Indent(indentDepth, indentSpace));
                if (!smreq.success)
                {
                    seasonalSb.AppendLine($"/// </MANUAL_UPDATE name='Theme Colors'>".Indent(indentDepth, indentSpace));
                }

                if (options.InferSeason)
                {
                    macros = smreq.macros;
                    seasonalSb.AppendLine($"// Seasonal Extraction {(smreq.success ? "succeded" : "failed")} finding date [{(smreq.success ? smreq.extractedDate.ToShortDateString() : "")}] with theme for season: [{smreq.season}]".Indent(indentDepth, indentSpace));
                }

                // macros!
                foreach (var macro in macros)
                {
                    seasonalSb.AppendLine($"#var(\"{options.ServiceThemeLib}@{macro.Key}\", ```{macro.Value}```)".Indent(indentDepth, indentSpace));
                }

                // supply all the extra macros
                foreach (var macro in smreq.extras)
                {
                    seasonalSb.AppendLine($"#var(\"{macro.Key}\", ```{macro.Value}```)".Indent(indentDepth, indentSpace));
                }

                seasonalSb.AppendLine();
            }

            // Header pseudo-element — the report structure keeps the whole header blob as one element,
            // exactly as the legacy code did, so the HTML report is unchanged. The legacy loop ran the
            // header pseudo-element through sb.AppendLine(headerBlob), so its stored XenonCode carried
            // one extra trailing newline (H + NL); we reproduce that so the report is byte-identical.
            string headerBlob = headerSb.ToString() + (openSb != null ? openSb.ToString() : "") + (seasonalSb != null ? seasonalSb.ToString() : "");
            fullservice.Insert(0, new ParsedLSBElement
            {
                Generator = "XenonAutoGen",
                AddedByInference = true,
                XenonCode = headerBlob + Environment.NewLine,
                FilterFromOutput = false,
            });

            // Fine-grained header-region chunks (the source of truth for the output). The legacy
            // code emitted the header blob as a single pseudo-element via sb.AppendLine(headerBlob),
            // so exactly one newline separated the header region from the first element chunk. We
            // attach that newline to the last header chunk to preserve the legacy byte sequence.
            EmissionChunk lastHeaderChunk = new EmissionChunk { Id = "sys:header", Content = headerSb.ToString() };
            chunks.Add(lastHeaderChunk);
            if (openSb != null)
            {
                lastHeaderChunk = new EmissionChunk { Id = "sys:open", Content = openSb.ToString() };
                chunks.Add(lastHeaderChunk);
            }
            if (seasonalSb != null)
            {
                lastHeaderChunk = new EmissionChunk { Id = "sys:seasonal", Content = seasonalSb.ToString() };
                chunks.Add(lastHeaderChunk);
            }
            lastHeaderChunk.Content += Environment.NewLine;

            // ---- Element loop — each element is an el- chunk, and any pilot is a sys:pilot- chunk ----
            int pilotOrdinal = 0;
            // §D2 intra-type index: 0-based count of same-type elements emitted so far (document order).
            Dictionary<string, int> intraTypeCounters = new Dictionary<string, int>();
            for (int i = 1; i < fullservice.Count; i++)
            {
                ParsedLSBElement se = fullservice[i];
                if (se.FilterFromOutput)
                {
                    continue;
                }

                // The legacy code did sb.AppendLine(elementContent), so the element body carries a
                // trailing newline (StringBuilder.AppendLine → Environment.NewLine).
                string elementBody = (se.LSBElement?.XenonAutoGen(options, ref indentDepth, indentSpace, se, extraFileContents) ?? se.XenonCode ?? "") + Environment.NewLine;

                // here we can attach pilot
                string pilotBody = GeneratePilotCommand(indentDepth, indentSpace, options, se);

                // Reproduce the legacy trim: the legacy GeneratePilotCommand trimmed the element
                // body's trailing whitespace (AngleSharp WHATWG white-space set) before appending the
                // pilot, and only when a pilot was emitted. The element chunk keeps the one newline
                // separator that the legacy output had between the element and its pilot
                // (the concatenation of chunk bodies stays byte-identical to the legacy unmarked output).
                if (pilotBody.Length > 0)
                {
                    elementBody = TrimTrailingWhiteSpace(elementBody) + Environment.NewLine;
                }

                se.XenonCode = elementBody + pilotBody;

                // Element identity (plan §D2, W2.1): a deterministic fingerprint over the element
                // type + canonical caption/subcaption/reference + its 0-based index among same-type
                // elements in document order. The unit id is the first 4 hex of the fingerprint
                // (<c>el-XXXX</c>) and src the first 16.
                string typeName = ElementFingerprinter.TypeNameOf(se.LSBElement);
                int intraTypeIndex;
                intraTypeCounters.TryGetValue(typeName, out intraTypeIndex);
                intraTypeCounters[typeName] = intraTypeIndex + 1;
                string fingerprint = ElementFingerprinter.Fingerprint(se.LSBElement, intraTypeIndex);

                chunks.Add(new EmissionChunk
                {
                    Id = ElementFingerprinter.ShortId(fingerprint),
                    Content = elementBody,
                    Type = se.LSBElement != null ? se.LSBElement.GetType().Name : null,
                    Block = se.BlockType.ToString(),
                    Order = se.ElementOrder,
                    Inferred = se.AddedByInference,
                    Fingerprint = fingerprint,
                    Src = ElementFingerprinter.ShortSrc(fingerprint),
                    Gen = se.Generator,
                });

                if (pilotBody.Length > 0)
                {
                    chunks.Add(new EmissionChunk { Id = "sys:pilot-" + PilotOrdinal(pilotOrdinal++), Content = pilotBody });
                }
            }

            // ---- sys:close (themed services only) — the matching closing brace ----
            if (themed)
            {
                indentDepth--;
                StringBuilder closeSb = new StringBuilder();
                closeSb.AppendLine("}");

                fullservice.Add(new ParsedLSBElement
                {
                    Generator = "XenonAutoGen",
                    AddedByInference = true,
                    XenonCode = closeSb.ToString(),
                });

                chunks.Add(new EmissionChunk { Id = "sys:close", Content = closeSb.ToString() });
            }

            return chunks;
        }

        /// <summary>
        /// Maps a 0-based pilot ordinal to its within-file letter id: 0→"a", 1→"b", …, 25→"z",
        /// 26→"aa", 27→"ab", … (plan §D1 / user-confirmed chunk model: sys:pilot-a, sys:pilot-b, …;
        /// letters only, since the ABNF forbids digits in the id-value).
        /// </summary>
        private static string PilotOrdinal(int ordinal)
        {
            int n = ordinal + 1; // 1-based
            string s = "";
            while (n > 0)
            {
                int rem = (n - 1) % 26;
                s = (char)('a' + rem) + s;
                n = (n - 1) / 26;
            }
            return s;
        }

        /// <summary>
        /// Builds the <c>&gt;&gt;pilot{…}</c> block for an element, or an empty string when the
        /// element has no planned-camera actions. The caller trims the element body's trailing
        /// whitespace first (W1.1: the pilot is a separate emission chunk, sys:pilot-&lt;ordinal&gt;).
        /// </summary>
        private static string GeneratePilotCommand(int indentDepth, int indentSpace, LSBImportOptions options, ParsedLSBElement se)
        {
            StringBuilder sb = new StringBuilder();

            HashSet<CameraID> plannedCameras = new HashSet<CameraID>();
            foreach (var pcopt in options.PlannedCameras.GetType().GetProperties().Where(x => Attribute.IsDefined(x, typeof(PilotEnumMap)) && Attribute.IsDefined(x, typeof(BoolSettingAttribute))))
            {
                var camid = pcopt.GetCustomAttribute<PilotEnumMap>().ID;
                if ((bool)pcopt.GetValue(options.PlannedCameras))
                {
                    plannedCameras.Add(pcopt.GetCustomAttributes<PilotEnumMap>().First().ID);
                }

            }

            if (se.CameraUse.SafeActions.Any(x => plannedCameras.Contains(x.Key)) || se.CameraUse.RiskyActions.Any(x => plannedCameras.Contains(x.Key)))
            {
                // NOTE: the blank line that separated an element from its pilot in the legacy output
                // is now carried by the element chunk's trailing newline (see the element loop); the
                // concatenation of chunk bodies is byte-identical to the legacy sequence.
                sb.AppendLine(">>pilot{".Indent(indentDepth, indentSpace));
                indentDepth++;
                sb.AppendLine("<0>{".Indent(indentDepth, indentSpace));
                indentDepth++;
                foreach (var action in se.CameraUse.SafeActions.Where(x => plannedCameras.Contains(x.Key)))
                {
                    string camID;
                    string posPST;
                    string zoomPST;

                    if (!options.PilotCamIdMap.TryGetValue(action.Key, out camID))
                    {
                        camID = action.Key.ToString();
                    }
                    if (!options.PilotPresetMap.TryGetValue($"{action.Key.ToString().ToLower()}:{action.Value.Preset}", out posPST))
                    {
                        posPST = action.Value.Preset;
                    }
                    if (!options.PilotZoomMap.TryGetValue($"{action.Key.ToString().ToLower()}:{action.Value.Preset}", out zoomPST))
                    {
                        zoomPST = action.Value.Preset;
                    }


                    sb.AppendLine($"run[{camID}]({posPST})@15:{zoomPST};".Indent(indentDepth, indentSpace));
                }

                foreach (var action in se.CameraUse.RiskyActions.Where(x => plannedCameras.Contains(x.Key)))
                {
                    string camID;
                    string posPST;
                    string zoomPST;

                    if (!options.PilotCamIdMap.TryGetValue(action.Key, out camID))
                    {
                        camID = action.Key.ToString();
                    }
                    if (!options.PilotPresetMap.TryGetValue($"{action.Key.ToString().ToLower()}:{action.Value.Preset}", out posPST))
                    {
                        posPST = action.Value.Preset;
                    }
                    if (!options.PilotZoomMap.TryGetValue($"{action.Key.ToString().ToLower()}:{action.Value.Preset}", out zoomPST))
                    {
                        zoomPST = action.Value.Preset;
                    }


                    sb.AppendLine($"/// </MANUAL_UPDATE name='Flight Planner Stalled'>".Indent(indentDepth, indentSpace));
                    sb.AppendLine("// Flight planner: Camera movement required to resolve a future slide dependancy,".Indent(indentDepth, indentSpace));
                    sb.AppendLine("// but it conflicts with an expectation for the camera to be actively in use- preventing safe motion.".Indent(indentDepth, indentSpace));
                    sb.AppendLine($"//> run[{camID}]({posPST})@15:{zoomPST};".Indent(indentDepth, indentSpace));
                }


                indentDepth--;
                sb.AppendLine("}".Indent(indentDepth, indentSpace));
                indentDepth--;
                sb.AppendLine("}".Indent(indentDepth, indentSpace));
                sb.AppendLine();
            }

            return sb.ToString();
        }

        /// <summary>
        /// Trims trailing white-space characters using the same predicate the legacy
        /// GeneratePilotCommand used (AngleSharp WHATWG white-space set: tab, LF, FF, CR, space).
        /// This is intentionally not string.TrimEnd(), which would also strip characters the legacy
        /// code preserved (e.g. 0x85, 0xA0) — the emitted text must reproduce the legacy unmarked
        /// bytes exactly (element-tracking-v2.plan.md G1).
        /// </summary>
        private static string TrimTrailingWhiteSpace(string s)
        {
            int i = s.Length - 1;
            while (i >= 0 && s[i].IsWhiteSpaceCharacter())
            {
                i--;
            }
            return s.Substring(0, i + 1);
        }
    }

    /// <summary>
    /// One unit of generated Xenon output — a contiguous region with a stable unit id and an exact
    /// byte body. The ordered list of chunks is the single source of truth for the emitted text
    /// (element-tracking-v2.plan.md §D1); the import snapshot's trackedUnits index and the
    /// re-import pipeline's NEW-side chunk list are both derived from it out-of-band — no tracking
    /// metadata is embedded in the generated source.
    /// </summary>
    public class EmissionChunk
    {
        public string Id;
        public string Content;
        public string Type;
        public string Block;
        public int? Order;
        public bool? Inferred;
        // Full sha1 hex fingerprint (ElementFingerprinter, plan §D2). Null for sys: chunks.
        public string Fingerprint = null;
        // Element fingerprint, first 16 hex (ElementFingerprinter, plan §D2/§D1). Null for sys: chunks.
        public string Src = null;
        public string Gen;
    }
}
