using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

using CommonVersionInfo;
using Microsoft.VisualStudio.TestTools.UnitTesting;

using Xenon.AssetManagment;
using Xenon.Compiler;
using Xenon.SlideAssembly;

namespace LutheRun.ReImport.Tests
{
    /// <summary>
    /// W0.1 spike (feature-implementation-plan.md §D1, W0.1):
    /// proves that <c>/// @lsb-import v1</c> / <c>/// @lsb-import /v1</c> provenance markers are
    /// completely inert to the Xenon compiler — a marker-wrapped source compiles to the same
    /// slide set and the same diagnostic profile as the identical source without markers.
    ///
    /// This is the load-bearing gate for the re-import feature: if markers change compilation
    /// in any way, the chunk-diffing approach is unsound.
    ///
    /// Design notes (see plan §10 / W0.1):
    /// - Source text is assembled with <see cref="Environment.NewLine"/>: <c>StripComments</c>
    ///   resets single-line-comment state only on <c>Environment.NewLine</c> (Xenon\Compiler\Lexer.cs:185-266),
    ///   so LF-only text mis-strips comments on Windows.
    /// - Equivalence is asserted on the multiset of (ErrorName, Level) and the multiset of
    ///   <see cref="Slide.Hash"/>, NOT on message text: markers add lines, so line numbers and
    ///   token positions inside messages shift, while slide identity and diagnostic severity must not.
    /// - <c>success</c> is asserted absolutely (true) for both runs.
    /// - Marker attribute values avoid <c>/*</c> and <c>*/</c>: <c>StripComments</c> processes block
    ///   comments before single-line comments, so an unbalanced <c>/*</c> in a marker value would
    ///   swallow following real code (plan §D1 sanitization rule).
    /// </summary>
    [TestClass]
    public class LSBImportMarkerInertnessTests
    {
        [ClassInitialize]
        public static void InitializeClass(TestContext _)
        {
            // Production sets the app version once at startup (SlideCreater\MainWindow.xaml.cs:268).
            // The Project ctor calls XenonLayoutManager.LoadDefaults (Project.cs:107), which
            // dereferences Versioning.Version (XenonLayoutManager.cs:299) — null in a bare test
            // host => NullReferenceException before any compile work. Mirror production's
            // 2.1.0.6-Debug (SlideCreater\version.json).
            Xenon.Versioning.Versioning.SetVersion(new BuildVersion(2, 1, 0, 6, "Debug"));
        }

        #region test data

        /// <summary>
        /// Anchor lines shared by the plain and marked variants.
        /// </summary>
        const string VarLine = "    #var(\"customdraw.Layout\", \"Xenon.Core::SideBar-expanded\")";
        const string CustomdrawLine = "    #customdraw";
        const string ScopeCloseLine = "}";

        /// <summary>
        /// A LordsPrayer-style element in FINAL Xenon source form — exactly what
        /// <c>ExternalPrefab.XenonAutoGen</c> (LutheRun\Elements\ExternalPrefab.cs:76-101) produces from the
        /// blob LutheRun\PrefabBlobs\LordsPrayer.txt: the <c>$&gt;</c> indent placeholders become 4 spaces
        /// (indentSpace = 4, XenonGenerator.cs:217), <c>$SERVICETHEME$</c> becomes a concrete theme library
        /// name (here <c>Xenon.Core</c>, the default layout library, XenonLayoutManager.cs:116), and
        /// <c>$POSTSET$</c> is replaced by a postset string (here empty).
        /// <para>
        /// NOTE: the raw blob form is NOT valid Xenon — <c>$</c> is not a command-start token, so the
        /// compiler's inspect loop spins on it (Xenon\Compiler\AST\XenonASTExpression.cs:162) until the
        /// "Lexer Overflow" guard trips. Tests must use the emitted final form.
        /// </para>
        /// </summary>
        static readonly string[] PlainLines = new[]
        {
            "#scope(Lords Prayer)",
            "{",
            VarLine,
            CustomdrawLine,
            "    {",
            "        asset=(\"HCLogo-white\", \"fg\")",
            "        text={Lord's Prayer}",
            "        text(pretrim,trimat:`)=",
            "        {",
            "            `Our Father who art in heaven,",
            "            `     hallowed be Thy name,",
            "            `     Thy kingdom come,",
            "            `     Thy will be done on earth",
            "            `          as it is in heaven;",
            "            `     give us this day our daily bread;",
            "            `     and forgive us our trespasses",
            "            `          as we forgive those",
            "            `          who trespass against us;",
            "            `     and lead us not into temptation,",
            "            `     but deliver us from evil.",
            "            `For Thine is the kingdom",
            "            `     and the power and the glory",
            "            `     forever and ever. Amen.",
            "        }",
            "    }",
            ScopeCloseLine,
        };

        /// <summary>
        /// Splices <paramref name="insert"/> immediately before the first line equal to <paramref name="anchor"/>.
        /// </summary>
        static string[] InsertBefore(string[] lines, string anchor, params string[] insert)
        {
            int idx = Array.FindIndex(lines, l => l == anchor);
            if (idx < 0) throw new InvalidOperationException($"anchor line not found: {anchor}");
            string[] res = new string[lines.Length + insert.Length];
            Array.Copy(lines, 0, res, 0, idx);
            Array.Copy(insert, 0, res, idx, insert.Length);
            Array.Copy(lines, idx, res, idx + insert.Length, lines.Length - idx);
            return res;
        }

        /// <summary>
        /// Splices <paramref name="insert"/> immediately after the first line equal to <paramref name="anchor"/>.
        /// </summary>
        static string[] InsertAfter(string[] lines, string anchor, params string[] insert)
        {
            int idx = Array.FindIndex(lines, l => l == anchor);
            if (idx < 0) throw new InvalidOperationException($"anchor line not found: {anchor}");
            string[] res = new string[lines.Length + insert.Length];
            Array.Copy(lines, 0, res, 0, idx + 1);
            Array.Copy(insert, 0, res, idx + 1, insert.Length);
            Array.Copy(lines, idx + 1, res, idx + 1 + insert.Length, lines.Length - idx - 1);
            return res;
        }

        /// <summary>
        /// The seasonal-<c>#var</c> line wrapped in a system-region marker pair (plan §D1: <c>sys:seasonal</c>),
        /// and the customdraw element wrapped in an element marker pair. Markers carry the element's
        /// indentation, the way the generator's <c>IndentBlock</c> would give them.
        /// </summary>
        static readonly string[] MarkedLines_LordsPrayer =
            InsertBefore(
                InsertBefore(
                    InsertBefore(
                        InsertAfter(PlainLines, VarLine,
                            "    /// @lsb-import /v1 id=\"sys:seasonal\""),
                        VarLine,
                        "    /// @lsb-import v1 id=\"sys:seasonal\""),
                    CustomdrawLine,
                    "    /// @lsb-import v1 id=\"el-0001\" type=\"LSBElementLordsPrayer\" block=\"CUSTOMDRAW\" order=\"1\" inf=\"false\" src=\"a1b2c3d4e5f60718\" gen=\"LordsPrayerParser; (E) => E has <Text>\""),
                ScopeCloseLine,
                "    /// @lsb-import /v1 id=\"el-0001\"");

        /// <summary>
        /// The element marker pair from the plan §D1 example, with a special-character
        /// <c>gen</c> value (<c>;</c>, parentheses, <c>=&gt;</c>, angle brackets):
        /// <c>gen="HymnParser; (E) =&gt; E has &lt;Caption&gt;"</c>.
        /// </summary>
        static readonly string[] MarkedLines_SpecialCharGen =
            InsertBefore(
                InsertBefore(PlainLines, CustomdrawLine,
                    "    /// @lsb-import v1 id=\"el-0007\" type=\"LSBElementHymn\" block=\"HYMN\" order=\"12\" inf=\"false\" src=\"a1b2c3d4e5f60718\" gen=\"HymnParser; (E) => E has <Caption>\""),
                ScopeCloseLine,
                "    /// @lsb-import /v1 id=\"el-0007\"");

        /// <summary>
        /// The <c>MANUAL_UPDATE</c> boilerplate TrustySave emits during version upgrades
        /// (Xenon\SaveLoad\TrustySave.cs:422-424): a <c>///</c> line that the compiler's
        /// <c>XMLErrorGenerator</c> scans for and reports as a ManualIntervention message.
        /// </summary>
        static readonly string[] ManualUpdateBoilerplate = new[]
        {
            "/// </MANUAL_UPDATE name='compatibility upgrade'>",
            "// Project was upgraded: where the default render behaviour didn't premultiply slides with their key.",
            "// Remove the following line if the old default behaviour is unwanted.",
            "#set(\"global.rendermode.alpha\", \"legacy\")",
        };

        #endregion

        #region helpers

        static string JoinLines(IEnumerable<string> lines) => string.Join(Environment.NewLine, lines);

        static Project BuildProject(string source)
        {
            // new Project(false, false): sets SourceConfig (required by XenonCompiler.MultiCompile:165)
            // and skips InitializeDefaultAssets (file I/O). The no-arg Project() ctor does NOT set
            // SourceConfig, which would make MultiCompile soft-fail.
            var proj = new Project(false, false)
            {
                SourceCode = source,
            };

            // The LordsPrayer sample references the 'HCLogo-white' asset, which production
            // projects receive as a default asset (Documentation\SlideCreator\newdocs\Docs.Top.md:25).
            // Stub it in so the compile gate (Missing Asset => Error => success=false) is satisfied
            // without any file I/O or resource-manager dependency.
            //
            // NOTE: the Id must be a FIXED guid — Slide.Hash() serializes slide Data (which embeds
            // the asset's Id), so a random Guid.NewGuid() per run would make the plain and marked
            // runs hash differently even though the markers are inert (verified by dumping both
            // slide objects: everything else was byte-identical).
            proj.Assets.Add(new ProjectAsset
            {
                Id = new Guid("11111111-2222-3333-4444-555555555555"),
                Name = "HCLogo-white",
                Type = AssetType.Image,
                OriginalPath = "HCLogo-white.png",
                Extension = ".png",
                Group = "Xenon.Core",
            });

            return proj;
        }

        static async Task<(bool success, Project project, List<XenonCompilerMessage> messages)> CompileAsync(string source)
        {
            var service = new XenonBuildService();
            var (success, project) = await service.CompileProjectAsync(BuildProject(source));
            return (success, project, service.Messages.ToList());
        }

        /// <summary>
        /// Canonical signature of a slide set: multiset of content hashes (order-insensitive).
        /// <see cref="Slide.Hash"/> deliberately excludes slide <c>Number</c>, so this is a
        /// content identity comparison.
        /// </summary>
        static string SlideSignature(IList<Slide> slides)
            => string.Join("|", slides.Select(s => s.Hash()).OrderBy(x => x));

        /// <summary>
        /// Canonical signature of a diagnostic profile: multiset of (ErrorName, Level) pairs.
        /// Message text and token positions are intentionally excluded: markers add lines, so
        /// line numbers embedded in messages shift between the plain and marked runs.
        /// </summary>
        static string DiagnosticProfile(IEnumerable<XenonCompilerMessage> messages)
            => string.Join("|", messages
                .GroupBy(m => (m.ErrorName ?? string.Empty, m.Level))
                .OrderBy(g => g.Key.Item1, StringComparer.Ordinal)
                .ThenBy(g => g.Key.Item2)
                .Select(g => $"{g.Key.Item1}[{g.Key.Item2}]x{g.Count()}"));

        static string DescribeMessages(IEnumerable<XenonCompilerMessage> messages)
            => string.Join(" ; ", messages.Select(m => $"[{m.Level}] {m.ErrorName}: {m.ErrorMessage}"));

        /// <summary>
        /// The core W0.1 assertion: both runs succeed, produce the same number of slides,
        /// the same slide-content multiset, and the same diagnostic profile.
        /// </summary>
        static void AssertCompilesIdentically(
            (bool success, Project project, List<XenonCompilerMessage> messages) plain,
            (bool success, Project project, List<XenonCompilerMessage> messages) marked,
            string context)
        {
            Assert.IsTrue(plain.success, $"{context}: plain source must compile successfully. Messages: {DescribeMessages(plain.messages)}");
            Assert.IsTrue(marked.success, $"{context}: marker-wrapped source must compile successfully. Messages: {DescribeMessages(marked.messages)}");
            Assert.IsNotNull(plain.project, $"{context}: plain compile must return a project");
            Assert.IsNotNull(marked.project, $"{context}: marked compile must return a project");

            // guard against a vacuous pass (both runs "succeed" but generate nothing)
            Assert.IsNotEmpty(plain.project.Slides, $"{context}: expected at least one generated slide; got {plain.project.Slides.Count}");

            Assert.HasCount(plain.project.Slides.Count, marked.project.Slides, $"{context}: slide count must be identical");
            Assert.AreEqual(SlideSignature(plain.project.Slides), SlideSignature(marked.project.Slides), $"{context}: slide identity multiset must be identical");
            Assert.AreEqual(DiagnosticProfile(plain.messages), DiagnosticProfile(marked.messages), $"{context}: diagnostic profile must be identical");
        }

        #endregion

        #region tests

        [TestMethod]
        public async Task MarkerWrappedSource_CompilesIdentically_ToPlainSource()
        {
            var plain = await CompileAsync(JoinLines(PlainLines));
            var marked = await CompileAsync(JoinLines(MarkedLines_LordsPrayer));

            AssertCompilesIdentically(plain, marked, "LordsPrayer");
        }

        [TestMethod]
        public async Task Markers_DoNotAffect_ManualUpdateDetection()
        {
            string boilerplate = JoinLines(ManualUpdateBoilerplate) + Environment.NewLine;
            var plain = await CompileAsync(boilerplate + JoinLines(PlainLines));
            var marked = await CompileAsync(boilerplate + JoinLines(MarkedLines_LordsPrayer));

            AssertCompilesIdentically(plain, marked, "LordsPrayer+ManualUpdate");

            // the MANUAL_UPDATE line must still be detected (and detected identically) in both runs
            const string expectedName = "Manual Update Required for compatibility upgrade";
            int plainCount = plain.messages.Count(m => m.ErrorName == expectedName && m.Level == XenonCompilerMessageType.ManualIntervention);
            int markedCount = marked.messages.Count(m => m.ErrorName == expectedName && m.Level == XenonCompilerMessageType.ManualIntervention);
            Assert.AreEqual(1, plainCount, "plain run must report exactly one ManualIntervention message. Messages: " + DescribeMessages(plain.messages));
            Assert.AreEqual(plainCount, markedCount, "marked run must report the ManualIntervention message exactly as often as the plain run");
        }

        [TestMethod]
        public async Task SpecialCharAttributeValues_AreInert()
        {
            var plain = await CompileAsync(JoinLines(PlainLines));
            var marked = await CompileAsync(JoinLines(MarkedLines_SpecialCharGen));

            AssertCompilesIdentically(plain, marked, "SpecialCharGen");
        }

        #endregion
    }
}
