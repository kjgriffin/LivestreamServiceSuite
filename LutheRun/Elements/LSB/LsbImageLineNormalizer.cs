using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace LutheRun.Elements.LSB
{
    /// <summary>
    /// One image line's audit entry in the normalization report (fix-import-image-sizes.plan.md
    /// FIX-5): where the bytes came from, what size they arrived at, what was done to them, and
    /// whether the result is an issue (the line could not be brought to its element's target width).
    /// </summary>
    public sealed class LsbNormalizationLineRecord
    {
        public string AssetName { get; set; } = "";

        /// <summary>Provenance of the bytes as loaded — "local:&lt;path&gt;" or "web:&lt;url&gt;" ("" when none).</summary>
        public string LoadedFrom { get; set; } = "";

        public int OriginalWidth { get; set; }

        public int OriginalHeight { get; set; }

        public int FinalWidth { get; set; }

        public int FinalHeight { get; set; }

        /// <summary>What was done to this line (kept / downscaled / re-downloaded… / DEGRADED…).</summary>
        public string Action { get; set; } = "";

        /// <summary>True when the line could not be reconciled to its element's target width (or never loaded at all).</summary>
        public bool IsIssue { get; set; }

        /// <summary>Nominal (consistent) width for this line. 0 = none recorded.</summary>
        public int NominalWidth { get; set; }
    }

    /// <summary>One element's audit entry in the normalization report.</summary>
    public sealed class LsbNormalizationElementReport
    {
        public string ElementName { get; set; } = "";

        /// <summary>The width every line was normalized to. 0 = no normalization performed (single/zero lines).</summary>
        public int TargetWidth { get; set; }

        /// <summary>Why the target was chosen (nominal consensus / most common loaded width / largest available / none).</summary>
        public string TargetReason { get; set; } = "";

        public List<LsbNormalizationLineRecord> Lines { get; set; } = new();

        /// <summary>assetName → nominal width for every line of this element; empty when no normalization was computed.</summary>
        public Dictionary<string, int> NominalWidthByAsset { get; set; } = new();

        public bool HasIssues => Lines.Any(l => l.IsIssue);
    }

    /// <summary>
    /// The whole-import image-normalization audit (fix-import-image-sizes.plan.md FIX-5). Built by
    /// <see cref="LsbImageLineNormalizer"/> during the shared asset-loading choke point
    /// (<c>LSBParser.LoadWebAssets</c> / <c>LoadAssetsForElement</c> — regular import and re-import
    /// both flow through it), stored on the project as the reserved entry
    /// <see cref="ExtraMetadataKey"/> (TrustySave writes every ExtraMetadata entry into the
    /// .trusty.zip, so the report becomes a new file inside the saved project), and viewable from
    /// the app's Debug menu in the user's preferred text editor.
    /// </summary>
    public sealed class LsbNormalizationReport
    {
        /// <summary>The reserved xtra/* key this report is stored under on the project (plan §D3 namespacing).</summary>
        public const string ExtraMetadataKey = "xtra/lsbimport-normalization-report.txt";

        /// <summary>The reserved xtra/* key the machine-readable normalization metadata is stored under.</summary>
        public const string MetadataExtraMetadataKey = "xtra/lsbimport-image-normalization.json";

        public string SourceHtmlName { get; set; } = "";

        public DateTime GeneratedUtc { get; set; } = DateTime.UtcNow;

        public List<LsbNormalizationElementReport> Elements { get; set; } = new();

        /// <summary>True when any line could not be reconciled to its element's target width (or never loaded at all).</summary>
        public bool HasIssues => Elements.Any(e => e.HasIssues);

        public int IssueCount => Elements.Sum(e => e.Lines.Count(l => l.IsIssue));

        /// <summary>Renders the full plain-text audit (the exact content stored on the project / shown to the user).</summary>
        public string ToText()
        {
            var sb = new StringBuilder();
            sb.AppendLine("LSB Import — Image Normalization Report");
            sb.AppendLine("=========================================");
            sb.AppendLine($"Generated (UTC): {GeneratedUtc:yyyy-MM-dd HH:mm:ss}Z");
            if (!string.IsNullOrEmpty(SourceHtmlName))
            {
                sb.AppendLine($"Source HTML: {SourceHtmlName}");
            }
            int totalLines = Elements.Sum(e => e.Lines.Count);
            sb.AppendLine($"Elements audited: {Elements.Count} · Lines audited: {totalLines} · Issues: {IssueCount}");
            sb.AppendLine();
            sb.AppendLine("Rule: image lines are NOT resized at import. Each element's consistent (nominal) width is chosen and");
            sb.AppendLine("recorded as per-line metadata; the single resize happens once at render time against that nominal width.");
            sb.AppendLine("Target per element: (1) the nominal screen width LSB wrote on the <img> tags when a clear majority of lines agree,");
            sb.AppendLine("else (2) the most common loaded width with a clear majority, else (3) the largest available width.");
            sb.AppendLine("Lines smaller than the target are re-sourced from their largest web variant and kept as-is (never upscaled); if that is");
            sb.AppendLine("impossible they keep their original bitmap and appear in the issues list below.");
            sb.AppendLine();

            foreach (var e in Elements)
            {
                sb.AppendLine($"Element: {e.ElementName}");
                if (e.TargetWidth > 0)
                {
                    sb.AppendLine($"  Target width: {e.TargetWidth} — {e.TargetReason}");
                }
                else
                {
                    sb.AppendLine($"  Target width: none — {e.TargetReason}");
                }
                foreach (var l in e.Lines)
                {
                    string size = $"{l.OriginalWidth}x{l.OriginalHeight}" +
                        ((l.FinalWidth != l.OriginalWidth || l.FinalHeight != l.OriginalHeight) ? $" → {l.FinalWidth}x{l.FinalHeight}" : "") +
                        (l.NominalWidth > 0 ? $", nominal {l.NominalWidth}" : "");
                    sb.AppendLine($"  - {l.AssetName}: {(string.IsNullOrEmpty(l.LoadedFrom) ? "no source" : l.LoadedFrom)} ({size}) — {l.Action}");
                }
                sb.AppendLine();
            }

            var issues = Elements.SelectMany(e => e.Lines.Where(l => l.IsIssue).Select(l => (Element: e.ElementName, Line: l))).ToList();
            if (issues.Count > 0)
            {
                sb.AppendLine("Issues (the import/re-import proceeded anyway):");
                foreach (var i in issues)
                {
                    sb.AppendLine($"  - Element '{i.Element}', line '{i.Line.AssetName}': {i.Line.Action}");
                }
                sb.AppendLine();
            }
            else
            {
                sb.AppendLine("Issues: none — every loaded line was brought to its element's target width.");
            }
            return sb.ToString();
        }

        /// <summary>
        /// {"format":1,"assets":{"&lt;assetName&gt;":&lt;nominalWidth&gt;,…}} — union over all elements'
        /// NominalWidthByAsset. Compact JSON, no base64 (the base64 convention belongs to ImportSnapshotCodec,
        /// not a global rule). Empty/absent map ⇒ {"format":1,"assets":{}}. Never throws; "" when nothing to record.
        /// </summary>
        public string BuildMetadataJson()
        {
            try
            {
                var assets = new Dictionary<string, int>();
                foreach (var e in Elements)
                {
                    foreach (var kv in e.NominalWidthByAsset)
                    {
                        if (!string.IsNullOrEmpty(kv.Key) && kv.Value > 0)
                        {
                            assets[kv.Key] = kv.Value;
                        }
                    }
                }

                var payload = new Dictionary<string, object>
                {
                    ["format"] = 1,
                    ["assets"] = assets,
                };
                return System.Text.Json.JsonSerializer.Serialize(payload);
            }
            catch (Exception ex)
            {
                Debug.WriteLine("Failed to build normalization metadata JSON: " + ex);
                return "";
            }
        }
    }

    /// <summary>
    /// The shared image-line normalization pathway (fix-import-image-sizes-v2.plan.md RW-2): PLANS the
    /// element's consistent width (target selection + per-line nominal-width metadata) rather than performing
    /// any import-time rescaling — the single resize happens once at render time against the recorded
    /// nominal width. UI-free, never throws — bitmap work inside try/catch; network only through
    /// <see cref="LSBElementHymn.HymnImageLine.DownloadLargestVariantAsync"/> (the existing WebHelpers client).
    /// A line that cannot be re-sourced to at least the target keeps its original bitmap (degrade, never drop)
    /// and is flagged as an issue.
    /// </summary>
    internal static class LsbImageLineNormalizer
    {
        public const string ReasonNominal = "nominal consensus (<img width> majority)";
        public const string ReasonMode = "most common loaded width";
        public const string ReasonLargest = "no clear size — largest available";

        /// <summary>
        /// Plans sizing for every loaded line in <paramref name="lines"/> and returns the per-element audit
        /// entry. No import-time rescaling is performed: lines wider than the target keep their high-res bytes;
        /// lines narrower than the target are re-sourced from their largest available web variant (never upscaled)
        /// and kept as-is. The element's consistent width is recorded as per-line nominal-width metadata for a
        /// single render-time resize. Never throws.
        /// </summary>
        public static async Task<LsbNormalizationElementReport> NormalizeAsync(string elementName, IEnumerable<LSBElementHymn.HymnImageLine> lines)
        {
            var entry = new LsbNormalizationElementReport { ElementName = elementName ?? "" };

            List<LSBElementHymn.HymnImageLine> all;
            try
            {
                all = (lines ?? Enumerable.Empty<LSBElementHymn.HymnImageLine>())
                     .Where(l => l != null)
                     .ToList();
            }
            catch
            {
                all = new List<LSBElementHymn.HymnImageLine>();
            }

            var loaded = all.Where(l => BitmapUsable(l.Bitmap)).ToList();

            // Audit lines that never got a usable bitmap (no local file, web download failed) — they
            // were delivered as name-only soft-fails; the report must say so.
            foreach (var line in all.Where(l => !BitmapUsable(l.Bitmap)))
            {
                entry.Lines.Add(new LsbNormalizationLineRecord
                {
                    AssetName = line.InferedName ?? "",
                    LoadedFrom = string.IsNullOrEmpty(line.LoadedFrom) ? "" : line.LoadedFrom + " (load failed)",
                    Action = "skipped — no usable bitmap",
                    IsIssue = true,
                });
            }

            if (loaded.Count < 2)
            {
                foreach (var line in loaded)
                {
                    entry.Lines.Add(new LsbNormalizationLineRecord
                    {
                        AssetName = line.InferedName ?? "",
                        LoadedFrom = line.LoadedFrom ?? "",
                        OriginalWidth = line.Bitmap.Width,
                        OriginalHeight = line.Bitmap.Height,
                        FinalWidth = line.Bitmap.Width,
                        FinalHeight = line.Bitmap.Height,
                        Action = loaded.Count == 1 ? "kept — single line, no siblings to compare" : "kept",
                    });
                }
                entry.TargetReason = loaded.Count == 1 ? "single line — no normalization" : "";
                return entry;
            }

            var (target, reason) = ChooseTargetWidth(loaded);
            entry.TargetWidth = target;
            entry.TargetReason = reason;

            foreach (var line in loaded)
            {
                try
                {
                    int w = line.Bitmap.Width;
                    int h = line.Bitmap.Height;

                    if (w == target)
                    {
                        entry.Lines.Add(Record(line, w, h, w, h, "kept — already at nominal width", target));
                        continue;
                    }

                    if (w > target)
                    {
                        // v2: no import-time rescale. Keep the high-res bytes as-is and record the
                        // nominal width for a single render-time resize against it.
                        entry.Lines.Add(Record(line, w, h, w, h,
                            $"kept high-res {w}x{h} — nominal width {target} recorded for render-time sizing", target));
                        continue;
                    }

                    // w < target — never upscale: re-source from the largest available web variant.
                    Bitmap larger = null;
                    try
                    {
                        larger = await line.DownloadLargestVariantAsync();
                    }
                    catch
                    {
                        larger = null; // degrade below
                    }

                    if (BitmapUsable(larger) && larger.Width >= target)
                    {
                        // v2: keep the re-sourced variant as-is — no downscale. The nominal width is
                        // recorded for render-time sizing instead.
                        SwapBitmap(line, larger);
                        line.LoadedFrom = "web:" + line.LargestWebUrl + " (re-sourced for normalization)";
                        entry.Lines.Add(Record(line, w, h, larger.Width, larger.Height,
                            $"re-sourced largest variant ({larger.Width}x{larger.Height}) — kept as-is, nominal width {target} recorded", target));
                    }
                    else
                    {
                        string why = larger == null
                            ? "no web variant available or download failed"
                            : $"largest web variant is only {larger.Width}px wide — upscaling to {target} is never performed";
                        if (larger != null)
                        {
                            try { larger.Dispose(); } catch { /* best effort */ }
                        }
                        entry.Lines.Add(Record(line, w, h, w, h, "DEGRADED — kept original bitmap: " + why, target, true));
                    }
                }
                catch (Exception ex)
                {
                    // Never throw: an unexpected per-line fault degrades to keeping the line as-is.
                    entry.Lines.Add(new LsbNormalizationLineRecord
                    {
                        AssetName = line.InferedName ?? "",
                        LoadedFrom = line.LoadedFrom ?? "",
                        NominalWidth = target,
                        Action = $"DEGRADED — unexpected error during normalization ({ex.GetType().Name}); kept original bitmap",
                        IsIssue = true,
                    });
                }
            }

            // v2: record the nominal width for every loaded line (metadata piped through to render time).
            if (target > 0)
            {
                foreach (var line in loaded)
                {
                    entry.NominalWidthByAsset[line.InferedName ?? ""] = target;
                }
            }

            return entry;
        }

        /// <summary>
        /// Chooses the element's consistent width (plan FIX-3): (1) the nominal screen-width
        /// consensus when a clear majority of lines carry one and agree on a mode — every known
        /// variant is ≥ it, so normalization stays downscale-only with no network; (2) else the
        /// most common loaded width with a clear majority; (3) else the largest available width,
        /// which guarantees downscale-only for every line by construction.
        /// </summary>
        internal static (int Target, string Reason) ChooseTargetWidth(List<LSBElementHymn.HymnImageLine> loaded)
        {
            var nominal = loaded.Where(l => l.NominalWidth > 0).Select(l => l.NominalWidth).ToList();
            if (nominal.Count * 2 > loaded.Count)
            {
                int m = Mode(nominal);
                if (nominal.Count(x => x == m) * 2 > nominal.Count)
                {
                    return (m, ReasonNominal);
                }
            }

            var actual = loaded.Select(l => l.Bitmap.Width).ToList();
            int am = Mode(actual);
            if (actual.Count(x => x == am) * 2 > actual.Count)
            {
                return (am, ReasonMode);
            }

            return (actual.Max(), ReasonLargest);
        }

        /// <summary>The most frequent value (any on ties — callers only use it behind a &gt;50% majority check).</summary>
        internal static int Mode(IEnumerable<int> values)
        {
            return values.GroupBy(x => x).OrderByDescending(g => g.Count()).First().Key;
        }

        /// <summary>True when the bitmap is non-null and still usable — reading its size does not throw.</summary>
        static bool BitmapUsable(Bitmap b)
        {
            if (b == null)
            {
                return false;
            }
            try
            {
                _ = b.Width; // a disposed bitmap throws here (ArgumentException from GDI+ / ObjectDisposedException)
                return true;
            }
            catch (Exception)
            {
                return false; // any probe failure means the bitmap is unusable — audit it, don't throw
            }
        }

        static void SwapBitmap(LSBElementHymn.HymnImageLine line, Bitmap newBitmap)
        {
            var old = line.Bitmap;
            line.Bitmap = newBitmap;
            if (old != null && old != newBitmap)
            {
                try { old.Dispose(); } catch { /* best effort */ }
            }
        }

        static LsbNormalizationLineRecord Record(LSBElementHymn.HymnImageLine line, int ow, int oh, int fw, int fh, string action, int nominalWidth = 0, bool issue = false)
        {
            return new LsbNormalizationLineRecord
            {
                AssetName = line.InferedName ?? "",
                LoadedFrom = line.LoadedFrom ?? "",
                OriginalWidth = ow,
                OriginalHeight = oh,
                FinalWidth = fw,
                FinalHeight = fh,
                NominalWidth = nominalWidth,
                Action = action,
                IsIssue = issue,
            };
        }
    }
}
