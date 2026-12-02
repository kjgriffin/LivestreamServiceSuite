using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Threading.Tasks;

using CommonVersionInfo;
using LutheRun.Generators;
using LutheRun.Parsers;
using LutheRun.ReImport;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace LutheRun.ReImport.Tests
{
    /// <summary>
    /// Round 6 — the re-import diff window's BASE|NEW source-HTML previews against a REAL service:
    /// the "Twenty-fifth Sunday after Pentecost" demo pair
    /// (<c>LutheRunTests\ReImport\Fixtures\reimport-demo</c> — base HTM + edited HTM + their
    /// <c>&lt;name&gt;_files</c> sidecars). The user's complaint: on a real re-import (source HTML
    /// changed) the BASE and NEW previews showed only the 4 KB-truncated stored preview for every
    /// element — hymns with images and long readings rendered cut off — and the changed hymn's
    /// "why did this change?" was read from two 4 KB previews.
    /// <para>
    /// The pair's real shape (census ground truth, <c>element-census.txt</c>): the edited service
    /// keeps most of the service but swaps opening hymn 915 for 509, edits hymn 671 and the
    /// Epistle reading, and drops the whole Eucharistic block (Sanctus, Agnus Dei, hymns 611/618,
    /// Nunc Dimittis, post-communion …). So the targets span every BASE/NEW-side outcome:
    /// REMOVED (915, Sanctus, 611, 618), GENERATED_UPDATED (671, Epistle), and ADDED (509).
    /// (Agnus Dei is dropped too but is decomposed into many small sub-elements — none carries the
    /// "Agnus Dei" title in its own markup — so Sanctus is the clean single-element REMOVED probe.)
    /// </para>
    /// <para>
    /// The report contract the diff UI binds to is pinned here, end to end over the real pair:
    /// <list type="bullet">
    /// <item><see cref="ElementDiff.BaseSourceHtml"/> — the FULL BASE markup for every element with
    /// a BASE side (paired or REMOVED), byte-equal to the snapshot's stored
    /// <c>FullHtml</c> — not the 4 KB <c>PreviewHtml</c> (the R5-1 regression: the stored-preview
    /// path returned the truncated preview for every element).</item>
    /// <item><see cref="ImportChunk.SourceHtml"/> — the FULL NEW markup for every element with a
    /// NEW side (paired or ADDED) — the untruncated twin of the 4 KB <c>SourceHtmlPreview</c>.</item>
    /// <item>Every changed/removed/added element carries
    /// <see cref="ThreeWayChunkDiffer.ReasonSourceChanged"/> — <c>ComputeReason</c> compares the
    /// full markup, not the two 4 KB previews (which misread long elements whose first 4 KB match).</item>
    /// </list>
    /// </para>
    /// <para>
    /// The BASE snapshot and the engine run are cached per class (the run loads ~20 MB of local
    /// assets — the expensive half). The suite has no <c>[Parallelize]</c>, so the tests run
    /// sequentially and share one build.
    /// </para>
    /// </summary>
    [TestClass]
    public class ReImportDiffPreviewTests
    {
        public TestContext TestContext { get; set; }

        /// <summary>The BASE demo service (the project's last import).</summary>
        const string BaseFileName =
            "LW-Twenty-fifth Sunday after Pentecost-Copy- KG Test _ Lutheran Service Builder.htm";

        /// <summary>The EDITED demo service (the re-import target — the user's real pair).</summary>
        const string EditedFileName =
            "Edit LW-Twenty-fifth Sunday after Pentecost-Copy- KG Test _ Lutheran Service Builder.htm";

        [ClassInitialize]
        public static void InitializeClass(TestContext _)
        {
            // The Project/compile path dereferences Versioning.Version (XenonLayoutManager.cs:299)
            // — null in a bare test host. Mirror production's 2.1.0.6-Debug.
            Xenon.Versioning.Versioning.SetVersion(new BuildVersion(2, 1, 0, 6, "Debug"));
        }

        #region Fixtures + the shared demo run

        static string FixturePath(string name)
        {
            string p = Path.Combine(AppContext.BaseDirectory, "ReImport", "Fixtures", "reimport-demo", name);
            Assert.IsTrue(File.Exists(p), $"fixture missing: {p}");
            return p;
        }

        static string Sha256Hex(byte[] bytes)
        {
            using (SHA256 sha = SHA256.Create())
            {
                return BitConverter.ToString(sha.ComputeHash(bytes)).Replace("-", "").ToLowerInvariant();
            }
        }

        /// <summary>
        /// The fixed hermetic option set (same pins as <c>LSBReImportEngineTests</c>):
        /// <c>UsePIPHymns = false</c> keeps the run offline (the hymn images come from the
        /// co-located <c>_files</c> folder — exactly the markup under test),
        /// <c>FlightPlanning = true</c> is the production default.
        /// </summary>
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

        /// <summary>The fixed import timestamp (the snapshot's <c>importedAtUtc</c> — display only).</summary>
        static readonly DateTimeOffset FixedTimestamp = new DateTimeOffset(2026, 11, 10, 12, 0, 0, TimeSpan.Zero);

        /// <summary>
        /// Builds the BASE snapshot the way the production wiring does, over an already-run parser —
        /// the engine's contract is a snapshot as read from the project (paired <c>BaseText</c>
        /// included; <c>LSBReImportEngineTests</c> <c>BuildSnapshot</c> mirrors this).
        /// </summary>
        static ImportSnapshot BuildSnapshot(LSBParser parser, string fixturePath, LSBImportOptions options)
        {
            byte[] htmlBytes = File.ReadAllBytes(fixturePath);
            ImportSnapshot snapshot = ImportSnapshotBuilder.Build(
                parser.ServiceElements,
                parser.EmissionChunks,
                parser.XenonText,
                OptionsSnapshot.Capture(options),
                Path.GetFileName(fixturePath),
                Sha256Hex(htmlBytes),
                htmlBytes.Length,
                "LSBImport.xenon",
                "2.1.0.6-Debug",
                FixedTimestamp);

            // Pair the BASE text the way the reader does — the engine's contract is a snapshot
            // as read from the project.
            snapshot.BaseText = parser.XenonText;
            return snapshot;
        }

        static Task<ImportSnapshot> _baseSnapshot;

        /// <summary>The BASE import's paired snapshot (the project state at last import) — built once.</summary>
        static Task<ImportSnapshot> BaseSnapshot()
        {
            if (_baseSnapshot == null)
            {
                _baseSnapshot = BuildBaseSnapshotAsync();
            }

            return _baseSnapshot;
        }

        static async Task<ImportSnapshot> BuildBaseSnapshotAsync()
        {
            string fixturePath = FixturePath(BaseFileName);
            LSBParser parser = new LSBParser();
            LSBImportOptions options = BuildPinnedOptions();
            parser.LSBImportOptions = options;
            await parser.ParseHTML(fixturePath);
            parser.Serviceify(options);
            parser.CompileToXenon();

            return BuildSnapshot(parser, fixturePath, options);
        }

        static Task<ReImportDiffReport> _report;

        /// <summary>
        /// The re-import run under test — the EDITED service against the BASE snapshot — run once.
        /// OURS = the BASE import's unmarked v2 pipeline output (the project as imported, no user edits):
        /// the differ's re-anchor resolves every tracked unit against it exactly as in production, so a
        /// removed element the user did not edit classifies REMOVED, not CONFLICT; current assets = none
        /// (the asset delta is out of scope here).
        /// </summary>
        static Task<ReImportDiffReport> Report()
        {
            if (_report == null)
            {
                _report = RunDemoAsync();
            }

            return _report;
        }

        static async Task<ReImportDiffReport> RunDemoAsync()
        {
            ImportSnapshot snapshot = await BaseSnapshot();
            OptionsSnapshot options = OptionsSnapshot.Capture(BuildPinnedOptions());
            return await new LSBReImportEngine().RunAsync(
                FixturePath(EditedFileName), snapshot.BaseText, null, options, snapshot);
        }

        #endregion

        #region Lookup + assertion helpers

        /// <summary>
        /// Finds the diff entry carrying <paramref name="caption"/> on the given side. The captions
        /// are verified unique within the demo service's markup (each appears exactly once in its
        /// HTM), so the <c>Contains</c> probe is safe.
        /// </summary>
        static ElementDiff FindEntry(ReImportDiffReport r, string caption, bool baseSide)
        {
            ElementDiff hit = null;
            foreach (ElementDiff d in r.Elements)
            {
                if (d == null)
                {
                    continue;
                }

                string hay = baseSide
                    ? d.BaseSourceHtml ?? ""
                    : (d.Chunk == null ? "" : d.Chunk.SourceHtml ?? "");
                if (hay.IndexOf(caption, StringComparison.Ordinal) >= 0)
                {
                    if (hit != null)
                    {
                        Assert.Fail($"caption '{caption}' matched more than one entry on the {(baseSide ? "BASE" : "NEW")} side: {Diagnose(r, caption, baseSide)}");
                    }

                    hit = d;
                }
            }

            Assert.IsNotNull(hit, $"no entry with '{caption}' on the {(baseSide ? "BASE" : "NEW")} side: {Diagnose(r, caption, baseSide)}");
            return hit;
        }

        /// <summary>Diagnostic: every entry's id + classification, flagging caption hits on the probed side.</summary>
        static string Diagnose(ReImportDiffReport r, string caption, bool baseSide)
        {
            var rows = new List<string>();
            foreach (ElementDiff d in r.Elements)
            {
                if (d == null)
                {
                    rows.Add("(null)");
                    continue;
                }

                string hay = baseSide
                    ? d.BaseSourceHtml ?? ""
                    : (d.Chunk == null ? "" : d.Chunk.SourceHtml ?? "");
                string flag = hay.IndexOf(caption, StringComparison.Ordinal) >= 0 ? " [hit]" : "";
                rows.Add($"({d.Chunk?.Id ?? "?"}/{d.Classification}{flag})");
            }

            return string.Join(" ", rows);
        }

        /// <summary>Finds the snapshot's element unit whose stored full markup carries <paramref name="caption"/> (unique per HTM).</summary>
        static TrackedUnit FindSnapshotElement(ImportSnapshot snapshot, string caption)
        {
            TrackedUnit hit = null;
            foreach (TrackedUnit u in snapshot.TrackedUnits)
            {
                if (u == null || u.Kind != TrackedUnit.KindElement)
                {
                    continue;
                }

                string hay = u.SourceHtml?.FullHtml ?? "";
                if (hay.IndexOf(caption, StringComparison.Ordinal) >= 0)
                {
                    if (hit != null)
                    {
                        Assert.Fail($"caption '{caption}' matched more than one snapshot element");
                    }

                    hit = u;
                }
            }

            Assert.IsNotNull(hit, $"no snapshot element with '{caption}'");
            return hit;
        }

        /// <summary>
        /// Pins one BASE-side target: the element's FULL source markup (not the 4 KB stored
        /// preview), byte-equal to the snapshot's <c>FullHtml</c>, at the census-pinned length.
        /// </summary>
        static void AssertFullBaseMarkup(ImportSnapshot snapshot, ElementDiff entry, string label, string caption, int baseLen)
        {
            string baseHtml = entry == null ? "" : entry.BaseSourceHtml ?? "";
            Assert.IsTrue(baseHtml.Length > 0, $"{label}: BaseSourceHtml must be non-empty (the BASE preview)");
            Assert.IsTrue(
                baseHtml.IndexOf(caption, StringComparison.Ordinal) >= 0,
                $"{label}: BaseSourceHtml must carry the element's markup");

            // The census length (UTF-8 bytes of the element markup, e.g. 17,876 for hymn 915) is
            // above the 4 KB truncation bound — so a preview truncated at the bound cannot carry
            // the whole element: the full-markup gate below is the regression check. (The census
            // byte count is not comparable to the UTF-16 char count, so no exact length pin.)
            if (baseLen > ImportSnapshotBuilder.PreviewHtmlMaxChars)
            {
                Assert.IsTrue(
                    baseHtml.Length > ImportSnapshotBuilder.PreviewHtmlMaxChars,
                    $"{label}: BASE preview cut off at the 4 KB bound (len={baseHtml.Length}) — the Round 6 regression");
            }

            // Byte-equal to the snapshot's stored full markup (the ground truth the UI binds to).
            TrackedUnit se = FindSnapshotElement(snapshot, caption);
            Assert.AreEqual(se.SourceHtml?.FullHtml ?? "", baseHtml, $"{label}: BaseSourceHtml must equal the snapshot's full markup");
        }

        /// <summary>
        /// Pins one NEW-side target: the element's FULL source markup (not the 4 KB
        /// <c>SourceHtmlPreview</c>), at the census-pinned length.
        /// </summary>
        static void AssertFullNewMarkup(ElementDiff entry, string label, string caption, int newLen)
        {
            string newHtml = entry?.Chunk?.SourceHtml ?? "";
            Assert.IsTrue(newHtml.Length > 0, $"{label}: Chunk.SourceHtml must be non-empty (the NEW preview)");
            Assert.IsTrue(
                newHtml.IndexOf(caption, StringComparison.Ordinal) >= 0,
                $"{label}: Chunk.SourceHtml must carry the element's markup");

            // The census length (UTF-8 bytes, e.g. 15,037 for hymn 509) is above the 4 KB
            // truncation bound — a preview truncated at the bound cannot carry the whole element.
            // (The census byte count is not comparable to the UTF-16 char count, so no exact pin.)
            if (newLen > ImportSnapshotBuilder.PreviewHtmlMaxChars)
            {
                Assert.IsTrue(
                    newHtml.Length > ImportSnapshotBuilder.PreviewHtmlMaxChars,
                    $"{label}: NEW preview cut off at the 4 KB bound (len={newHtml.Length}) — the Round 6 regression");
            }
        }

        #endregion

        #region Full BASE markup — the changed + removed elements (the Round 6 regression)

        [TestMethod]
        public async Task Run_DemoPair_BasePreviews_CarryFullSourceMarkup()
        {
            ReImportDiffReport r = await Report();
            ImportSnapshot snapshot = await BaseSnapshot();
            Assert.IsTrue(r.Result.Succeeded, string.Join(" | ", r.Result.Errors));
            Assert.IsTrue(
                r.SourceHtmlChanged,
                "the demo pair is a source-changed re-import — the BASE previews must come from the stored full markup");

            // The long elements — the ones the 4 KB stored preview cut off (hymns with images,
            // long readings), on every BASE-side outcome (paired or REMOVED):
            AssertFullBaseMarkup(
                snapshot, FindEntry(r, "915 Today Your Mercy Calls Us", true),
                "hymn 915 (REMOVED)", "915 Today Your Mercy Calls Us", 17876);
            AssertFullBaseMarkup(
                snapshot, FindEntry(r, "671 Sing with All the Saints in Glory", true),
                "hymn 671 (GENERATED_UPDATED)", "671 Sing with All the Saints in Glory", 21365);
            AssertFullBaseMarkup(
                snapshot, FindEntry(r, "Sanctus", true),
                "Sanctus (REMOVED)", "Sanctus", 4149);
            AssertFullBaseMarkup(
                snapshot, FindEntry(r, "611 Chief of Sinners Though I Be", true),
                "hymn 611 (REMOVED)", "611 Chief of Sinners Though I Be", 21277);
            AssertFullBaseMarkup(
                snapshot, FindEntry(r, "618 I Come, O Savior, to Thy Table", true),
                "hymn 618 (REMOVED)", "618 I Come, O Savior, to Thy Table", 18037);

            // A changed reading under the 4 KB bound — still full markup, byte-equal to the snapshot.
            AssertFullBaseMarkup(
                snapshot, FindEntry(r, "Epistle", true),
                "Epistle (GENERATED_UPDATED)", "Epistle", 2091);
        }

        #endregion

        #region Full NEW markup — the new + changed elements

        [TestMethod]
        public async Task Run_DemoPair_NewPreviews_CarryFullSourceMarkup()
        {
            ReImportDiffReport r = await Report();
            Assert.IsTrue(r.Result.Succeeded, string.Join(" | ", r.Result.Errors));

            // The replacement hymn (ADDED — new to the service) and the two changed elements — the
            // NEW-side markup is the FULL source outer HTML, not the 4 KB SourceHtmlPreview:
            AssertFullNewMarkup(
                FindEntry(r, "509 Christ Is Surely Coming", false),
                "hymn 509 (ADDED)", "509 Christ Is Surely Coming", 15037);
            AssertFullNewMarkup(
                FindEntry(r, "671 Sing with All the Saints in Glory", false),
                "hymn 671 (GENERATED_UPDATED)", "671 Sing with All the Saints in Glory", 22041);
            AssertFullNewMarkup(
                FindEntry(r, "Epistle", false),
                "Epistle (GENERATED_UPDATED)", "Epistle", 1504);
        }

        #endregion

        #region Multi-source element — the CopyTitle titlepage (the NEW-side first-only regression)

        [TestMethod]
        public async Task Run_DemoPair_Titlepage_NewMarkup_CarriesAllThreeSources()
        {
            ReImportDiffReport r = await Report();
            Assert.IsTrue(r.Result.Succeeded, string.Join(" | ", r.Result.Errors));

            // The titlepage is the CopyTitle element (Serviceifier.cs:420): ONE element
            // consolidating three source DOM nodes — the date caption, the occasion caption and
            // the <acknowledgments> block — with no parent source element. The acknowledgments
            // text is unique to it (the end page reuses only the two captions, Serviceifier.cs:436),
            // so it identifies the titlepage on both sides.
            ElementDiff tp = FindEntry(r, "Unless otherwise indicated", false);

            // The NEW-side captured markup (Chunk.SourceHtml) must carry ALL three source blocks.
            // The diff window's FullNewHtml renders exactly this string, so the NEW column shows
            // the whole titlepage — matching the BASE column. Before the fix it rendered
            // chunk.Source.OuterHtml, which for this element is only the FIRST block (the date
            // caption): the user's "the base is correct, showing them all, but the new only shows
            // the first".
            string newHtml = tp.Chunk?.SourceHtml ?? "";
            Assert.IsTrue(
                newHtml.IndexOf("15 November 2026", StringComparison.Ordinal) >= 0,
                "NEW markup must carry the date caption (1st source)");
            Assert.IsTrue(
                newHtml.IndexOf("25th Sunday after Pentecost", StringComparison.Ordinal) >= 0,
                "NEW markup must carry the occasion caption (2nd source)");
            Assert.IsTrue(
                newHtml.IndexOf("Unless otherwise indicated", StringComparison.Ordinal) >= 0,
                "NEW markup must carry the acknowledgments (3rd source — the block the old render dropped)");

            // The asymmetry that made the old render wrong: chunk.Source is a single DOM node
            // (the first source), so its OuterHtml has the date caption but NOT the
            // acknowledgments. (FullNewHtml now prefers SourceHtml; this pins the data shape it
            // relies on — chunk.Source alone is first-only for a multi-source element.)
            Assert.IsNotNull(tp.Chunk.Source, "the titlepage chunk must be bridged to its first source node");
            string firstOnly = tp.Chunk.Source.OuterHtml;
            Assert.IsTrue(
                firstOnly.IndexOf("15 November 2026", StringComparison.Ordinal) >= 0,
                "chunk.Source is the FIRST source node (the date caption)");
            Assert.IsTrue(
                firstOnly.IndexOf("Unless otherwise indicated", StringComparison.Ordinal) < 0,
                "chunk.Source.OuterHtml lacks the acknowledgments — rendering it (the pre-fix bug) showed only the first block");

            // The BASE side (the stored snapshot markup) carries all three too — the user's
            // "the base is correct, showing them all": both columns must show the whole titlepage.
            string baseHtml = tp.BaseSourceHtml ?? "";
            Assert.IsTrue(baseHtml.Length > 0, "BASE markup must be non-empty for the titlepage");
            Assert.IsTrue(
                baseHtml.IndexOf("15 November 2026", StringComparison.Ordinal) >= 0,
                "BASE markup must carry the date caption");
            Assert.IsTrue(
                baseHtml.IndexOf("25th Sunday after Pentecost", StringComparison.Ordinal) >= 0,
                "BASE markup must carry the occasion caption");
            Assert.IsTrue(
                baseHtml.IndexOf("Unless otherwise indicated", StringComparison.Ordinal) >= 0,
                "BASE markup must carry the acknowledgments");
        }

        #endregion

        #region Classification + reason — the changed elements are source changes

        [TestMethod]
        public async Task Run_DemoPair_ChangedElements_CarrySourceChangedReason()
        {
            ReImportDiffReport r = await Report();
            Assert.IsTrue(r.Result.Succeeded, string.Join(" | ", r.Result.Errors));
            Assert.AreEqual(
                0, r.OptionsChangedCount,
                "the demo run uses the same pinned options as the BASE import — no options noise in the reasons");

            // The hymn swap (915 → 509): different hymns — different fingerprints and sub-threshold
            // text similarity, so the aligner resolves it as the old hymn REMOVED + the new one
            // ADDED, both a source change (not an options change):
            ElementDiff h915 = FindEntry(r, "915 Today Your Mercy Calls Us", true);
            Assert.AreEqual(ChunkClassification.REMOVED, h915.Classification, "hymn 915");
            Assert.AreEqual(ThreeWayChunkDiffer.ReasonSourceChanged, h915.ChangeReason, "hymn 915 (REMOVED)");

            ElementDiff h509 = FindEntry(r, "509 Christ Is Surely Coming", false);
            Assert.AreEqual(ChunkClassification.ADDED, h509.Classification, "hymn 509");
            Assert.AreEqual(ThreeWayChunkDiffer.ReasonSourceChanged, h509.ChangeReason, "hymn 509 (ADDED)");

            // The changed hymn + reading (paired in place): GENERATED_UPDATED on a source change.
            ElementDiff h671 = FindEntry(r, "671 Sing with All the Saints in Glory", true);
            Assert.AreEqual(ChunkClassification.GENERATED_UPDATED, h671.Classification, "hymn 671");
            Assert.AreEqual(ThreeWayChunkDiffer.ReasonSourceChanged, h671.ChangeReason, "hymn 671");

            ElementDiff epistle = FindEntry(r, "Epistle", true);
            Assert.AreEqual(ChunkClassification.GENERATED_UPDATED, epistle.Classification, "Epistle");
            Assert.AreEqual(ThreeWayChunkDiffer.ReasonSourceChanged, epistle.ChangeReason, "Epistle");

            // The removed elements (unedited in OURS) surface as REMOVED — a source change:
            ElementDiff sanctus = FindEntry(r, "Sanctus", true);
            Assert.AreEqual(ChunkClassification.REMOVED, sanctus.Classification, "Sanctus");
            Assert.AreEqual(ThreeWayChunkDiffer.ReasonSourceChanged, sanctus.ChangeReason, "Sanctus");

            ElementDiff h611 = FindEntry(r, "611 Chief of Sinners Though I Be", true);
            Assert.AreEqual(ChunkClassification.REMOVED, h611.Classification, "hymn 611");
            Assert.AreEqual(ThreeWayChunkDiffer.ReasonSourceChanged, h611.ChangeReason, "hymn 611");

            ElementDiff h618 = FindEntry(r, "618 I Come, O Savior, to Thy Table", true);
            Assert.AreEqual(ChunkClassification.REMOVED, h618.Classification, "hymn 618");
            Assert.AreEqual(ThreeWayChunkDiffer.ReasonSourceChanged, h618.ChangeReason, "hymn 618");
        }

        #endregion

        #region Benediction — the static element's caption (the Round 6.1 regression)

        /// <summary>
        /// The Benediction is a <c>static</c> element: its caption ("Benediction") lives in the
        /// parent <c>lsb-service-element</c> (<c>lsb-caption</c>), NOT in the inner content the
        /// parser exposes as <see cref="ParsedLSBElement.SourceElements"/>. The NEW-side preview
        /// renders the parent (<c>chunk.Source = se.ParentSourceElement ?? FirstSourceElement</c>),
        /// so it shows the caption. The BASE-side preview renders the snapshot's stored markup —
        /// and the Round 6.1 regression was that the capture (<c>ImportSnapshotBuilder.SourceOuterHtml</c>
        /// and <c>PipelineRunner.SourceOuterHtmlOf</c>) stored the inner content only, missing the
        /// caption. So the BASE preview lacked the caption the NEW preview showed. This test pins
        /// the fix: the stored markup (and hence the BASE preview) carries the FULL element —
        /// caption and blessing body — byte-equal to the snapshot.
        /// </summary>
        [TestMethod]
        public async Task Run_DemoPair_Benediction_BasePreview_CarriesCaption()
        {
            ReImportDiffReport r = await Report();
            ImportSnapshot snapshot = await BaseSnapshot();
            Assert.IsTrue(r.Result.Succeeded, string.Join(" | ", r.Result.Errors));
            Assert.IsTrue(
                r.SourceHtmlChanged,
                "the demo pair is a source-changed re-import — the BASE previews must come from the stored full markup");

            // The Benediction is kept by the edit (UNCHANGED), but the source FILE changed (hymns +
            // Epistle), so SourceHtmlChanged = true and its BASE preview comes from the snapshot's
            // stored markup — not the live DOM. Find it by the caption on the NEW side (which
            // carries it), then pin BOTH sides.
            ElementDiff benediction = FindEntry(r, "Benediction", false);
            Assert.AreEqual(
                ChunkClassification.UNCHANGED, benediction.Classification,
                "the Benediction is kept by the edit — UNCHANGED, not a source change");

            const string caption = "Benediction";
            const string blessing = "Lord bless you";

            // NEW side: the full element (caption + blessing body) — the live DOM the UI renders.
            string newHtml = benediction.Chunk?.SourceHtml ?? "";
            Assert.IsTrue(
                newHtml.IndexOf(caption, StringComparison.Ordinal) >= 0,
                "NEW: Chunk.SourceHtml must carry the Benediction caption");
            Assert.IsTrue(
                newHtml.IndexOf(blessing, StringComparison.Ordinal) >= 0,
                "NEW: Chunk.SourceHtml must carry the blessing body");

            // BASE side: the snapshot's stored markup — must ALSO carry the caption + blessing body.
            // This is the regression: without the ParentSourceElement preference, the stored markup
            // is the inner content only (no caption), so the BASE preview is missing the caption.
            string baseHtml = benediction.BaseSourceHtml ?? "";
            Assert.IsTrue(
                baseHtml.IndexOf(caption, StringComparison.Ordinal) >= 0,
                "BASE: BaseSourceHtml must carry the Benediction caption (the Round 6.1 regression)");
            Assert.IsTrue(
                baseHtml.IndexOf(blessing, StringComparison.Ordinal) >= 0,
                "BASE: BaseSourceHtml must carry the blessing body");

            // Byte-equal to the snapshot's stored full markup (the ground truth the UI binds to).
            TrackedUnit se = FindSnapshotElement(snapshot, caption);
            Assert.AreEqual(
                se.SourceHtml?.FullHtml ?? "", baseHtml,
                "Benediction: BaseSourceHtml must equal the snapshot's full markup");
        }

        #endregion
    }
}
