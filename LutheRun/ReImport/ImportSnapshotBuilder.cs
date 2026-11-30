using AngleSharp.Dom;

using LutheRun.Elements.Interface;
using LutheRun.Parsers.DataModel;

using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace LutheRun.ReImport
{
    /// <summary>
    /// Builds the <see cref="ImportSnapshot"/> — the BASE-side index of an LSB import
    /// (feature-implementation-plan.md §6.2, work item W2.4) — from a completed import pipeline:
    /// the parsed service elements plus the marked Xenon text the generator produced.
    /// <para>
    /// Pure: no file I/O, no UI. The source-HTML identity (name / sha256 / size), the app version
    /// and the target file name are supplied by the caller.
    /// </para>
    /// <para>
    /// The marked text is the source of truth for chunk boundaries and order (plan §D1):
    /// <c>elements[]</c> is exactly the <c>el-*</c> chunks in document order (plan §6.2) and
    /// <c>regions[]</c> the <c>sys:*</c> chunks. An element chunk's marker carries only the first
    /// 16 hex of its §D2 fingerprint (the <c>src</c> attribute), so the full fingerprint — and the
    /// element-only data (assets, source-HTML preview) — is recovered by re-fingerprinting the
    /// service elements in the generator's exact emission order
    /// (<c>XenonGenerator.CompileToXenonMappedToSource</c> element loop) and joining on that
    /// 16-hex prefix.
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
        /// <param name="xenonText">The generated target text (<c>parser.XenonText</c>), with provenance markers.</param>
        /// <param name="options">The options snapshot (e.g. <c>OptionsSnapshot.Capture(options)</c>).</param>
        /// <param name="sourceHtmlFileName">The source HTML file name.</param>
        /// <param name="sourceHtmlSha256">SHA-256 hex (lowercase) of the source HTML bytes (plan §6.2 hash rule).</param>
        /// <param name="sourceHtmlSizeBytes">The source HTML file size in bytes.</param>
        /// <param name="targetFile">The target Xenon file name this snapshot applies to (e.g. "LSBImport.xenon" or "main.xenon").</param>
        /// <param name="appVersion">The app version that produced the import (e.g. <c>Xenon.Versioning.Versioning.Version.ToString()</c>).</param>
        /// <param name="importedAtUtc">The import timestamp (defaults to <c>DateTimeOffset.UtcNow</c>).</param>
        /// <param name="auxFileContents">
        /// The generated aux-file texts, keyed by file name (e.g. <c>parser.ExtraFileContents</c>;
        /// reimport-multifile.plan.md D4). One <see cref="SnapshotAuxFile"/> index entry is added per
        /// file — whole-file BASE-text identity (sha256 + line count), sorted by name for
        /// deterministic output. The texts themselves are stored by the caller via
        /// <c>ImportSnapshotCodec</c>'s companion entries; null writes no aux index entries.
        /// </param>
        public static ImportSnapshot Build(
            IEnumerable<ParsedLSBElement> serviceElements,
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
            if (xenonText == null)
            {
                throw new ArgumentNullException(nameof(xenonText));
            }
            if (options == null)
            {
                throw new ArgumentNullException(nameof(options));
            }

            XenonMarkerParseResult parse = XenonMarkerParser.Parse(xenonText);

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

            foreach (ImportChunk chunk in parse.Chunks)
            {
                if (chunk.Id.StartsWith("el-", StringComparison.Ordinal))
                {
                    snapshot.Elements.Add(ToSnapshotElement(chunk, bySrc));
                }
                else if (chunk.Id.StartsWith("sys:", StringComparison.Ordinal))
                {
                    snapshot.Regions.Add(new SnapshotRegion
                    {
                        Id = chunk.Id,
                        StartLine = chunk.LineStart,
                        EndLine = chunk.LineEnd,
                        Sha256 = OptionsHasher.Sha256Hex(chunk.XenonCode),
                    });
                }
            }

            // Aux files (reimport-multifile.plan.md D4): one index entry per aux file — the whole-file
            // BASE-text identity (sha256 + line count, plan §6.2 hash rule). Sorted by name so the
            // JSON "auxFiles[]" array is deterministic across runs. The texts themselves are stored
            // verbatim in the companion xtra/lsbimport-aux/<name> entries by ImportSnapshotCodec.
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
                    snapshot.AuxFiles.Add(new SnapshotAuxFile
                    {
                        Name = name,
                        Sha256 = OptionsHasher.Sha256Hex(text),
                        LineCount = CountLines(text),
                    });
                }
            }

            return snapshot;
        }

        /// <summary>
        /// Re-fingerprints the service elements exactly as the generator does (XenonGenerator.cs
        /// element loop: skip <c>FilterFromOutput</c>; intra-type counter per element type) and
        /// indexes them by the marker's 16-hex <c>src</c> prefix — the join key against the parsed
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
        /// One <c>elements[]</c> entry from its marker chunk (identity, order, baseChunk) joined to
        /// the element model (full fingerprint, assets, source-HTML preview).
        /// </summary>
        static SnapshotElement ToSnapshotElement(ImportChunk chunk, Dictionary<string, (string fingerprint, ParsedLSBElement element)> bySrc)
        {
            ParsedLSBElement source = null;
            string fingerprint = "";
            if (!string.IsNullOrEmpty(chunk.SourceFingerprint) &&
                bySrc.TryGetValue(chunk.SourceFingerprint, out var hit))
            {
                fingerprint = hit.fingerprint;
                source = hit.element;
            }

            string sourceHtml = SourceOuterHtml(source);

            var element = new SnapshotElement
            {
                Id = chunk.Id,
                Fingerprint = fingerprint,
                Type = chunk.Type,
                BlockType = chunk.BlockType,
                ElementOrder = chunk.ElementOrder,
                AddedByInference = chunk.Inferred,
                FilteredFromOutput = false, // el- chunks are by definition emitted (the generator skips filtered elements)
                Generator = source?.Generator ?? chunk.Generator,
                SourceHtml = new SnapshotElementSourceHtml
                {
                    Sha256 = sourceHtml == null ? "" : OptionsHasher.Sha256Hex(sourceHtml),
                    PreviewHtml = sourceHtml == null ? "" : Truncate(sourceHtml, PreviewHtmlMaxChars),
                    // The full, untruncated source markup — the diff window's BASE-side rendered
                    // preview (LSBReImportDiffUI.LookupBasePreview prefers this over the 4 KB
                    // PreviewHtml). Without it, elements longer than 4 KB (hymns with images, long
                    // readings) render cut off in the BASE column.
                    FullHtml = sourceHtml ?? "",
                },
                BaseChunk = new SnapshotElementBaseChunk
                {
                    LineCount = CountLines(chunk.XenonCode),
                    Sha256 = OptionsHasher.Sha256Hex(chunk.XenonCode),
                },
            };

            if (source != null)
            {
                element.Assets = AssetNamesOf(source.LSBElement);
            }

            return element;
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

        /// <summary>The line count of a chunk body (a trailing newline does not add an extra line).</summary>
        static int CountLines(string text)
        {
            if (string.IsNullOrEmpty(text))
            {
                return 0;
            }

            int count = 1;
            foreach (char c in text)
            {
                if (c == '\n')
                {
                    count++;
                }
            }

            return count;
        }

        /// <summary>Truncates <paramref name="text"/> to at most <paramref name="maxChars"/> characters.</summary>
        static string Truncate(string text, int maxChars)
        {
            return text.Length <= maxChars ? text : text.Substring(0, maxChars);
        }
    }
}
