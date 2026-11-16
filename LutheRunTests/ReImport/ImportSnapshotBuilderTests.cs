using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading.Tasks;

using AngleSharp.Dom;
using AngleSharp.Html.Parser;

using CommonVersionInfo;
using LutheRun.Elements.Interface;
using LutheRun.Elements.LSB;
using LutheRun.Parsers;
using LutheRun.Parsers.DataModel;
using LutheRun.Pilot;
using LutheRun.ReImport;
using Microsoft.VisualStudio.TestTools.UnitTesting;

using Xenon.SaveLoad;
using Xenon.SlideAssembly;

namespace LutheRun.ReImport.Tests
{
    /// <summary>
    /// W2.4 (feature-implementation-plan.md §6.2, work item W2.4): <see cref="ImportSnapshotBuilder"/> —
    /// the BASE-side index built from a completed import pipeline.
    /// <para>
    /// Coverage: (a) the fixture pipeline snapshots match the W1.2 marker parse exactly —
    /// <c>elements[]</c> order/ids == <c>el-*</c> chunk order (plan :372), <c>regions[]</c> == the
    /// <c>sys:*</c> chunks with 1-based inclusive line spans (plan :374), per-element identity
    /// (full 40-hex fingerprint, id/src prefix invariants, plan §D2) and <c>baseChunk</c>
    /// lineCount/sha256 derived from the chunk body; (b) the generator's pseudo-elements
    /// (<c>Generator == "XenonAutoGen"</c>) never appear in <c>elements[]</c>; (c) the asset join —
    /// per-element <c>assets[]</c> from the element's <c>IDownloadWebResource</c> images (plan §6.2) —
    /// and the source-HTML preview (≤ 4 KB, plan :376) with the sha over the full text; (d)
    /// determinism; and (e) the real fixture snapshot round-tripping through <c>Project</c> and
    /// <c>TrustySave</c> (mechanism A, plan §D3).
    /// </para>
    /// <para>
    /// The hermetic option pins mirror <c>LSBImportSmokeTests</c> (W1.3): the fixture pipelines
    /// are byte-deterministic, which is what lets these tests assert exact fingerprints and hashes.
    /// </para>
    /// </summary>
    [TestClass]
    public class ImportSnapshotBuilderTests
    {
        public TestContext TestContext { get; set; }

        [ClassInitialize]
        public static void InitializeClass(TestContext _)
        {
            // The Project/compile path dereferences Versioning.Version (XenonLayoutManager.cs:299)
            // — null in a bare test host. Mirror production's 2.1.0.6-Debug.
            Xenon.Versioning.Versioning.SetVersion(new BuildVersion(2, 1, 0, 6, "Debug"));
        }

        #region helpers

        /// <summary>Resolves a fixture file under the test output's <c>ReImport\Fixtures</c> directory.</summary>
        string FixturePath(string name)
        {
            string p = Path.Combine(AppContext.BaseDirectory, "ReImport", "Fixtures", name);
            Assert.IsTrue(File.Exists(p), $"fixture missing: {p}");
            return p;
        }

        /// <summary>Builds the locked hermetic option set (same pins as <c>LSBImportSmokeTests</c>).</summary>
        static LSBImportOptions BuildPinnedOptions(bool emitProvenance)
        {
            LSBImportOptions options = new LSBImportOptions();
            options.EmitProvenance = emitProvenance;

            options.UsePIPHymns = false;
            options.ExpandSermonWithAutoShutdown = false;
            options.FlightPlanning = true;
            options.UseThemedHymns = false;
            options.UseThemedCreeds = false;
            options.OverrideRunWithSubPanelsToUseOnlineVersions = false;
            options.UseComplexReading = false;
            options.OnlyKnownCaptions = true;
            options.WrapConsecuitivePackages = false;
            return options;
        }

        /// <summary>Drives the production flow over one fixture and returns the parser (marked mode).</summary>
        async Task<LSBParser> RunPipeline(string fixtureName)
        {
            LSBParser parser = new LSBParser();
            LSBImportOptions options = BuildPinnedOptions(emitProvenance: true);
            parser.LSBImportOptions = options;

            await parser.ParseHTML(FixturePath(fixtureName));
            parser.Serviceify(options);
            parser.CompileToXenon();

            Assert.IsTrue(parser.ServiceElements != null && parser.ServiceElements.Count > 0,
                $"{fixtureName}: parse produced no service elements (ParseHTML swallows exceptions)");
            Assert.IsFalse(string.IsNullOrEmpty(parser.XenonText),
                $"{fixtureName}: pipeline produced no xenon text");
            return parser;
        }

        /// <summary>The fixed import timestamp for the determinism-sensitive assertions.</summary>
        static readonly DateTimeOffset FixedTimestamp = new DateTimeOffset(2026, 11, 10, 12, 0, 0, TimeSpan.Zero);

        /// <summary>
        /// Builds the snapshot the way the production wiring (MainWindow <c>ClickImportService</c>)
        /// does: source-HTML name/sha256/size from the file, options via <c>OptionsSnapshot.Capture</c>.
        /// </summary>
        static ImportSnapshot BuildSnapshotFor(LSBParser parser, string fixturePath, LSBImportOptions options)
        {
            byte[] htmlBytes = File.ReadAllBytes(fixturePath);
            string sha = Sha256HexBytes(htmlBytes);
            return ImportSnapshotBuilder.Build(
                parser.ServiceElements,
                parser.XenonText,
                OptionsSnapshot.Capture(options),
                Path.GetFileName(fixturePath),
                sha,
                htmlBytes.Length,
                "LSBImport.xenon",
                "2.1.0.6-Debug",
                FixedTimestamp);
        }

        static string Sha256HexBytes(byte[] bytes)
        {
            using (SHA256 sha = SHA256.Create())
            {
                byte[] digest = sha.ComputeHash(bytes);
                return BitConverter.ToString(digest).Replace("-", "").ToLowerInvariant();
            }
        }

        /// <summary>The shared assertion battery for a fixture-derived snapshot (shape, plan §6.2).</summary>
        static void AssertSnapshotShape(string fixtureName, LSBParser parser, ImportSnapshot snapshot)
        {
            XenonMarkerParseResult parse = XenonMarkerParser.Parse(parser.XenonText);
            Assert.IsTrue(parse.HasMarkers, $"{fixtureName}: expected provenance markers in the marked output");
            Assert.HasCount(0, parse.Warnings, $"{fixtureName}: parse warnings: {string.Join("; ", parse.Warnings)}");

            List<ImportChunk> elChunks = parse.Chunks.Where(c => c.Id.StartsWith("el-", StringComparison.Ordinal)).ToList();
            List<ImportChunk> sysChunks = parse.Chunks.Where(c => c.Id.StartsWith("sys:", StringComparison.Ordinal)).ToList();
            Assert.IsGreaterThanOrEqualTo(1, elChunks.Count, $"{fixtureName}: expected at least one element chunk");

            // ---- header fields (plan §6.2) ----
            Assert.AreEqual(ImportSnapshot.SchemaId, snapshot.Schema);
            Assert.AreEqual(ImportSnapshot.CurrentFormatVersion, snapshot.FormatVersion);
            Assert.AreEqual("LSBImport.xenon", snapshot.TargetFile);
            Assert.AreEqual("2.1.0.6-Debug", snapshot.AppVersion);
            Assert.AreEqual(FixedTimestamp, snapshot.ImportedAtUtc);
            Assert.IsFalse(string.IsNullOrEmpty(snapshot.SourceHtml.FileName), $"{fixtureName}: sourceHtml.fileName missing");
            Assert.AreEqual(64, snapshot.SourceHtml.Sha256.Length, $"{fixtureName}: sourceHtml.sha256 must be a 64-hex SHA-256 digest");
            Assert.IsGreaterThan(0, snapshot.SourceHtml.SizeBytes, $"{fixtureName}: sourceHtml.sizeBytes must be > 0");
            Assert.IsFalse(string.IsNullOrEmpty(snapshot.Options.Sha256), $"{fixtureName}: options.sha256 missing");
            Assert.IsGreaterThan(0, snapshot.Options.Settings.Count, $"{fixtureName}: options.settings must be non-empty");

            // ---- counts and order (plan :372: elements[] order == marker order; :374 regions[] == sys: chunks) ----
            Assert.HasCount(elChunks.Count, snapshot.Elements, $"{fixtureName}: elements[] count must equal the el- chunk count");
            Assert.HasCount(sysChunks.Count, snapshot.Regions, $"{fixtureName}: regions[] count must equal the sys: chunk count");
            Assert.AreEqual(string.Join(";", elChunks.Select(c => c.Id)), string.Join(";", snapshot.Elements.Select(e => e.Id)),
                $"{fixtureName}: elements[] order must equal the document order of the el- markers (plan :372)");
            Assert.AreEqual(string.Join(";", sysChunks.Select(c => c.Id)), string.Join(";", snapshot.Regions.Select(r => r.Id)),
                $"{fixtureName}: regions[] must be exactly the sys: chunks in document order (plan :374)");

            // ---- per-element identity (plan :373: id == marker id; fingerprint §D2) ----
            for (int i = 0; i < elChunks.Count; i++)
            {
                ImportChunk chunk = elChunks[i];
                SnapshotElement el = snapshot.Elements[i];

                Assert.AreEqual(chunk.Id, el.Id, $"{fixtureName}: elements[{i}].id must be the marker id (plan :373)");
                Assert.AreEqual(40, el.Fingerprint.Length, $"{fixtureName}: elements[{i}].fingerprint must be the full 40-hex §D2 fingerprint");
                Assert.AreEqual(chunk.Id.Substring(3, 4), el.Fingerprint.Substring(0, 4),
                    $"{fixtureName}: elements[{i}].id must be el- + first 4 hex of the fingerprint (ABNF, plan §6.1)");
                Assert.IsTrue(el.Fingerprint.StartsWith(chunk.SourceFingerprint, StringComparison.Ordinal),
                    $"{fixtureName}: elements[{i}].fingerprint must start with the marker src (first 16 hex, plan §D1)");
                Assert.AreEqual(chunk.Type, el.Type, $"{fixtureName}: elements[{i}].type must be the marker type");
                Assert.AreEqual(chunk.BlockType, el.BlockType, $"{fixtureName}: elements[{i}].blockType must be the marker block");
                Assert.AreEqual(chunk.ElementOrder, el.ElementOrder, $"{fixtureName}: elements[{i}].elementOrder must be the marker order");
                Assert.AreEqual(chunk.Inferred, el.AddedByInference, $"{fixtureName}: elements[{i}].addedByInference must be the marker inf");

                // baseChunk (plan :373/:376): content identity of the BASE-side chunk text.
                Assert.AreEqual(OptionsHasher.Sha256Hex(chunk.XenonCode), el.BaseChunk.Sha256,
                    $"{fixtureName}: elements[{i}].baseChunk.sha256 must hash the chunk body");
                // an element may emit an empty body (e.g. an inferred element that produces no Xenon) —
                // lineCount is then 0, which is valid; the sha is the sha of the empty string
                Assert.IsGreaterThanOrEqualTo(0, el.BaseChunk.LineCount, $"{fixtureName}: elements[{i}].baseChunk.lineCount must be non-negative");

                // sourceHtml preview bound (plan :376: "truncated to 4 KB") + consistent sha/preview pairing.
                Assert.IsLessThanOrEqualTo(ImportSnapshotBuilder.PreviewHtmlMaxChars, el.SourceHtml.PreviewHtml.Length,
                    $"{fixtureName}: elements[{i}].sourceHtml.previewHtml exceeds the 4 KB bound");
                if (string.IsNullOrEmpty(el.SourceHtml.PreviewHtml))
                {
                    Assert.AreEqual("", el.SourceHtml.Sha256, $"{fixtureName}: elements[{i}].sourceHtml.sha256 must be empty without a preview");
                }
                else
                {
                    Assert.AreEqual(64, el.SourceHtml.Sha256.Length, $"{fixtureName}: elements[{i}].sourceHtml.sha256 must be a 64-hex digest");
                }
            }

            // ---- per-region line spans (1-based inclusive, from the marker parse) ----
            for (int i = 0; i < sysChunks.Count; i++)
            {
                ImportChunk chunk = sysChunks[i];
                SnapshotRegion region = snapshot.Regions[i];

                Assert.AreEqual(chunk.LineStart, region.StartLine, $"{fixtureName}: regions[{i}].startLine must be the 1-based start-marker line");
                Assert.AreEqual(chunk.LineEnd, region.EndLine, $"{fixtureName}: regions[{i}].endLine must be the 1-based end-marker line");
                Assert.IsGreaterThanOrEqualTo(1, region.StartLine, $"{fixtureName}: regions[{i}].startLine must be >= 1");
                Assert.IsGreaterThanOrEqualTo(region.StartLine, region.EndLine, $"{fixtureName}: regions[{i}].endLine must be >= startLine");
                Assert.AreEqual(OptionsHasher.Sha256Hex(chunk.XenonCode), region.Sha256,
                    $"{fixtureName}: regions[{i}].sha256 must hash the region body");
            }
        }

        #endregion

        #region fixture pipeline tests

        [TestMethod]
        public async Task Fixture1_Snapshot_MatchesMarkerParse()
        {
            LSBParser parser = await RunPipeline("fixture1-full-service.html");
            string fixturePath = FixturePath("fixture1-full-service.html");

            byte[] htmlBytes = File.ReadAllBytes(fixturePath);
            ImportSnapshot snapshot = BuildSnapshotFor(parser, fixturePath, parser.LSBImportOptions);

            AssertSnapshotShape("fixture1", parser, snapshot);
            Assert.AreEqual("fixture1-full-service.html", snapshot.SourceHtml.FileName);
            Assert.AreEqual(Sha256HexBytes(htmlBytes), snapshot.SourceHtml.Sha256);
            Assert.AreEqual(htmlBytes.Length, snapshot.SourceHtml.SizeBytes);

            // the fixture service must exercise both kinds of regions and several elements
            Assert.IsTrue(snapshot.Regions.Any(r => r.Id == "sys:header"), "fixture1: expected the sys:header region");
            Assert.IsTrue(snapshot.Regions.Any(r => r.Id.StartsWith("sys:pilot-", StringComparison.Ordinal)), "fixture1: expected at least one sys:pilot- region");
            Assert.IsGreaterThanOrEqualTo(3, snapshot.Elements.Count, "fixture1: expected at least three element entries");
        }

        [TestMethod]
        public async Task Fixture2_Snapshot_MatchesMarkerParse()
        {
            LSBParser parser = await RunPipeline("fixture2-variant-service.html");
            ImportSnapshot snapshot = BuildSnapshotFor(parser, FixturePath("fixture2-variant-service.html"), parser.LSBImportOptions);
            AssertSnapshotShape("fixture2", parser, snapshot);
        }

        [TestMethod]
        public async Task Fixture3_Minimal_Snapshot_Built()
        {
            LSBParser parser = await RunPipeline("fixture3-minimal-service.html");
            ImportSnapshot snapshot = BuildSnapshotFor(parser, FixturePath("fixture3-minimal-service.html"), parser.LSBImportOptions);
            AssertSnapshotShape("fixture3", parser, snapshot);
        }

        [TestMethod]
        public async Task Fixture1_Snapshot_ExcludesPseudoElements()
        {
            // The generator inserts its header pseudo-element into the service list
            // (Generator == "XenonAutoGen", XenonGenerator.cs:299-305) — it must not leak into
            // elements[] (it is the sys:header region), and its fingerprint must not be used
            // to displace a real element's intra-type index (the generator's element loop
            // starts after the header, XenonGenerator.cs:329).
            LSBParser parser = await RunPipeline("fixture1-full-service.html");
            Assert.IsTrue(parser.ServiceElements.Any(se => se.Generator == "XenonAutoGen"),
                "expected the generator's pseudo-elements to be present in the service list");

            ImportSnapshot snapshot = BuildSnapshotFor(parser, FixturePath("fixture1-full-service.html"), parser.LSBImportOptions);
            Assert.IsTrue(snapshot.Elements.All(e => e.Id.StartsWith("el-", StringComparison.Ordinal)),
                "elements[] must contain only el- ids");
            Assert.IsTrue(snapshot.Elements.All(e => e.Generator != "XenonAutoGen"),
                "no pseudo-element may appear in elements[] (they are sys: regions)");

            // every chunk is either in elements[] or in regions[] — nothing dropped, nothing doubled
            XenonMarkerParseResult parse = XenonMarkerParser.Parse(parser.XenonText);
            Assert.AreEqual(parse.Chunks.Count, snapshot.Elements.Count + snapshot.Regions.Count,
                "elements[] + regions[] must account for every chunk exactly once");
        }

        #endregion

        #region synthetic element tests (asset join + preview truncation)

        /// <summary>
        /// A minimal <see cref="ILSBElement"/>-style double with a settable image list: the real
        /// <c>LSBElementHymn</c> has private <c>Caption</c>/<c>ImageUrls</c>, but the builder only
        /// needs <c>IDownloadWebResource.Images</c> (the join and the asset names). The type switch
        /// in <see cref="ElementFingerprinter.ExtractParts"/> falls through to the default for
        /// unknown types, so the fingerprint is type name + intra-type index — deterministic.
        /// </summary>
        internal sealed class FakeDownloadableElement : ILSBElement, IDownloadWebResource
        {
            private readonly List<LSBElementHymn.HymnImageLine> _images;

            public FakeDownloadableElement(params string[] inferredImageNames)
            {
                _images = new List<LSBElementHymn.HymnImageLine>();
                foreach (string name in inferredImageNames)
                {
                    _images.Add(new LSBElementHymn.HymnImageLine { InferedName = name });
                }
            }

            public string PostsetCmd { get; set; } = "";
            public string DebugString() => "";
            public string XenonAutoGen(LSBImportOptions importOptions, ref int indentDepth, int indentSpace, ParsedLSBElement fullInfo, Dictionary<string, string> extraFiles) => "";
            public IElement SourceHTML => null!;
            public BlockType BlockType(LSBImportOptions importOptions) => Pilot.BlockType.HYMN;
            public IEnumerable<LSBElementHymn.HymnImageLine> Images => _images;
            public Task GetResourcesFromLocalOrWeb(string path = "") => Task.CompletedTask;
        }

        /// <summary>
        /// Builds a one-element marked text for <paramref name="element"/> whose marker carries the
        /// element's own fingerprint id/src — the same join key the generator emits — so the
        /// builder's fingerprint join must resolve.
        /// </summary>
        static (string text, string fingerprint) MakeMarkedTextFor(ILSBElement element, string body)
        {
            string fingerprint = ElementFingerprinter.Fingerprint(element, intraTypeIndex: 0);
            string id = ElementFingerprinter.ShortId(fingerprint);
            string text = "/// @lsb-import v1 id=\"" + id + "\" type=\"" + ElementFingerprinter.TypeNameOf(element) + "\" block=\"HYMN\" order=\"1\" inf=\"false\" src=\"" + ElementFingerprinter.ShortSrc(fingerprint) + "\"\r\n"
                       + body + "\r\n"
                       + "/// @lsb-import /v1 id=\"" + id + "\"\r\n";
            return (text, fingerprint);
        }

        [TestMethod]
        public void SyntheticElement_AssetsJoinByFingerprint()
        {
            FakeDownloadableElement element = new FakeDownloadableElement("Hymn_O Come All Ye Faithful_0_7", "Hymn_O Come All Ye Faithful_1_7");
            ParsedLSBElement se = new ParsedLSBElement
            {
                ElementOrder = 1,
                LSBElement = element,
                Generator = "[Top LSB Element]; (E) => E.C:hymn",
            };
            string body = "    #var(\"Hymn_O Come All Ye Faithful_0_7\", ```img```)\r\n";
            (string text, string fingerprint) = MakeMarkedTextFor(element, body);

            // test-setup guard: the synthetic markers must parse as exactly one well-formed chunk
            XenonMarkerParseResult parse = XenonMarkerParser.Parse(text);
            Assert.HasCount(1, parse.Chunks);
            Assert.IsFalse(parse.Chunks[0].Malformed, "synthetic markers must be well-formed");
            Assert.AreEqual(body, parse.Chunks[0].XenonCode, "the chunk body must be the emitted body (the parser strips the trailing separator)");

            ImportSnapshot snapshot = ImportSnapshotBuilder.Build(
                new[] { se }, text, OptionsSnapshot.Capture(BuildPinnedOptions(true)),
                "synthetic.html", "0000000000000000000000000000000000000000000000000000000000000000", 1,
                "main.xenon", "2.1.0.6-Debug", FixedTimestamp);

            Assert.HasCount(1, snapshot.Elements);
            SnapshotElement el = snapshot.Elements[0];
            Assert.AreEqual(ElementFingerprinter.ShortId(fingerprint), el.Id);
            Assert.AreEqual(fingerprint, el.Fingerprint, "the full 40-hex fingerprint must be recomputed from the element (the marker only carries src)");
            Assert.AreEqual("[Top LSB Element]; (E) => E.C:hymn", el.Generator, "the generator string must come from the element model");

            // assets[] == the element's image InferedNames (plan §6.2)
            Assert.AreEqual(
                string.Join(";", element.Images.Select(i => i.InferedName)),
                string.Join(";", el.Assets),
                "elements[].assets must be the IDownloadWebResource image InferedNames");

            Assert.AreEqual(OptionsHasher.Sha256Hex(body), el.BaseChunk.Sha256, "baseChunk.sha256 must hash the chunk body");
        }

        [TestMethod]
        public void SyntheticElement_AssetsEmptyForNonDownloadable()
        {
            // A plain ILSBElement (no IDownloadWebResource) must not report assets — even when
            // the chunk text mentions an asset name.
            FakePlainElement element = new FakePlainElement();
            ParsedLSBElement se = new ParsedLSBElement
            {
                ElementOrder = 1,
                LSBElement = element,
                Generator = "",
            };
            string body = "    #var(\"SomeAsset_0_3\", ```img```)\r\n";
            (string text, _) = MakeMarkedTextFor(element, body);

            ImportSnapshot snapshot = ImportSnapshotBuilder.Build(
                new[] { se }, text, OptionsSnapshot.Capture(BuildPinnedOptions(true)),
                "synthetic.html", "0000000000000000000000000000000000000000000000000000000000000000", 1,
                "main.xenon", "2.1.0.6-Debug", FixedTimestamp);

            Assert.HasCount(1, snapshot.Elements);
            Assert.HasCount(0, snapshot.Elements[0].Assets, "non-IDownloadWebResource elements must have no assets");
        }

        internal sealed class FakePlainElement : ILSBElement
        {
            public string PostsetCmd { get; set; } = "";
            public string DebugString() => "";
            public string XenonAutoGen(LSBImportOptions importOptions, ref int indentDepth, int indentSpace, ParsedLSBElement fullInfo, Dictionary<string, string> extraFiles) => "";
            public IElement SourceHTML => null!;
            public BlockType BlockType(LSBImportOptions importOptions) => Pilot.BlockType.HYMN;
        }

        [TestMethod]
        public async Task SyntheticElement_PreviewHtmlTruncatedTo4KB_AndHashedInFull()
        {
            // A source outer HTML over the 4 KB bound: the preview must be cut at exactly 4 KB,
            // and the sha must cover the FULL text (the hash is the identity, the preview is not).
            string longContent = string.Concat(Enumerable.Repeat("lorem ipsum dolor sit amet ", 200)); // ~6.4 KB
            var parser = new HtmlParser();
            IDocument doc = parser.ParseDocument("<html><body><div id=\"big\">" + longContent + "</div></body></html>");
            IElement big = doc.All.First(e => e.Id == "big");
            string outer = big.OuterHtml;
            Assert.IsGreaterThan(ImportSnapshotBuilder.PreviewHtmlMaxChars, outer.Length, "test setup: outer html must exceed the 4 KB bound");

            ParsedLSBElement se = new ParsedLSBElement
            {
                ElementOrder = 1,
                LSBElement = new FakePlainElement(),
                Generator = "",
                SourceElements = new[] { big },
            };
            (string text, string fingerprint) = MakeMarkedTextFor(se.LSBElement, "    #var(\"x\", \"y\")\r\n");

            ImportSnapshot snapshot = ImportSnapshotBuilder.Build(
                new[] { se }, text, OptionsSnapshot.Capture(BuildPinnedOptions(true)),
                "synthetic.html", "0000000000000000000000000000000000000000000000000000000000000000", 1,
                "main.xenon", "2.1.0.6-Debug", FixedTimestamp);

            Assert.HasCount(1, snapshot.Elements);
            SnapshotElement el = snapshot.Elements[0];
            Assert.AreEqual(ImportSnapshotBuilder.PreviewHtmlMaxChars, el.SourceHtml.PreviewHtml.Length,
                "the preview must be truncated to exactly the 4 KB bound (plan :376)");
            Assert.AreEqual(outer.Substring(0, ImportSnapshotBuilder.PreviewHtmlMaxChars), el.SourceHtml.PreviewHtml,
                "the preview must be the prefix of the source outer HTML");
            Assert.AreEqual(OptionsHasher.Sha256Hex(outer), el.SourceHtml.Sha256,
                "sourceHtml.sha256 must hash the FULL outer HTML, not the truncated preview");
            Assert.IsTrue(el.Fingerprint.StartsWith(fingerprint, StringComparison.Ordinal));
        }

        [TestMethod]
        public void Build_IsDeterministic()
        {
            // Pure function of its inputs: two builds from identical inputs serialize identically.
            FakeDownloadableElement element = new FakeDownloadableElement("Hymn_Test_0_1");
            ParsedLSBElement se = new ParsedLSBElement { ElementOrder = 1, LSBElement = element, Generator = "g" };
            (string text, _) = MakeMarkedTextFor(element, "    #var(\"x\", \"y\")\r\n");
            OptionsSnapshot options = OptionsSnapshot.Capture(BuildPinnedOptions(true));

            ImportSnapshot a = ImportSnapshotBuilder.Build(new[] { se }, text, options, "synthetic.html", "abc", 1, "main.xenon", "2.1.0.6-Debug", FixedTimestamp);
            ImportSnapshot b = ImportSnapshotBuilder.Build(new[] { se }, text, options, "synthetic.html", "abc", 1, "main.xenon", "2.1.0.6-Debug", FixedTimestamp);

            Assert.AreEqual(ImportSnapshotCodec.Serialize(a), ImportSnapshotCodec.Serialize(b),
                "ImportSnapshotBuilder.Build must be deterministic for identical inputs");
        }

        #endregion

        #region TrustySave round-trip (W2.4 exit gate)

        static string NewTestZipPath()
        {
            return Path.Combine(Path.GetTempPath(), "lsbimport_w24_tests_" + Guid.NewGuid().ToString("N"), "test.trusty.zip");
        }

        /// <summary>
        /// <see cref="Project"/> names its load temp dir with second-level precision
        /// (<c>tmpprojassets_newproj_yyyyMMddhhmmss</c>, Project.cs ctor) and
        /// <see cref="System.IO.Compression.ZipArchive.ExtractToDirectory"/> throws when a target file
        /// already exists, so two <c>OpenTrustily</c> calls within the same second collide. Clear the
        /// current-second dir first (and call <c>CleanupResources</c> in finally) to stay deterministic.
        /// </summary>
        static void ResetLoadTempDir()
        {
            string candidate = Path.Combine(Path.GetTempPath(), "tmpprojassets_newproj_" + DateTime.Now.ToString("yyyyMMddhhmmss"));
            if (Directory.Exists(candidate))
            {
                Directory.Delete(candidate, true);
            }
        }

        [TestMethod]
        public async Task Fixture1_Snapshot_RoundTripsThroughProjectAndTrustySave()
        {
            // W2.4 exit gate: the REAL fixture snapshot (not a hand-made sample) must survive
            // import → write → save → load → read intact, with the base text byte-for-byte.
            string zip = NewTestZipPath();
            Project loaded = null!;
            try
            {
                LSBParser parser = await RunPipeline("fixture1-full-service.html");
                ImportSnapshot snapshot = BuildSnapshotFor(parser, FixturePath("fixture1-full-service.html"), parser.LSBImportOptions);

                Project proj = new Project(false, false);
                proj.SourceCode = parser.XenonText;
                ImportSnapshotCodec.WriteToProject(proj, snapshot, parser.XenonText);

                await TrustySave.SaveTrustily(proj, zip, null, "2.1.0.6-Debug");

                ResetLoadTempDir();
                var (project, assetfilemap, assetdisplaynames, assetextensions, assetgroups) =
                    await TrustySave.OpenTrustily(new BuildVersion(2, 1, 0, 6, "Debug"), zip, null, null);
                loaded = project;

                // only the two reserved keys — no other zip entries may leak into ExtraMetadata
                Assert.HasCount(2, loaded.ExtraMetadata);
                Assert.IsTrue(loaded.ExtraMetadata.ContainsKey(ImportSnapshot.ExtraMetadataKeyJson));
                Assert.IsTrue(loaded.ExtraMetadata.ContainsKey(ImportSnapshot.ExtraMetadataKeyBase));

                ImportSnapshot back = ImportSnapshotCodec.ReadFromProject(loaded);
                Assert.AreEqual(parser.XenonText, back.BaseText, "the base text must round-trip byte-for-byte");
                Assert.AreEqual("LSBImport.xenon", back.TargetFile);
                Assert.AreEqual(FixedTimestamp, back.ImportedAtUtc);
                Assert.AreEqual(snapshot.SourceHtml.FileName, back.SourceHtml.FileName);
                Assert.AreEqual(snapshot.SourceHtml.Sha256, back.SourceHtml.Sha256);
                Assert.AreEqual(snapshot.Options.Sha256, back.Options.Sha256);
                Assert.HasCount(snapshot.Elements.Count, back.Elements);
                Assert.AreEqual(snapshot.Elements[0].Id, back.Elements[0].Id);
                Assert.AreEqual(snapshot.Elements[0].Fingerprint, back.Elements[0].Fingerprint);
                Assert.AreEqual(string.Join(";", snapshot.Elements[0].Assets), string.Join(";", back.Elements[0].Assets));
                Assert.AreEqual(snapshot.Elements[0].BaseChunk.LineCount, back.Elements[0].BaseChunk.LineCount);
                Assert.AreEqual(snapshot.Elements[0].BaseChunk.Sha256, back.Elements[0].BaseChunk.Sha256);
                Assert.HasCount(snapshot.Regions.Count, back.Regions);
                Assert.AreEqual(snapshot.Regions[0].Id, back.Regions[0].Id);
                Assert.AreEqual(snapshot.Regions[0].StartLine, back.Regions[0].StartLine);
                Assert.AreEqual(snapshot.Regions[0].EndLine, back.Regions[0].EndLine);
            }
            finally
            {
                loaded?.CleanupResources();
                string? dir = Path.GetDirectoryName(zip);
                if (dir != null && Directory.Exists(dir))
                {
                    Directory.Delete(dir, true);
                }
            }
        }

        #endregion
    }
}
