using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading.Tasks;

using CommonVersionInfo;
using LutheRun.Parsers;
using LutheRun.ReImport;
using Microsoft.VisualStudio.TestTools.UnitTesting;

using Xenon.SaveLoad;
using Xenon.SlideAssembly;

namespace LutheRun.ReImport.Tests
{
    /// <summary>
    /// W2.5 (feature-implementation-plan.md G6, plan :28; Phase 1 exit gate, plan :456; engine test row :418):
    /// <b>Idempotence</b> — re-importing the *same* HTML with the *same* options produces an empty diff
    /// (zero changes to adopt), and the Phase 1 exit gate — import → save → load → snapshot intact;
    /// re-run the pipeline → fingerprints match 100% on the fixture.
    /// <para>
    /// The diff engine (W3) compares BASE (the stored snapshot's text/index) against THEIRS (a fresh
    /// pipeline run). G6 holds at the snapshot level before W3 exists: two runs over the same fixture +
    /// options produce <i>byte-identical generated text</i> and <i>identical snapshots</i> (timestamp
    /// pinned), so every chunk will classify <c>UNCHANGED</i> and the options delta is empty.
    /// </para>
    /// <para>
    /// The hermetic option pins mirror <c>LSBImportSmokeTests</c>/<c>ImportSnapshotBuilderTests</c> (W1.3/W2.4).
    /// </para>
    /// </summary>
    [TestClass]
    public class IdempotenceG6Tests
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
        static string FixturePath(string name)
        {
            string p = Path.Combine(AppContext.BaseDirectory, "ReImport", "Fixtures", name);
            Assert.IsTrue(File.Exists(p), $"fixture missing: {p}");
            return p;
        }

        /// <summary>Builds the locked hermetic option set (same pins as <c>LSBImportSmokeTests</c>).</summary>
        static LSBImportOptions BuildPinnedOptions()
        {
            LSBImportOptions options = new LSBImportOptions();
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

        /// <summary>Drives the production flow over one fixture (fresh parser — the re-import run).</summary>
        static async Task<(LSBParser parser, string xenonText, OptionsSnapshot options)> RunPipeline(string fixtureName)
        {
            LSBParser parser = new LSBParser();
            LSBImportOptions options = BuildPinnedOptions();
            parser.LSBImportOptions = options;

            await parser.ParseHTML(FixturePath(fixtureName));
            parser.Serviceify(options);
            parser.CompileToXenon();

            Assert.IsTrue(parser.ServiceElements != null && parser.ServiceElements.Count > 0,
                $"{fixtureName}: parse produced no service elements (ParseHTML swallows exceptions)");
            Assert.IsFalse(string.IsNullOrEmpty(parser.XenonText),
                $"{fixtureName}: pipeline produced no xenon text");
            return (parser, parser.XenonText, OptionsSnapshot.Capture(options));
        }

        /// <summary>The fixed import timestamp (G6 compares snapshots; the timestamp must be identical).</summary>
        static readonly DateTimeOffset FixedTimestamp = new DateTimeOffset(2026, 11, 10, 12, 0, 0, TimeSpan.Zero);

        /// <summary>
        /// Builds the snapshot the way the production wiring (MainWindow <c>ClickImportService</c>) does —
        /// with the fixed timestamp so two builds over identical inputs are exactly comparable.
        /// </summary>
        static ImportSnapshot BuildSnapshot(LSBParser parser, string fixturePath, OptionsSnapshot options)
        {
            byte[] htmlBytes = File.ReadAllBytes(fixturePath);
            string sha = Sha256HexBytes(htmlBytes);
            return ImportSnapshotBuilder.Build(
                parser.ServiceElements,
                parser.EmissionChunks,
                parser.XenonText,
                options,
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

        /// <summary>The element units of a snapshot's unified tracking index.</summary>
        static List<TrackedUnit> ElementUnits(ImportSnapshot s)
        {
            return s.TrackedUnits.Where(u => u.Kind == TrackedUnit.KindElement).ToList();
        }

        /// <summary>The region units of a snapshot's unified tracking index.</summary>
        static List<TrackedUnit> RegionUnits(ImportSnapshot s)
        {
            return s.TrackedUnits.Where(u => u.Kind == TrackedUnit.KindRegion).ToList();
        }

        /// <summary>
        /// G6 core assertion: two snapshots over the same fixture + options are identical —
        /// zero changed elements, zero changed regions, empty options delta.
        /// </summary>
        static void AssertEmptyDiff(string fixtureName, ImportSnapshot baseSide, ImportSnapshot theirs)
        {
            // options axis: same hash AND an empty per-setting delta (the W3 diff engine's optionsDelta is precomputed from this)
            Assert.AreEqual(baseSide.Options.Sha256, theirs.Options.Sha256,
                $"{fixtureName}: options.sha256 must be identical for the same options");

            // elements axis: same count, same order, same per-element identity + base content
            List<TrackedUnit> bElements = ElementUnits(baseSide);
            List<TrackedUnit> tElements = ElementUnits(theirs);
            Assert.HasCount(bElements.Count, tElements,
                $"{fixtureName}: element count must not change on re-import (G6)");
            for (int i = 0; i < bElements.Count; i++)
            {
                TrackedUnit b = bElements[i];
                TrackedUnit t = tElements[i];

                Assert.AreEqual(b.Id, t.Id, $"{fixtureName}: elements[{i}].id must be identical (G6)");
                Assert.AreEqual(b.Fingerprint, t.Fingerprint,
                    $"{fixtureName}: elements[{i}].fingerprint must be identical (G6: fingerprint stability)");
                Assert.AreEqual(b.Type, t.Type, $"{fixtureName}: elements[{i}].type must be identical (G6)");
                Assert.AreEqual(b.BlockType, t.BlockType, $"{fixtureName}: elements[{i}].blockType must be identical (G6)");
                Assert.AreEqual(b.ElementOrder, t.ElementOrder, $"{fixtureName}: elements[{i}].elementOrder must be identical (G6)");
                Assert.AreEqual(b.AddedByInference, t.AddedByInference, $"{fixtureName}: elements[{i}].addedByInference must be identical (G6)");
                Assert.AreEqual(string.Join(";", b.Assets), string.Join(";", t.Assets),
                    $"{fixtureName}: elements[{i}].assets must be identical (G6)");
                Assert.AreEqual(b.LineCount, t.LineCount, $"{fixtureName}: elements[{i}].lineCount must be identical (G6)");
                Assert.AreEqual(b.Sha256, t.Sha256,
                    $"{fixtureName}: elements[{i}].sha256 must be identical — the chunk body did not change (G6)");
            }

            // regions axis: same count, same order, same spans + body hashes
            List<TrackedUnit> bRegions = RegionUnits(baseSide);
            List<TrackedUnit> tRegions = RegionUnits(theirs);
            Assert.HasCount(bRegions.Count, tRegions,
                $"{fixtureName}: region count must not change on re-import (G6)");
            for (int i = 0; i < bRegions.Count; i++)
            {
                TrackedUnit b = bRegions[i];
                TrackedUnit t = tRegions[i];

                Assert.AreEqual(b.Id, t.Id, $"{fixtureName}: regions[{i}].id must be identical (G6)");
                Assert.AreEqual(b.StartLine, t.StartLine, $"{fixtureName}: regions[{i}].startLine must be identical (G6)");
                Assert.AreEqual(b.EndLine, t.EndLine, $"{fixtureName}: regions[{i}].endLine must be identical (G6)");
                Assert.AreEqual(b.Sha256, t.Sha256,
                    $"{fixtureName}: regions[{i}].sha256 must be identical — the region body did not change (G6)");
            }
        }

        static string NewTestZipPath()
        {
            return Path.Combine(Path.GetTempPath(), "lsbimport_w25_tests_" + Guid.NewGuid().ToString("N"), "test.trusty.zip");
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

        #endregion

        #region G6 — same HTML + options → empty diff

        [TestMethod]
        [DataRow("fixture1-full-service.html")]
        [DataRow("fixture2-variant-service.html")]
        [DataRow("fixture3-minimal-service.html")]
        public async Task G6_SameHtmlAndOptions_ReImportProducesEmptyDiff(string fixtureName)
        {
            // BASE side: the first import (what the production wiring stores).
            string fixturePath = FixturePath(fixtureName);
            (LSBParser parser1, string text1, OptionsSnapshot options1) = await RunPipeline(fixtureName);
            ImportSnapshot baseSide = BuildSnapshot(parser1, fixturePath, options1);

            // THEIRS side: the re-import — a fresh parser, the SAME HTML, the SAME options (G6, plan :28).
            (LSBParser parser2, string text2, OptionsSnapshot options2) = await RunPipeline(fixtureName);
            ImportSnapshot theirs = BuildSnapshot(parser2, fixturePath, options2);

            // The generator is deterministic for a given fixture + options (smoke (e), W1.3):
            // the fresh run's text is byte-identical to the stored BASE text — the W3 diff engine will
            // therefore classify every chunk UNCHANGED (there is nothing to adopt, plan :28).
            Assert.AreEqual(text1, text2,
                $"{fixtureName}: re-import of the same HTML + options must regenerate byte-identical text (G6)");

            // The options delta is empty — the precomputed optionsDelta the UI would show has zero rows.
            OptionsDelta delta = OptionsHasher.Diff(options1, options2);
            Assert.IsFalse(delta.HasChanges,
                $"{fixtureName}: the options delta must be empty for identical options (G6): {string.Join("; ", delta.Changes.Select(c => c.Name))}");

            // The full snapshot identity (elements + regions + header) — zero changed rows.
            AssertEmptyDiff(fixtureName, baseSide, theirs);

            // And the serialized form — what actually round-trips through the project — is identical.
            Assert.AreEqual(ImportSnapshotCodec.Serialize(baseSide), ImportSnapshotCodec.Serialize(theirs),
                $"{fixtureName}: the stored snapshot and the re-import snapshot must serialize identically (G6)");
        }

        [TestMethod]
        [DataRow("fixture1-full-service.html")]
        [DataRow("fixture2-variant-service.html")]
        [DataRow("fixture3-minimal-service.html")]
        public async Task G6_V2Path_AllDefaultsMergeOfUnchangedProject_IsByteIdenticalToCurrent(string fixtureName)
        {
            // element-tracking-v2.plan.md §D5 idempotence argument through the v2 path: for an unchanged
            // project every unit resolves exact, there are no user-owned runs (every line is covered by a
            // unit body), and NEW document order == BASE order — so the all-default merge emits each
            // CURRENT-region slice verbatim in file order: byte-identical to CURRENT. This replaces the
            // old marker-based G6 suite (the merge no longer parses or re-wraps anything).
            string fixturePath = FixturePath(fixtureName);
            (LSBParser parser, string text, OptionsSnapshot options) = await RunPipeline(fixtureName);
            ImportSnapshot snapshot = BuildSnapshot(parser, fixturePath, options);
            // The codec pairs BaseText from its companion entry on read (plan §D3) — mirror that pairing here.
            snapshot.BaseText = text;

            // The run the production wiring hands the differ: BASE from the stored snapshot's units, NEW
            // from this run's emission chunks — both sides identical for an unchanged project.
            var run = new ReImportResult
            {
                BaseText = text,
                CurrentText = text, // the live project file is exactly the generated text (unchanged)
                NewText = text,
                BaseElements = PipelineRunner.BaseChunksFromSnapshot(snapshot),
                NewElements = PipelineRunner.NewChunksFromEmission(parser.EmissionChunks),
            };

            ReImportDiffReport report = ThreeWayChunkDiffer.Diff(run, snapshot);

            // The differ sees an unchanged project: every tracked entry UNCHANGED, zero user-owned runs.
            Assert.IsTrue(report.Elements.All(e => e != null && e.Classification == ChunkClassification.UNCHANGED),
                $"{fixtureName}: every entry must be UNCHANGED (G6 v2 path). Got: " +
                string.Join(" ; ", report.Elements.Where(e => e != null).Select(e => (e.Chunk?.Id ?? "?") + "=" + e.Classification)));
            Assert.AreEqual(0, report.UserOwnedCount, $"{fixtureName}: an unchanged project has no user-owned runs");

            MergeResult m = MergeRunner.Merge(report);
            Assert.IsTrue(m.Succeeded, string.Join("; ", m.Errors));
            Assert.AreEqual(text, m.MergedText,
                $"{fixtureName}: the all-default merge of an unchanged project must be byte-identical to CURRENT (G6)");
            Assert.HasCount(0, m.Warnings, $"{fixtureName}: the identity merge must not degrade anything");
        }

        #endregion

        #region Phase 1 exit gate — import → save → load → snapshot intact; re-run → fingerprints 100% match

        [TestMethod]
        public async Task G6_ExitGate_SaveLoadThenReimport_SnapshotIntact_AndFingerprintsMatch()
        {
            // Phase 1 exit gate (plan :456): import → save → load → snapshot intact; re-run the pipeline
            // → fingerprint matches 100% on the fixture.
            string fixtureName = "fixture1-full-service.html";
            string fixturePath = FixturePath(fixtureName);
            string zip = NewTestZipPath();
            Project loaded = null!;
            try
            {
                // 1. import
                (LSBParser parser1, _, OptionsSnapshot options1) = await RunPipeline(fixtureName);
                ImportSnapshot firstImport = BuildSnapshot(parser1, fixturePath, options1);
                Assert.IsNotEmpty(ElementUnits(firstImport), "test setup: the fixture must produce elements");

                // 2. save (Mechanism A: the snapshot goes into ExtraMetadata; the base text alongside)
                Project proj = new Project(false, false);
                proj.SourceCode = parser1.XenonText;
                ImportSnapshotCodec.WriteToProject(proj, firstImport, parser1.XenonText);
                await TrustySave.SaveTrustily(proj, zip, null, "2.1.0.6-Debug");

                // 3. load
                ResetLoadTempDir();
                var (project, _, _, _, _) = await TrustySave.OpenTrustily(new BuildVersion(2, 1, 0, 6, "Debug"), zip, null, null);
                loaded = project;
                ImportSnapshot reloaded = ImportSnapshotCodec.ReadFromProject(loaded);

                // 4. re-run the pipeline (the re-import)
                (LSBParser parser2, string text2, OptionsSnapshot options2) = await RunPipeline(fixtureName);
                ImportSnapshot reimport = BuildSnapshot(parser2, fixturePath, options2);

                // snapshot intact: the saved snapshot survives save → load exactly (full equality, not spot checks)
                Assert.AreEqual(ImportSnapshotCodec.Serialize(firstImport), ImportSnapshotCodec.Serialize(reloaded),
                    "the snapshot must survive save → load byte-for-byte (exit gate: snapshot intact)");
                Assert.AreEqual(parser1.XenonText, reloaded.BaseText, "the base text must survive save → load byte-for-byte");

                // re-run → the fresh run reproduces the BASE text exactly (the diff is empty)
                Assert.AreEqual(reloaded.BaseText, text2,
                    "the re-import must regenerate the stored base text byte-for-byte (exit gate → G6)");

                // fingerprint matches 100%: every reloaded element carries a full 40-hex §D2 fingerprint,
                // and the multiset of fingerprints equals the re-import's (nothing unjoined, nothing shifted)
                Assert.IsTrue(ElementUnits(reloaded).All(e => e.Fingerprint != null && e.Fingerprint.Length == 40),
                    "every reloaded element must carry a full 40-hex fingerprint (exit gate: fingerprints 100%)");
                Assert.AreEqual(
                    string.Join(";", ElementUnits(reloaded).Select(e => e.Fingerprint).OrderBy(f => f, StringComparer.Ordinal)),
                    string.Join(";", ElementUnits(reimport).Select(e => e.Fingerprint).OrderBy(f => f, StringComparer.Ordinal)),
                    "the reloaded fingerprints must match the re-import's fingerprints 100% (exit gate)");

                // and the whole diff is empty, as G6 requires
                AssertEmptyDiff("exitgate", reloaded, reimport);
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
