using AngleSharp.Dom;

using LutheRun.Elements.Interface;
using LutheRun.Generators;
using LutheRun.Parsers.DataModel;

using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace LutheRun.ReImport
{
    /// <summary>
    /// Builds the <see cref="ImportSnapshot"/> — the BASE-side tracking index of an LSB import
    /// (element-tracking-v2.plan.md §D1, work item W2.4) — from a completed import pipeline:
    /// the ordered emission chunk list plus the parsed service elements.
    /// <para>
    /// Pure: no file I/O, no UI. The source-HTML identity (name / sha256 / size), the app version
    /// and the target file name are supplied by the caller.
    /// </para>
    /// <para>
    /// The emission chunk list is the source of truth for unit boundaries and order
    /// (element-tracking-v2.plan.md §D1): one <see cref="TrackedUnit"/> per chunk — <c>el-*</c>
    /// chunks become <see cref="TrackedUnit.KindElement"/> units, <c>sys:*</c> chunks become
    /// <see cref="TrackedUnit.KindRegion"/> units — with 1-based inclusive line ranges derived from
    /// the cumulative body offsets in the generated text (the verbatim concatenation of the chunk
    /// bodies) and a sha256 over each unit's exact body slice. Element-only data (full fingerprint,
    /// assets, source-HTML preview/full markup) is recovered by re-fingerprinting the service
    /// elements in the generator's exact emission order and joining on the 16-hex <c>src</c>.
    /// Whole aux files become <see cref="TrackedUnit.KindAuxFile"/> units (one per file, name-sorted).
    /// </para>
    /// </summary>
    public static class ImportSnapshotBuilder
    {
        /// <summary>previewHtml truncation bound (plan §6.2: "truncated to 4 KB").</summary>
        public const int PreviewHtmlMaxChars = 4 * 1024;

        /// <summary>
        /// Builds the snapshot for one import.
        /// </summary>
        /// <param name="serviceElements">
        /// The parser's <c>ServiceElements</c>. Post-<c>CompileToXenon</c> is fine — the
        /// generator's pseudo-elements (<c>Generator == "XenonAutoGen"</c>) are skipped.
        /// </param>
        /// <param name="chunks">
        /// The ordered emission chunk list (<see cref="LSBParser.EmissionChunks"/>). The generated
        /// text must be the verbatim concatenation of these bodies — an inconsistency is a
        /// contract violation and throws (the geometry below is derived from that invariant).
        /// </param>
        /// <param name="xenonText">The generated target text (<c>parser.XenonText</c>) — unmarked, the legacy byte sequence.</param>
        /// <param name="options">The options snapshot (e.g. <c>OptionsSnapshot.Capture(options)</c>).</param>
        /// <param name="sourceHtmlFileName">The source HTML file name.</param>
        /// <param name="sourceHtmlSha256">SHA-256 hex (lowercase) of the source HTML bytes (plan §6.2 hash rule).</param>
        /// <param name="sourceHtmlSizeBytes">The source HTML file size in bytes.</param>
        /// <param name="targetFile">The target Xenon file name this snapshot applies to (e.g. "LSBImport.xenon" or "main.xenon").</param>
        /// <param name="appVersion">The app version that produced the import (e.g. <c>Xenon.Versioning.Versioning.Version.ToString()</c>).</param>
        /// <param name="importedAtUtc">The import timestamp (defaults to <c>DateTimeOffset.UtcNow</c>).</param>
        /// <param name="auxFileContents">
        /// The generated aux-file texts, keyed by file name (e.g. <c>parser.ExtraFileContents</c>;
        /// reimport-multifile.plan.md D4). One <see cref="TrackedUnit.KindAuxFile"/> unit is added per
        /// file — whole-file identity (sha256 + line count), sorted by name for deterministic output.
        /// The texts themselves are stored by the caller via <c>ImportSnapshotCodec</c>'s companion
        /// entries; null writes no aux units.
        /// </param>
        public static ImportSnapshot Build(
            IEnumerable<ParsedLSBElement> serviceElements,
            IReadOnlyList<EmissionChunk> chunks,
            string xenonText,
            OptionsSnapshot options,
            string sourceHtmlFileName,
            string sourceHtmlSha256,
            long sourceHtmlSizeBytes,
            string targetFile,
            string appVersion,
            DateTimeOffset? importedAtUtc = null,
            IReadOnlyDictionary<string, string> auxFileContents = null)
        {
            if (serviceElements == null)
            {
                throw new ArgumentNullException(nameof(serviceElements));
            }
            if (chunks == null)
            {
                throw new ArgumentNullException(nameof(chunks));
            }
            if (xenonText == null)
            {
                throw new ArgumentNullException(nameof(xenonText));
            }
            if (options == null)
            {
                throw new ArgumentNullException(nameof(options));
            }

            // The generated text must be exactly the concatenation of the chunk bodies — the unit
            // geometry below is derived from that invariant (element-tracking-v2.plan.md §D1).
            StringBuilder assembled = new StringBuilder();
            foreach (EmissionChunk c in chunks)
            {
                assembled.Append(c.Content ?? "");
            }
            if (assembled.ToString() != xenonText)
            {
                throw new ArgumentException(
                    "the generated text is not the verbatim concatenation of its emission chunk bodies — cannot derive tracked-unit geometry",
                    nameof(xenonText));
            }

            var snapshot = new ImportSnapshot
            {
                Schema = ImportSnapshot.SchemaId,
                FormatVersion = ImportSnapshot.CurrentFormatVersion,
                ImportedAtUtc = importedAtUtc ?? DateTimeOffset.UtcNow,
                AppVersion = appVersion ?? "",
                TargetFile = targetFile ?? "",
                SourceHtml = new SnapshotSourceHtml
                {
                    FileName = sourceHtmlFileName ?? "",
                    Sha256 = sourceHtmlSha256 ?? "",
                    SizeBytes = sourceHtmlSizeBytes,
                },
                Options = new SnapshotOptions
                {
                    Sha256 = options.Sha256,
                    Settings = new Dictionary<string, bool>(options.Settings ?? new Dictionary<string, bool>()),
                },
            };

            Dictionary<string, (string fingerprint, ParsedLSBElement element)> bySrc = IndexElementsBySource(serviceElements);
            List<LineSpan> lines = LineGeometry.SplitLines(xenonText);

            // One unit per emission chunk, in document order — the cumulative body offsets give each
            // unit's exact line range in the generated text (1-based inclusive, terminator-including).
            int cursor = 0;
            foreach (EmissionChunk c in chunks)
            {
                string content = c.Content ?? "";
                int startOffset = cursor;
                int endOffset = cursor + content.Length;
                cursor = endOffset;

                TrackedUnit unit = new TrackedUnit
                {
                    Id = c.Id ?? "",
                    File = targetFile ?? "",
                    StartLine = LineGeometry.LineOf(lines, startOffset),
                    EndLine = content.Length == 0 ? LineGeometry.LineOf(lines, startOffset) - 1 : LineGeometry.LineOf(lines, endOffset - 1),
                };
                unit.LineCount = unit.EndLine >= unit.StartLine ? unit.EndLine - unit.StartLine + 1 : 0;
                unit.Sha256 = OptionsHasher.Sha256Hex(unit.LineCount == 0 ? "" : LineGeometry.Slice(xenonText, unit.StartLine, unit.EndLine));

                if ((c.Id ?? "").StartsWith("el-", StringComparison.Ordinal))
                {
                    ToElementUnit(unit, c, bySrc);
                }
                else
                {
                    // sys:* region — no element-only fields (null → omitted from the JSON).
                    unit.Kind = TrackedUnit.KindRegion;
                }

                snapshot.TrackedUnits.Add(unit);
            }

            // Aux files (reimport-multifile.plan.md D4): one whole-file unit per aux file, name-sorted
            // for deterministic output. The texts themselves are stored verbatim in the companion
            // xtra/lsbimport-aux/<name> entries by ImportSnapshotCodec. An empty file is an empty
            // body (lineCount 0, inverted range).
            if (auxFileContents != null)
            {
                foreach (string name in auxFileContents.Keys.OrderBy(n => n, StringComparer.Ordinal))
                {
                    string text;
                    if (!auxFileContents.TryGetValue(name, out text))
                    {
                        continue; // defensive — a key that vanished mid-iteration is skipped, not thrown on
                    }

                    text = text ?? "";
                    int lineCount = LineGeometry.CountLines(text);
                    snapshot.TrackedUnits.Add(new TrackedUnit
                    {
                        Id = "aux:" + name,
                        Kind = TrackedUnit.KindAuxFile,
                        File = name,
                        StartLine = 1,
                        EndLine = lineCount,
                        LineCount = lineCount,
                        Sha256 = OptionsHasher.Sha256Hex(text),
                    });
                }
            }

            return snapshot;
        }

        /// <summary>
        /// Fills the element-only fields of one <see cref="TrackedUnit.KindElement"/> unit: the full
        /// fingerprint (the chunk's own, falling back to the re-fingerprinted join), type/block/order/
        /// inference/generator, the source-HTML identity (sha256 + 4 KB preview + full markup) and the
        /// referenced asset names.
        /// </summary>
        static void ToElementUnit(TrackedUnit unit, EmissionChunk c, Dictionary<string, (string fingerprint, ParsedLSBElement element)> bySrc)
        {
            unit.Kind = TrackedUnit.KindElement;

            ParsedLSBElement source = null;
            string fingerprint = c.Fingerprint ?? "";
            if (!string.IsNullOrEmpty(c.Src) &&
                bySrc.TryGetValue(c.Src, out (string fp, ParsedLSBElement el) hit))
            {
                fingerprint = hit.fp;
                source = hit.el;
            }

            unit.Fingerprint = fingerprint;
            unit.Type = c.Type ?? "";
            unit.BlockType = c.Block ?? "";
            unit.ElementOrder = c.Order;
            unit.AddedByInference = c.Inferred;
            unit.Generator = source?.Generator ?? c.Gen ?? "";

            string sourceHtml = SourceOuterHtml(source);
            unit.SourceHtml = new SnapshotElementSourceHtml
            {
                Sha256 = sourceHtml == null ? "" : OptionsHasher.Sha256Hex(sourceHtml),
                PreviewHtml = sourceHtml == null ? "" : Truncate(sourceHtml, PreviewHtmlMaxChars),
                // The full, untruncated source markup — the diff window's BASE-side rendered
                // preview (LSBReImportDiffUI prefers this over the 4 KB PreviewHtml). Without it,
                // elements longer than 4 KB (hymns with images, long readings) render cut off in
                // the BASE column.
                FullHtml = sourceHtml ?? "",
            };

            if (source != null)
            {
                unit.Assets = AssetNamesOf(source.LSBElement);
            }
        }

        /// <summary>
        /// Re-fingerprints the service elements exactly as the generator does (XenonGenerator.cs
        /// element loop: skip <c>FilterFromOutput</c>; intra-type counter per element type) and
        /// indexes them by the chunk's 16-hex <c>src</c> prefix — the join key against the emission
        /// chunks.
        /// <para>
        /// Pseudo-elements (<c>Generator == "XenonAutoGen"</c>, XenonGenerator.cs:301/:393) are
        /// excluded, mirroring the generator: their header/close chunks are <c>sys:*</c>, never
        /// <c>el-*</c>, and they never enter the generator's intra-type counters.
        /// </para>
        /// </summary>
        static Dictionary<string, (string fingerprint, ParsedLSBElement element)> IndexElementsBySource(IEnumerable<ParsedLSBElement> serviceElements)
        {
            var bySrc = new Dictionary<string, (string fingerprint, ParsedLSBElement element)>(StringComparer.Ordinal);
            var intraTypeCounters = new Dictionary<string, int>(StringComparer.Ordinal);

            foreach (ParsedLSBElement se in serviceElements)
            {
                if (se == null)
                {
                    continue;
                }
                if (se.Generator == "XenonAutoGen")
                {
                    continue; // the generator's auto-inserted pseudo-elements — never el- chunks
                }
                if (se.FilterFromOutput)
                {
                    continue; // XenonGenerator.cs:332 — filtered elements are not emitted
                }

                string typeName = ElementFingerprinter.TypeNameOf(se.LSBElement);
                int intraTypeIndex;
                intraTypeCounters.TryGetValue(typeName, out intraTypeIndex);
                intraTypeCounters[typeName] = intraTypeIndex + 1;

                string fingerprint = ElementFingerprinter.Fingerprint(se.LSBElement, intraTypeIndex);
                string src = ElementFingerprinter.ShortSrc(fingerprint);
                if (!bySrc.ContainsKey(src))
                {
                    bySrc.Add(src, (fingerprint, se));
                }
            }

            return bySrc;
        }

        /// <summary>
        /// The element's source outer HTML. Prefers the element's <b>parent</b> source element —
        /// the full <c>lsb-service-element</c>, including its <c>lsb-caption</c> — when the parser
        /// set one (precedent: <see cref="LutheRun.ReImport.PipelineRunner.BridgeSourceElements"/>,
        /// which bridges <c>chunk.Source = se.ParentSourceElement ?? FirstSourceElement(se)</c> and
        /// captures the same full markup into <c>chunk.SourceHtml</c> — the string the diff
        /// window's NEW-side preview renders). That keeps the stored BASE markup consistent with
        /// the NEW markup: a <c>static</c> element (Benediction) is stored as its full element —
        /// caption included — not just its inner content. Falls back to the concatenation of its
        /// source DOM elements' <c>OuterHtml</c> (precedent:
        /// <c>LutheRun\Wizard\LSBReCompiler.cs:40</c>) when no parent was set — for a
        /// multi-source element (the CopyTitle titlepage) that is EVERY source node. Null when
        /// the element has no source elements (inferred/raw content).
        /// </summary>
        static string SourceOuterHtml(ParsedLSBElement se)
        {
            if (se == null)
            {
                return null;
            }

            if (se.ParentSourceElement != null)
            {
                try
                {
                    string html = se.ParentSourceElement.OuterHtml;
                    if (!string.IsNullOrEmpty(html))
                    {
                        return html;
                    }
                }
                catch
                {
                    // Serialization can throw on exotic trees — fall through to the children.
                }
            }

            if (se.SourceElements == null)
            {
                return null;
            }

            var sb = new StringBuilder();
            foreach (IElement el in se.SourceElements)
            {
                if (el != null)
                {
                    sb.Append(el.OuterHtml);
                }
            }

            return sb.ToString();
        }

        /// <summary>
        /// The asset names the element's chunk references — the <c>InferedName</c> of its
        /// <see cref="IDownloadWebResource"/> images (populated at parse time, so available before
        /// <c>LoadWebAssets</c>; plan §6.2 <c>assets[]</c>, e.g. "Hymn_491_O Lord_0_7").
        /// </summary>
        static List<string> AssetNamesOf(ILSBElement element)
        {
            var names = new List<string>();
            if (element is IDownloadWebResource resource)
            {
                foreach (var image in resource.Images)
                {
                    if (image != null && !string.IsNullOrEmpty(image.InferedName))
                    {
                        names.Add(image.InferedName);
                    }
                }
            }
            return names;
        }

        /// <summary>Truncates <paramref name="text"/> to at most <paramref name="maxChars"/> characters.</summary>
        static string Truncate(string text, int maxChars)
        {
            return text.Length <= maxChars ? text : text.Substring(0, maxChars);
        }
    }
}
