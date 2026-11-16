using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

using CommonVersionInfo;
using LutheRun.Parsers;
using LutheRun.ReImport;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace LutheRun.ReImport.Tests
{
    /// <summary>
    /// W1.3 smoke test (feature-implementation-plan.md §D1, W1.3): drives the full LSB parse
    /// pipeline over the committed HTML fixtures with a locked set of hermetic option pins and
    /// asserts the generated Xenon is (a) byte-for-byte identical to the committed goldens in
    /// both <c>EmitProvenance</c> modes, (b) well-formed against the plan §6.1 ABNF (via the
    /// tested W1.2 marker parser), (c) structurally the fine-grained chunk model (plan §D1),
    /// (d) a lossless parser round-trip (span slices reproduce the marked input exactly — the
    /// property the merge runner relies on to keep unmarked text verbatim, plan §7 R2), and
    /// (e) deterministic across runs.
    /// <para>
    /// This is the load-bearing gate for W1.1: it proves <c>EmitProvenance=false</c> reproduces
    /// the legacy bytes exactly (plan :427) and that the marker-emitting path produces a
    /// well-formed, parseable, deterministic superset of that same text.
    /// </para>
    /// <para>
    /// Hermetic pins (locked, see handoff.md W1.3): local-only, no themed/network paths.
    /// <see cref="LSBImportOptions.WrapConsecuitivePackages"/> is pinned false on top of the
    /// locked set: it is the master switch guarding BOTH the hymn open wrapper (needs
    /// <c>UsePIPHymns</c>) and the hymn close wrapper (needs only <c>FullPackageReadings</c>).
    /// With the locked <c>UsePIPHymns=false</c> the open wrapper is suppressed but the close
    /// wrapper still fires, producing unbalanced close wrappers that drive <c>indentDepth</c> to
    /// -1 and throw in <c>PadLeft</c> (pre-existing <c>Serviceifier.cs</c> latent bug, tracked
    /// in handoff.md). Disabling the master switch removes the whole wrapper machinery so hymns
    /// emit via the clean <c>XenonAutoGen_Simple</c> text path (no PIP, no network).
    /// </para>
    /// </summary>
    [TestClass]
    public class LSBImportSmokeTests
    {
        public TestContext TestContext { get; set; }

        [ClassInitialize]
        public static void InitializeClass(TestContext _)
        {
            // The Project/compile path dereferences Versioning.Version
            // (XenonLayoutManager.LoadDefaults, XenonLayoutManager.cs:299) — null in a bare test
            // host => NullReferenceException. Mirror production's 2.1.0.6-Debug (SlideCreater\version.json).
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

        /// <summary>Builds the locked hermetic option set for <paramref name="emitProvenance"/>.</summary>
        static LSBImportOptions BuildPinnedOptions(bool emitProvenance)
        {
            LSBImportOptions options = new LSBImportOptions();
            options.EmitProvenance = emitProvenance;

            // Locked hermetic pins (handoff.md W1.3): local-only, no themed/network paths.
            options.UsePIPHymns = false;
            options.ExpandSermonWithAutoShutdown = false;
            options.FlightPlanning = true;
            options.UseThemedHymns = false;
            options.UseThemedCreeds = false;
            options.OverrideRunWithSubPanelsToUseOnlineVersions = false;
            options.UseComplexReading = false;
            options.OnlyKnownCaptions = true;

            // Master switch guarding BOTH hymn open/close wrappers (see class doc).
            options.WrapConsecuitivePackages = false;
            return options;
        }

        /// <summary>
        /// Drives the production flow (<c>ParseHTML</c> → <c>Serviceify</c> → <c>CompileToXenon</c>)
        /// over one fixture and returns the parser. Guards against <c>ParseHTML</c>'s silent
        /// exception-swallowing by asserting a non-empty element list and non-empty output.
        /// </summary>
        async Task<LSBParser> RunPipeline(string fixtureName, bool emitProvenance)
        {
            LSBParser parser = new LSBParser();
            LSBImportOptions options = BuildPinnedOptions(emitProvenance);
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

        /// <summary>The full W1.3 assertion battery for one fixture + its two goldens.</summary>
        async Task SmokeTestFixture(string fixtureName, string markedGolden, string legacyGolden)
        {
            string marked = (await RunPipeline(fixtureName, true)).XenonText;
            string legacy = (await RunPipeline(fixtureName, false)).XenonText;

            // (a) Golden byte-exact — the authoritative contract (plan :427: EmitProvenance=false
            //     must reproduce the legacy bytes exactly; the marked golden is the W1.1 superset).
            string expectedMarked = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "ReImport", "Fixtures", markedGolden));
            string expectedLegacy = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "ReImport", "Fixtures", legacyGolden));
            Assert.AreEqual(expectedMarked, marked, $"{fixtureName}: marked output differs from golden {markedGolden}");
            Assert.AreEqual(expectedLegacy, legacy, $"{fixtureName}: legacy output differs from golden {legacyGolden}");

            // (b) Structural presence of the fine-grained chunk model (plan §D1): a system header,
            //     at least one element chunk, and at least one pilot sub-chunk.
            StringAssert.Contains(marked, "/// @lsb-import v1 id=\"sys:header\"");
            StringAssert.Contains(marked, "/// @lsb-import v1 id=\"el-");
            StringAssert.Contains(marked, "/// @lsb-import v1 id=\"sys:pilot-a\"");
            // ...and the legacy (unmarked) output must contain NO markers at all.
            Assert.IsFalse(marked.Substring(0, 1).Length > 0 && legacy.Contains("@lsb-import"),
                $"{fixtureName}: legacy (EmitProvenance=false) output must contain no provenance markers");

            // (c) Well-formed against plan §6.1 ABNF, verified by the tested W1.2 parser: no
            //     warnings, no malformed chunks, markers present, >=3 chunks (header+element+pilot),
            //     and every chunk marked (a fully generated service owns no unmarked regions).
            XenonMarkerParseResult parse = XenonMarkerParser.Parse(marked);
            Assert.IsTrue(parse.HasMarkers, $"{fixtureName}: expected provenance markers in the marked output");
            Assert.HasCount(0, parse.Warnings, $"{fixtureName}: expected no parse warnings. Got: {string.Join("; ", parse.Warnings)}");
            Assert.IsFalse(parse.AnyMalformed, $"{fixtureName}: marked output contains malformed chunks");
            Assert.IsGreaterThanOrEqualTo(3, parse.Chunks.Count, $"{fixtureName}: expected >=3 chunks (header + element + pilot), got {parse.Chunks.Count}");
            Assert.IsTrue(parse.Chunks.All(c => c.Marked), $"{fixtureName}: expected every chunk to be a marked import region");

            // (d) Lossless round-trip: concatenating the parser's span slices reproduces the
            //     marked input exactly, byte-for-byte. This is the property the merge runner relies
            //     on to preserve unmarked (user-owned) regions verbatim (plan §7 R2: "merge keeps
            //     unmarked text verbatim") — load-bearing for the re-import, not merely a parser
            //     detail.
            //     NOTE: the marked mode is a *different rendering* of the same chunk list than the
            //     legacy mode — WrapChunk trims each body's trailing newlines so the end marker
            //     sits on its own line — so the two modes are NOT byte-equal to each other. The
            //     byte-exactness contract (plan :427) is specifically about EmitProvenance=false,
            //     covered by (a) above.
            string reconstructed = string.Concat(parse.Spans.Select(s => s.Text));
            Assert.AreEqual(marked, reconstructed,
                $"{fixtureName}: parser span slices must reproduce the marked input exactly (round-trip)");

            // (e) Determinism: a second run is byte-identical in both modes.
            string marked2 = (await RunPipeline(fixtureName, true)).XenonText;
            string legacy2 = (await RunPipeline(fixtureName, false)).XenonText;
            Assert.AreEqual(marked, marked2, $"{fixtureName}: marked output is not deterministic across runs");
            Assert.AreEqual(legacy, legacy2, $"{fixtureName}: legacy output is not deterministic across runs");
        }

        #endregion

        #region tests

        [TestMethod]
        public async Task Fixture1_FullService_Smoke()
        {
            await SmokeTestFixture("fixture1-full-service.html", "fixture1-marked.xenon", "fixture1-legacy.xenon");
        }

        [TestMethod]
        public async Task Fixture2_VariantService_Smoke()
        {
            await SmokeTestFixture("fixture2-variant-service.html", "fixture2-marked.xenon", "fixture2-legacy.xenon");
        }

        [TestMethod]
        public async Task Fixture3_MinimalService_Smoke()
        {
            await SmokeTestFixture("fixture3-minimal-service.html", "fixture3-marked.xenon", "fixture3-legacy.xenon");
        }

        #endregion
    }
}
