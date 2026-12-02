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
    /// W1.3 smoke test (feature-implementation-plan.md §D1, W1.3; element-tracking-v2.plan.md G1):
    /// drives the full LSB parse pipeline over the committed HTML fixtures with a locked set of
    /// hermetic option pins and asserts the generated Xenon is (a) byte-for-byte identical to the
    /// committed legacy golden — the v2 default output carries no tracking markers (G1),
    /// (b) structurally the fine-grained emission chunk model (element-tracking-v2.plan.md §D1:
    /// header + element + pilot chunks), (c) consistent — the emitted text is exactly the verbatim
    /// concatenation of its emission chunk bodies, and (d) deterministic across runs.
    /// <para>
    /// This is the load-bearing G1 gate: it proves the v2 default output reproduces the legacy
    /// bytes exactly (plan :427), with unit boundaries carried by the emission chunk list rather
    /// than in-source markers.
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

        /// <summary>Builds the locked hermetic option set.</summary>
        static LSBImportOptions BuildPinnedOptions()
        {
            LSBImportOptions options = new LSBImportOptions();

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
        async Task<LSBParser> RunPipeline(string fixtureName)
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
            return parser;
        }

        /// <summary>The full v2 assertion battery for one fixture + its legacy golden.</summary>
        async Task SmokeTestFixture(string fixtureName, string legacyGolden)
        {
            LSBParser parser = await RunPipeline(fixtureName);
            string generated = parser.XenonText;

            // (a) G1 byte-exact — the authoritative contract: the v2 default output is unmarked and
            //     must reproduce the legacy golden exactly (element-tracking-v2.plan.md §D1/G1). The
            //     goldens are marker-free, so this also pins "no tracking markers anywhere".
            string expectedLegacy = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "ReImport", "Fixtures", legacyGolden));
            Assert.AreEqual(expectedLegacy, generated, $"{fixtureName}: output differs from the legacy golden {legacyGolden}");

            // (b) Structural presence of the fine-grained emission chunk model (§D1): a system
            //     header chunk, at least one element chunk, and at least one pilot sub-chunk.
            Assert.IsTrue(parser.EmissionChunks.Any(c => c.Id == "sys:header"), $"{fixtureName}: expected the sys:header chunk");
            Assert.IsTrue(parser.EmissionChunks.Any(c => (c.Id ?? "").StartsWith("el-", StringComparison.Ordinal)),
                $"{fixtureName}: expected at least one el- element chunk");
            Assert.IsTrue(parser.EmissionChunks.Any(c => (c.Id ?? "").StartsWith("sys:pilot-", StringComparison.Ordinal)),
                $"{fixtureName}: expected at least one sys:pilot- sub-chunk");

            // (c) Consistency gate (§D1): the emitted text is exactly the verbatim concatenation of
            //     its emission chunk bodies — the invariant every derived unit geometry is built on.
            string assembled = string.Concat(parser.EmissionChunks.Select(c => c.Content ?? ""));
            Assert.AreEqual(generated, assembled,
                $"{fixtureName}: emitted text must be the verbatim concatenation of its emission chunk bodies");

            // (d) Determinism: a second run is byte-identical.
            string generated2 = (await RunPipeline(fixtureName)).XenonText;
            Assert.AreEqual(generated, generated2, $"{fixtureName}: output is not deterministic across runs");
        }

        #endregion

        #region tests

        [TestMethod]
        public async Task Fixture1_FullService_Smoke()
        {
            await SmokeTestFixture("fixture1-full-service.html", "fixture1-legacy.xenon");
        }

        [TestMethod]
        public async Task Fixture2_VariantService_Smoke()
        {
            await SmokeTestFixture("fixture2-variant-service.html", "fixture2-legacy.xenon");
        }

        [TestMethod]
        public async Task Fixture3_MinimalService_Smoke()
        {
            await SmokeTestFixture("fixture3-minimal-service.html", "fixture3-legacy.xenon");
        }

        #endregion
    }
}
