using System;
using System.Collections.Generic;
using System.Linq;

using CommonVersionInfo;
using Microsoft.VisualStudio.TestTools.UnitTesting;

using LutheRun.ReImport;
using Xenon.SlideAssembly;

namespace LutheRun.ReImport.Tests
{
    /// <summary>
    /// W4.6 — <see cref="PostMergeSnapshot"/> (feature-implementation-plan.md §D6.5 step 5, work
    /// item row :476): the post-merge snapshot rewrite that rebaselines the project so the NEXT
    /// re-import diffs against THIS merge (plan §10.1 — the snapshot is overwritten each merge,
    /// no multi-generation history).
    /// <para>
    /// Coverage:
    /// <list type="bullet">
    /// <item><b>Round-trip</b> — a successful merge writes the two reserved <c>xtra/*</c> entries
    /// (mechanism A); read back, <c>BaseText</c> is the merged text verbatim (the new BASE), and
    /// <c>trackedUnits</c>' element/region units are the merge's construction record in document order,
    /// keyed by each unit's 16-hex <c>Fingerprint</c> verbatim (the exact key the next run's
    /// <see cref="ChunkAligner"/> and <see cref="ThreeWayChunkDiffer"/> look up), with the G4
    /// degradation (empty element previews) and the run's header (source-HTML identity + options).</item>
    /// <item><b>Mixed provenance</b> — the W4.1 composition (kept units keep BASE ids/src, adopted
    /// units keep THEIRS ids/src) is indexed as-is: each entry carries its own unit's src, never
    /// a recomputed fingerprint.</item>
    /// <item><b>Assets</b> — an element unit's <c>assets</c> is populated from the run's chunk lists by id,
    /// then by 16-hex <c>src</c> (the alignment key), else empty (informational only).</item>
    /// <item><b>Rebaseline</b> — a pre-existing snapshot is fully replaced (old base text and old
    /// element index gone); other namespaced <c>xtra/*</c> entries are untouched.</item>
    /// <item><b>Timestamp</b> — defaults to <c>UtcNow</c>; an explicit value round-trips.</item>
    /// <item><b>Input guards</b> — null project, null/failed merge, empty merged text all fail
    /// cleanly (populated <c>Errors</c>, never throw, project untouched — the W4.3 backup stays the
    /// recovery path); a null run degrades to an empty header with a warning, and the snapshot is
    /// still written.</item>
    /// </list>
    /// </para>
    /// <para>
    /// Schema v2 (element-tracking-v2.plan.md §D5/§D6): the merge's construction record
    /// (<see cref="MergeResult.Units"/>) is the source of truth for the new index — one element/region
    /// unit per recorded main-text unit, in document order, with the exact body line range in the
    /// unmarked merged text and sha256 of that slice. The fixtures supply that record over verbatim
    /// (unmarked) piece text, exactly as <c>MergeRunner.RecordUnitGeometry</c> does — the writer
    /// itself never re-parses.
    /// </para>
    /// </summary>
    [TestClass]
    public class PostMergeSnapshotTests
    {
        // 16-hex source fingerprints (the unit's src identity — first 16 of the element sha1).
        const string SrcA = "a1b2c3d4e5f60718";
        const string SrcB = "b2c3d4e5f607189a";
        const string SrcC = "c3d4e5f607189ab2";

        public TestContext TestContext { get; set; }

        [ClassInitialize]
        public static void InitializeClass(TestContext _)
        {
            // The Project ctor (Project.cs:117) calls XenonLayoutManager.LoadDefaults, which
            // dereferences Versioning.Version — null in a bare test host => NullReferenceException
            // before any write work. Mirror production's 2.1.0.6-Debug. Same pin as ProjectWriterTests.
            Xenon.Versioning.Versioning.SetVersion(new BuildVersion(2, 1, 0, 6, "Debug"));
        }

        #region helpers

        /// <summary>A live project, as the apply flow hands it in.</summary>
        static Project BuildProject()
        {
            return new Project(false, false)
            {
                SourceCode = "OLD MAIN TEXT",
            };
        }

        /// <summary>One fragment of the merged text — verbatim user text (<see cref="Piece.Record"/> null) or one tracked unit.</summary>
        class Piece
        {
            public string Text;
            public MergedUnitRecord Record;
        }

        /// <summary>A plain user-text fragment (no tracked unit).</summary>
        static Piece User(string text) => new Piece { Text = text };

        /// <summary>A <c>sys:</c> region unit — its verbatim body, exactly as the merge emits it.</summary>
        static Piece Wrap(string id, string body)
        {
            return new Piece
            {
                Text = body + "\r\n",
                Record = new MergedUnitRecord
                {
                    Id = id,
                    Kind = TrackedUnit.KindRegion,
                },
            };
        }

        /// <summary>
        /// An element unit with its identity (<c>src</c>/<c>type</c>/<c>gen</c> — the aligner's
        /// exact-identity key, plan §D2) and verbatim body. A null src yields an id-only record
        /// (the writer's "no src" warning case).
        /// </summary>
        static Piece El(string id, string src, string type, string body, string gen = null)
        {
            return new Piece
            {
                Text = body + "\r\n",
                Record = new MergedUnitRecord
                {
                    Id = id,
                    Kind = TrackedUnit.KindElement,
                    Fingerprint = src ?? "",
                    Type = type ?? "",
                    BlockType = "",
                    ElementOrder = 0,
                    AddedByInference = false,
                    Generator = gen ?? "",
                },
            };
        }

        /// <summary>The pieces' verbatim concatenation — the merged text.</summary>
        static string TextOf(IEnumerable<Piece> pieces) => string.Concat(pieces.Select(p => p.Text));

        /// <summary>
        /// A successful W4.1 merge over the given pieces — with its v2 construction record
        /// (<see cref="MergeResult.Units"/>) exactly as <c>MergeRunner.RecordUnitGeometry</c> would
        /// produce it: one record per unit piece in document order, carrying the exact body line
        /// range and sha256 of that slice. The post-merge writer never re-parses — it trusts this
        /// record — so the fixture must supply it.
        /// </summary>
        static MergeResult MergeOf(IEnumerable<Piece> pieces)
        {
            string mergedText = TextOf(pieces);
            var merge = new MergeResult { MergedText = mergedText, Succeeded = true };
            if (string.IsNullOrEmpty(mergedText))
            {
                return merge; // the empty-text guard in Write fires before Units is read
            }

            int line = 1;
            foreach (Piece p in pieces)
            {
                int n = LineGeometry.CountLines(p.Text);
                if (p.Record != null)
                {
                    p.Record.StartLine = line;
                    p.Record.EndLine = line + n - 1;
                    p.Record.LineCount = n;
                    p.Record.Sha256 = OptionsHasher.Sha256Hex(LineGeometry.Slice(mergedText, line, line + n - 1));
                    merge.Units.Add(p.Record);
                }

                line += n;
            }

            return merge;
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

        /// <summary>The whole-file auxfile units of a snapshot's unified tracking index (name-sorted by the writer).</summary>
        static List<TrackedUnit> AuxUnits(ImportSnapshot s)
        {
            return s.TrackedUnits.Where(u => u.Kind == TrackedUnit.KindAuxFile).ToList();
        }

        /// <summary>A whole-file auxfile unit for the given text (the §D1 convention: lines 1..lineCount, sha over the whole companion text).</summary>
        static TrackedUnit MakeAuxUnit(string name, string text)
        {
            text = text ?? "";
            int lineCount = LineGeometry.CountLines(text);
            return new TrackedUnit
            {
                Id = "aux:" + name,
                Kind = TrackedUnit.KindAuxFile,
                File = name,
                StartLine = 1,
                EndLine = lineCount, // empty file → inverted range (EndLine < StartLine), LineCount 0
                LineCount = lineCount,
                Sha256 = OptionsHasher.Sha256Hex(text),
            };
        }

        /// <summary>Reads the snapshot back through the real codec (mechanism A), asserting readability.</summary>
        static ImportSnapshot ReadBack(Project proj)
        {
            ImportSnapshot snapshot;
            string error;
            Assert.IsTrue(ImportSnapshotCodec.TryReadFromProject(proj, out snapshot, out error),
                "the project must carry a readable snapshot. Error: " + error);
            return snapshot;
        }

        #endregion

        #region round-trip — the new BASE is the merged text, indexed by its construction record

        [TestMethod]
        public void Write_FullRun_SnapshotRoundTrips_VerbatimBase_Header_Elements_Regions()
        {
            var proj = BuildProject();

            // A realistic W4.1 composition: user text interleaved with sys: regions and elements.
            var pieces = new List<Piece>
            {
                User("User preamble\r\n"),
                Wrap("sys:header", "// preamble comment"),
                User("middle user text\r\n"),
                El("el-1", SrcA, "Hymn", "hymn one", "GeneratorA"),
                Wrap("sys:pilot", "// pilot block"),
                El("el-2", SrcB, "Anthem", "anthem body\r\nsecond line"),
            };

            string merged = TextOf(pieces);

            var run = new ReImportResult
            {
                SourceHtmlFileName = "service.html",
                SourceHtmlSha256 = "0f1e2d3c4b5a69788796a5b4c3d2e1f0",
                SourceHtmlSizeBytes = 12345,
                OptionsSnapshot = new OptionsSnapshot
                {
                    Sha256 = "c0ffee",
                    Settings = new Dictionary<string, bool> { ["EnableHymns"] = true, ["EnableAnthem"] = false },
                },
            };

            PostMergeSnapshotResult result = PostMergeSnapshot.Write(proj, MergeOf(pieces), run, "LSBImport.xenon", "2.1.0.6");

            Assert.IsTrue(result.Succeeded, "a valid merge must snapshot. Errors: " + string.Join(" ; ", result.Errors));
            Assert.HasCount(0, result.Errors, "no errors expected. Got: " + string.Join(" ; ", result.Errors));
            Assert.HasCount(0, result.Warnings, "no warnings expected. Got: " + string.Join(" ; ", result.Warnings));

            // Mechanism A (plan §D3 / §10.7): both reserved entries are present in the project.
            Assert.IsTrue(proj.ExtraMetadata.ContainsKey(ImportSnapshot.ExtraMetadataKeyJson), "the xtra/lsbimport.json entry must exist");
            Assert.IsTrue(proj.ExtraMetadata.ContainsKey(ImportSnapshot.ExtraMetadataKeyBase), "the xtra/lsbimport-base.xenon entry must exist");

            ImportSnapshot s = ReadBack(proj);

            // THE W4.6 contract: the next re-import's BASE side is THIS merge's text, byte-exact.
            Assert.AreEqual(merged, s.BaseText, "the new BASE is the merged text verbatim (plan §D6.5 step 5)");

            // Header — the run's identity and options ride along for the next run's summary lines.
            Assert.AreEqual(ImportSnapshot.SchemaId, s.Schema);
            Assert.AreEqual(ImportSnapshot.CurrentFormatVersion, s.FormatVersion);
            Assert.AreEqual("LSBImport.xenon", s.TargetFile);
            Assert.AreEqual("2.1.0.6", s.AppVersion);
            Assert.AreEqual("service.html", s.SourceHtml.FileName);
            Assert.AreEqual("0f1e2d3c4b5a69788796a5b4c3d2e1f0", s.SourceHtml.Sha256);
            Assert.AreEqual(12345L, s.SourceHtml.SizeBytes);
            Assert.AreEqual("c0ffee", s.Options.Sha256);
            Assert.AreEqual(true, s.Options.Settings["EnableHymns"]);
            Assert.AreEqual(false, s.Options.Settings["EnableAnthem"]);

            // Elements — the construction record's el-* units in document order, keyed by 16-hex src.
            List<TrackedUnit> elements = ElementUnits(s);
            Assert.HasCount(2, elements, "the two el-* units of the construction record are indexed");

            TrackedUnit e1 = elements[0];
            Assert.AreEqual("el-1", e1.Id);
            Assert.AreEqual(SrcA, e1.Fingerprint,
                "the stored fingerprint is the unit's src verbatim — the exact key the next run's aligner (16-hex SourceFingerprint) and differ (first 16 chars, OrdinalIgnoreCase) look up (plan §D2)");
            Assert.AreEqual("Hymn", e1.Type);
            Assert.AreEqual(0, e1.ElementOrder);
            Assert.IsFalse(e1.AddedByInference);
            Assert.AreEqual("GeneratorA", e1.Generator);
            Assert.IsNotNull(e1.SourceHtml, "the element unit carries a (degraded) source-HTML shape");
            Assert.AreEqual("", e1.SourceHtml.Sha256, "G4 degradation: the element preview is not recoverable from the merged text");
            Assert.AreEqual("", e1.SourceHtml.PreviewHtml);
            Assert.AreEqual(1, e1.LineCount);
            Assert.AreEqual(OptionsHasher.Sha256Hex("hymn one\r\n"), e1.Sha256, "the unit's content identity is the sha of its exact body slice (terminator-including)");

            TrackedUnit e2 = elements[1];
            Assert.AreEqual("el-2", e2.Id);
            Assert.AreEqual(SrcB, e2.Fingerprint);
            Assert.AreEqual(2, e2.LineCount, "a body with one internal newline is two lines");
            Assert.AreEqual(OptionsHasher.Sha256Hex("anthem body\r\nsecond line\r\n"), e2.Sha256);

            // Regions — the construction record's sys:* units in document order.
            List<TrackedUnit> regions = RegionUnits(s);
            Assert.HasCount(2, regions, "both sys:* units are indexed in document order");
            Assert.AreEqual("sys:header", regions[0].Id);
            Assert.AreEqual("sys:pilot", regions[1].Id);

            TrackedUnit r = regions[0];
            Assert.AreEqual(2, r.StartLine, "the unit range is the body's exact lines in the unmarked merged text (v2 §D5)");
            Assert.AreEqual(2, r.EndLine);
            Assert.AreEqual(OptionsHasher.Sha256Hex("// preamble comment\r\n"), r.Sha256);
        }

        [TestMethod]
        public void Write_MixedProvenanceUnits_StoreEachUnit_OwnSrc_NotRecomputed()
        {
            // THE mixed-provenance case W4.6 exists for (W4.1 output): el-0001 was KEPT from the BASE
            // (kept unit: BASE id + BASE src); el-0009 was ADOPTED from the fresh run (fresh unit:
            // THEIRS id + THEIRS src). The engine has no ParsedLSBElement list to re-fingerprint
            // against — the index must be exactly the units present in the construction record.
            var proj = BuildProject();
            var pieces = new[]
            {
                El("el-0001", SrcA, "Hymn", "kept body"),
                El("el-0009", SrcB, "Hymn", "adopted body"),
            };

            PostMergeSnapshotResult result = PostMergeSnapshot.Write(proj, MergeOf(pieces), null, "main.xenon", "2.1.0.6");

            Assert.IsTrue(result.Succeeded, "a valid merge must snapshot. Errors: " + string.Join(" ; ", result.Errors));

            ImportSnapshot s = ReadBack(proj);
            List<TrackedUnit> elements = ElementUnits(s);
            Assert.HasCount(2, elements);
            Assert.AreEqual("el-0001", elements[0].Id);
            Assert.AreEqual(SrcA, elements[0].Fingerprint, "the kept chunk keeps the BASE chunk's src — not a recomputed value");
            Assert.AreEqual("el-0009", elements[1].Id);
            Assert.AreEqual(SrcB, elements[1].Fingerprint, "the adopted chunk keeps the fresh run's src — not a recomputed value");
        }

        [TestMethod]
        public void Write_UserTextOnly_StillWrites_VerbatimBase_EmptyIndex()
        {
            // A degenerate merge (user text only) still rebaselines: the text is the new BASE and
            // the index is simply empty.
            var proj = BuildProject();
            var pieces = new[] { User("just user text\r\nand nothing else") };

            PostMergeSnapshotResult result = PostMergeSnapshot.Write(proj, MergeOf(pieces), null, "main.xenon", "2.1.0.6");

            Assert.IsTrue(result.Succeeded, "a unit-free merge still rebaselines. Errors: " + string.Join(" ; ", result.Errors));

            ImportSnapshot s = ReadBack(proj);
            Assert.AreEqual(TextOf(pieces), s.BaseText);
            Assert.HasCount(0, ElementUnits(s), "no element units in the merged text");
            Assert.HasCount(0, RegionUnits(s), "no region units in the merged text");
        }

        [TestMethod]
        public void Write_ChunkWithoutSrc_Warns_AndKeyedBy_IdOnly()
        {
            // A unit whose record lost its src (hand-built or corrupted) is still indexed — keyed
            // by id only — with a warning telling the UI why the fingerprint key is empty.
            var proj = BuildProject();
            var pieces = new[] { El("el-1", null, "Hymn", "body") };

            PostMergeSnapshotResult result = PostMergeSnapshot.Write(proj, MergeOf(pieces), null, "main.xenon", "2.1.0.6");

            Assert.IsTrue(result.Succeeded, "an id-only chunk must still index. Errors: " + string.Join(" ; ", result.Errors));
            Assert.IsTrue(result.Warnings.Any(w => w.Contains("el-1") && w.Contains("no src")),
                "the UI is told why the element's identity is id-only. Got: " + string.Join(" ; ", result.Warnings));

            ImportSnapshot s = ReadBack(proj);
            List<TrackedUnit> elements = ElementUnits(s);
            Assert.AreEqual("el-1", elements[0].Id);
            Assert.AreEqual("", elements[0].Fingerprint, "no src on the record, no fingerprint key");
        }

        [TestMethod]
        public void Write_NullTargetFile_AppVersion_DefaultToEmpty()
        {
            var proj = BuildProject();

            PostMergeSnapshotResult result = PostMergeSnapshot.Write(proj, MergeOf(new[] { El("el-1", SrcA, "Hymn", "x") }), null, null, null);

            Assert.IsTrue(result.Succeeded, "null target/appVersion must not fail the write. Errors: " + string.Join(" ; ", result.Errors));

            ImportSnapshot s = ReadBack(proj);
            Assert.AreEqual("", s.TargetFile, "null target file degrades to empty");
            Assert.AreEqual("", s.AppVersion, "null app version degrades to empty");
        }

        #endregion

        #region header degradation — a missing run degrades the header, not the write

        [TestMethod]
        public void Write_RunNull_StillWrites_EmptyHeader_Warns()
        {
            var proj = BuildProject();
            var pieces = new[] { El("el-1", SrcA, "Hymn", "body") };
            string merged = TextOf(pieces);

            PostMergeSnapshotResult result = PostMergeSnapshot.Write(proj, MergeOf(pieces), null, "main.xenon", "2.1.0.6");

            Assert.IsTrue(result.Succeeded, "a missing run degrades the header, it must not block the write. Errors: " + string.Join(" ; ", result.Errors));
            Assert.HasCount(1, result.Warnings, "exactly one degradation note expected. Got: " + string.Join(" ; ", result.Warnings));
            Assert.IsTrue(result.Warnings[0].Contains("no run result"), "the warning names the missing run. Got: " + result.Warnings[0]);

            ImportSnapshot s = ReadBack(proj);
            Assert.AreEqual(merged, s.BaseText, "the text is still the new BASE");
            Assert.AreEqual("", s.SourceHtml.FileName, "sourceHtml is written empty");
            Assert.AreEqual("", s.SourceHtml.Sha256);
            Assert.AreEqual(0L, s.SourceHtml.SizeBytes);
            Assert.AreEqual("", s.Options.Sha256, "options is written empty");
            Assert.HasCount(0, s.Options.Settings);
            Assert.HasCount(1, ElementUnits(s), "the element index is unaffected by the degraded header");
        }

        [TestMethod]
        public void Write_RunWithoutOptions_SourcesHtmlPresent_OptionsEmpty()
        {
            var proj = BuildProject();
            var pieces = new[] { El("el-1", SrcA, "Hymn", "body") };

            var run = new ReImportResult
            {
                SourceHtmlFileName = "s.html",
                SourceHtmlSha256 = "abc123",
                SourceHtmlSizeBytes = 99,
            };

            PostMergeSnapshotResult result = PostMergeSnapshot.Write(proj, MergeOf(pieces), run, "main.xenon", "2.1.0.6");

            Assert.IsTrue(result.Succeeded, "a partial run must not fail the write. Errors: " + string.Join(" ; ", result.Errors));
            Assert.HasCount(0, result.Warnings, "no degradation note — the run was supplied. Got: " + string.Join(" ; ", result.Warnings));

            ImportSnapshot s = ReadBack(proj);
            Assert.AreEqual("s.html", s.SourceHtml.FileName, "the run's source-HTML identity is stored");
            Assert.AreEqual("abc123", s.SourceHtml.Sha256);
            Assert.AreEqual(99L, s.SourceHtml.SizeBytes);
            Assert.AreEqual("", s.Options.Sha256, "no options snapshot on the run, empty options stored");
            Assert.HasCount(0, s.Options.Settings);
        }

        #endregion

        #region assets — informational element-unit assets from the run's chunk lists

        [TestMethod]
        public void Write_Assets_PopulatedFromRun_By_Id_Then_By_Src()
        {
            var proj = BuildProject();

            // el-1 resolves by id (in the run's NewElements); el-2's id is NOT in the run's lists
            // but its src matches a BaseElements chunk (the alignment key); el-3 resolves by neither.
            var pieces = new[]
            {
                El("el-1", SrcA, "Hymn", "a"),
                El("el-2", SrcB, "Hymn", "b"),
                El("el-3", SrcC, "Hymn", "c"),
            };

            var run = new ReImportResult
            {
                NewElements = new List<ImportChunk>
                {
                    new ImportChunk { Id = "el-1", SourceFingerprint = SrcA, AssetNames = new List<string> { "Hymn_a.jpg" } },
                },
                BaseElements = new List<ImportChunk>
                {
                    new ImportChunk { Id = "el-77", SourceFingerprint = SrcB, AssetNames = new List<string> { "Hymn_b.jpg", "Hymn_b2.jpg" } },
                },
            };

            PostMergeSnapshotResult result = PostMergeSnapshot.Write(proj, MergeOf(pieces), run, "LSBImport.xenon", "2.1.0.6");

            Assert.IsTrue(result.Succeeded, "a valid merge must snapshot. Errors: " + string.Join(" ; ", result.Errors));

            ImportSnapshot s = ReadBack(proj);
            List<TrackedUnit> elements = ElementUnits(s);
            CollectionAssert.AreEqual(new[] { "Hymn_a.jpg" }, elements[0].Assets.ToArray(), "el-1 resolves in the run by id");
            CollectionAssert.AreEqual(new[] { "Hymn_b.jpg", "Hymn_b2.jpg" }, elements[1].Assets.ToArray(),
                "el-2's id is not in the run's lists — its 16-hex src (the alignment key) resolves it");
            Assert.HasCount(0, elements[2].Assets ?? new List<string>(), "el-3 resolves by neither id nor src — assets stay empty");
        }

        [TestMethod]
        public void Write_RunNull_AssetsStayEmpty()
        {
            var proj = BuildProject();
            var pieces = new[] { El("el-1", SrcA, "Hymn", "a") };

            PostMergeSnapshotResult result = PostMergeSnapshot.Write(proj, MergeOf(pieces), null, "main.xenon", "2.1.0.6");

            Assert.IsTrue(result.Succeeded, "a missing run must not fail the write. Errors: " + string.Join(" ; ", result.Errors));

            ImportSnapshot s = ReadBack(proj);
            List<TrackedUnit> elements = ElementUnits(s);
            Assert.HasCount(0, elements[0].Assets ?? new List<string>(), "no run, no asset names to carry");
        }

        #endregion

        #region rebaseline — the snapshot is OVERWRITTEN (plan §10.1), other xtra/* untouched

        [TestMethod]
        public void Write_OverwritesPreviousSnapshot_NoMultiGeneration_OtherXtraUntouched()
        {
            var proj = BuildProject();

            // Seed a prior snapshot, as a previous merge would have left it.
            string oldMerged = TextOf(new[] { El("el-0", "0011223344556677", "Hymn", "old body") });
            ImportSnapshotCodec.WriteToProject(proj, new ImportSnapshot { TargetFile = "LSBImport.xenon" }, oldMerged);
            Assert.AreEqual(oldMerged, ReadBack(proj).BaseText, "test setup: the prior snapshot is readable");
            proj.ExtraMetadata["xtra/other-consumer.json"] = "opaque-bytes";

            var pieces = new[] { El("el-1", SrcA, "Hymn", "new body") };
            string newMerged = TextOf(pieces);

            PostMergeSnapshotResult result = PostMergeSnapshot.Write(proj, MergeOf(pieces), null, "LSBImport.xenon", "2.1.0.6");

            Assert.IsTrue(result.Succeeded, "the rebaseline write must succeed. Errors: " + string.Join(" ; ", result.Errors));

            ImportSnapshot s = ReadBack(proj);
            List<TrackedUnit> elements = ElementUnits(s);
            Assert.AreEqual(newMerged, s.BaseText, "the new BASE REPLACES the old one (plan §10.1 — overwrite, no history)");
            Assert.HasCount(1, elements);
            Assert.AreEqual("el-1", elements[0].Id, "the index reflects the new merge's units");
            Assert.IsFalse(elements.Any(e => e.Id == "el-0"), "no trace of the previous generation remains");
            Assert.AreEqual("LSBImport.xenon", s.TargetFile, "the new header wins");
            Assert.AreEqual("opaque-bytes", proj.ExtraMetadata["xtra/other-consumer.json"],
                "other namespaced xtra/* entries (plan §D3) are left untouched");
        }

        #endregion

        #region timestamp

        [TestMethod]
        public void Write_NoTimestampPassed_DefaultsToUtcNow()
        {
            var proj = BuildProject();
            DateTimeOffset before = DateTimeOffset.UtcNow;

            PostMergeSnapshotResult result = PostMergeSnapshot.Write(proj, MergeOf(new[] { El("el-1", SrcA, "Hymn", "body") }), null, "main.xenon", "2.1.0.6");

            DateTimeOffset after = DateTimeOffset.UtcNow;

            Assert.IsTrue(result.Succeeded, "a valid merge must snapshot. Errors: " + string.Join(" ; ", result.Errors));

            ImportSnapshot s = ReadBack(proj);
            Assert.IsTrue(s.ImportedAtUtc >= before && s.ImportedAtUtc <= after,
                "the default timestamp is the merge time (now). Got: " + s.ImportedAtUtc);
            Assert.AreEqual(TimeSpan.Zero, s.ImportedAtUtc.Offset, "the default timestamp is UTC (DateTimeOffset.UtcNow)");
        }

        [TestMethod]
        public void Write_ExplicitTimestamp_PreservedRoundTrip()
        {
            var proj = BuildProject();
            DateTimeOffset fixedAt = new DateTimeOffset(2026, 11, 12, 8, 30, 0, TimeSpan.Zero);

            PostMergeSnapshotResult result = PostMergeSnapshot.Write(proj, MergeOf(new[] { El("el-1", SrcA, "Hymn", "body") }), null, "main.xenon", "2.1.0.6", importedAtUtc: fixedAt);

            Assert.IsTrue(result.Succeeded, "a valid merge must snapshot. Errors: " + string.Join(" ; ", result.Errors));
            Assert.AreEqual(fixedAt, ReadBack(proj).ImportedAtUtc, "the caller-supplied timestamp is stored verbatim");
        }

        #endregion

        #region aux files (reimport-multifile.plan.md D4/D6) — applied texts become the new BASE; deletions remove them

        [TestMethod]
        public void Write_AppliedAuxFiles_RecordedAsNewBaseEntries_WithCompanionTexts()
        {
            // D6: the aux texts this merge APPLIED are their new BASE — an index entry (name/sha/line
            // count) plus a companion xtra/lsbimport-aux/<name> text, both readable by the next run.
            const string AuxA = "LSBImport-Panels-A.xenon";
            const string AuxB = "Z-panels.xenon";

            var proj = BuildProject();
            var pieces = new[] { El("el-1", SrcA, "Hymn", "hymn one") };
            string merged = TextOf(pieces);

            var merge = MergeOf(pieces);
            merge.MergedFiles["main.xenon"] = merged; // the main entry is the BaseText, not an aux entry
            merge.MergedFiles[AuxA] = "p1\r\np2";
            merge.MergedFiles[AuxB] = "z1";

            PostMergeSnapshotResult result = PostMergeSnapshot.Write(proj, merge, null, "main.xenon", "2.1.0.6");

            Assert.IsTrue(result.Succeeded, "Errors: " + string.Join(" ; ", result.Errors));

            ImportSnapshot s = ReadBack(proj);
            List<TrackedUnit> auxUnits = AuxUnits(s);
            CollectionAssert.AreEqual(new[] { AuxA, AuxB }, auxUnits.Select(f => f.File).ToArray(),
                "the applied aux files are indexed (name-sorted)");
            TrackedUnit a = auxUnits.Single(f => f.File == AuxA);
            Assert.AreEqual(OptionsHasher.Sha256Hex("p1\r\np2"), a.Sha256, "the index entry carries the applied text's content identity");
            Assert.AreEqual(2, a.LineCount, "two lines (a trailing newline does not add an extra line)");

            // The companion texts round-trip verbatim — they ARE the next run's BASE-side aux texts.
            Assert.AreEqual("p1\r\np2", s.AuxFileContents[AuxA]);
            Assert.AreEqual("z1", s.AuxFileContents[AuxB]);
            Assert.IsTrue(proj.ExtraMetadata.ContainsKey(ImportSnapshot.ExtraMetadataKeyAuxPrefix + AuxA),
                "the companion entry is in the project's ExtraMetadata");
        }

        [TestMethod]
        public void Write_DeletedAuxFiles_RemovedFromIndexAndStaleCompanions()
        {
            // D6: an aux file the merge DELETED is removed from BOTH the index and the companion texts —
            // no stale BASE entry survives for a file that is gone from the project.
            const string Gone = "gone-panels.xenon";
            const string Kept = "kept-panels.xenon";

            var proj = BuildProject();

            // Seed a prior snapshot carrying two aux files (index + companions), as an earlier merge left it.
            var prior = new ImportSnapshot { TargetFile = "main.xenon" };
            prior.TrackedUnits.Add(MakeAuxUnit(Gone, "GONE"));
            prior.TrackedUnits.Add(MakeAuxUnit(Kept, "KEPT"));
            ImportSnapshotCodec.WriteToProject(proj, prior, TextOf(new[] { El("el-0", "0011223344556677", "Hymn", "old body") }),
                new Dictionary<string, string> { [Gone] = "GONE", [Kept] = "KEPT" });

            // The merge applies only the main file and deletes Gone.
            var pieces = new[] { El("el-1", SrcA, "Hymn", "new body") };
            string merged = TextOf(pieces);
            var merge = MergeOf(pieces);
            merge.MergedFiles["main.xenon"] = merged;
            merge.DeletedFiles.Add(Gone);

            PostMergeSnapshotResult result = PostMergeSnapshot.Write(proj, merge, null, "main.xenon", "2.1.0.6");

            Assert.IsTrue(result.Succeeded, "Errors: " + string.Join(" ; ", result.Errors));

            ImportSnapshot s = ReadBack(proj);
            CollectionAssert.AreEqual(new[] { Kept }, AuxUnits(s).Select(f => f.File).ToArray(),
                "the deleted file is out of the index; the untouched one survives");
            Assert.IsFalse(s.AuxFileContents.ContainsKey(Gone), "no companion text for a deleted file");
            Assert.AreEqual("KEPT", s.AuxFileContents[Kept], "the surviving aux BASE is carried forward verbatim");
            Assert.IsFalse(proj.ExtraMetadata.ContainsKey(ImportSnapshot.ExtraMetadataKeyAuxPrefix + Gone),
                "the stale companion entry is removed from the project (WriteToProject's authoritative set)");
        }

        [TestMethod]
        public void Write_AuxNotTouchedByMerge_CarriedForwardFromPriorSnapshot()
        {
            // D6 carry-forward: an aux file this merge neither applied nor deleted keeps its recorded
            // BASE — the post-merge project still carries it, so the next run diffs against the same text.
            const string Aux = "LSBImport-Panels.xenon";

            var proj = BuildProject();
            var prior = new ImportSnapshot { TargetFile = "main.xenon" };
            prior.TrackedUnits.Add(MakeAuxUnit(Aux, "A OLD"));
            ImportSnapshotCodec.WriteToProject(proj, prior, TextOf(new[] { El("el-0", "0011223344556677", "Hymn", "old body") }),
                new Dictionary<string, string> { [Aux] = "A OLD" });

            // The merge applies only the main file — the aux file is untouched by this merge.
            var pieces = new[] { El("el-1", SrcA, "Hymn", "new body") };
            string merged = TextOf(pieces);
            var merge = MergeOf(pieces);
            merge.MergedFiles["main.xenon"] = merged;

            PostMergeSnapshotResult result = PostMergeSnapshot.Write(proj, merge, null, "main.xenon", "2.1.0.6");

            Assert.IsTrue(result.Succeeded, "Errors: " + string.Join(" ; ", result.Errors));

            ImportSnapshot s = ReadBack(proj);
            CollectionAssert.AreEqual(new[] { Aux }, AuxUnits(s).Select(f => f.File).ToArray(),
                "the untouched aux file is carried forward from the prior snapshot");
            Assert.AreEqual("A OLD", s.AuxFileContents[Aux], "its recorded BASE text survives verbatim");
        }

        [TestMethod]
        public void Write_SingleFileMerge_NoAuxEntries_RegressionGate()
        {
            // Regression gate: a single-file merge (MergedFiles carries only the main entry) writes no aux
            // index entries and no companion texts — exactly the pre-multi-file snapshot shape.
            var proj = BuildProject();
            var pieces = new[] { El("el-1", SrcA, "Hymn", "body") };
            string merged = TextOf(pieces);

            var merge = MergeOf(pieces);
            merge.MergedFiles["main.xenon"] = merged;

            PostMergeSnapshotResult result = PostMergeSnapshot.Write(proj, merge, null, "main.xenon", "2.1.0.6");

            Assert.IsTrue(result.Succeeded, "Errors: " + string.Join(" ; ", result.Errors));

            ImportSnapshot s = ReadBack(proj);
            Assert.HasCount(0, AuxUnits(s), "no aux files recorded for a single-file merge");
            Assert.HasCount(0, s.AuxFileContents, "no companion texts");
            Assert.IsFalse(proj.ExtraMetadata.Keys.Any(k => k.StartsWith(ImportSnapshot.ExtraMetadataKeyAuxPrefix, StringComparison.Ordinal)),
                "the project carries no xtra/lsbimport-aux/* companion keys. Got: " + string.Join(" ; ", proj.ExtraMetadata.Keys));
        }

        #endregion

        #region input guards — never throw, project untouched (the W4.3 backup stays the recovery path)

        [TestMethod]
        public void NullProject_FailsClean_NoThrow()
        {
            PostMergeSnapshotResult result = PostMergeSnapshot.Write(null, MergeOf(new[] { El("el-1", SrcA, "Hymn", "body") }), null, "main.xenon", "2.1.0.6");

            Assert.IsFalse(result.Succeeded, "a null project must fail");
            Assert.HasCount(1, result.Errors, "exactly one error expected. Got: " + string.Join(" ; ", result.Errors));
            Assert.IsTrue(result.Errors[0].Contains("no project"), "the error names the missing project. Got: " + result.Errors[0]);
        }

        [TestMethod]
        public void NullMergeResult_FailsClean_NoThrow()
        {
            PostMergeSnapshotResult result = PostMergeSnapshot.Write(BuildProject(), null, null, "main.xenon", "2.1.0.6");

            Assert.IsFalse(result.Succeeded, "a null merge result must fail");
            Assert.HasCount(1, result.Errors, "exactly one error expected. Got: " + string.Join(" ; ", result.Errors));
            Assert.IsTrue(result.Errors[0].Contains("no merge result"), "the error names the missing merge. Got: " + result.Errors[0]);
        }

        [TestMethod]
        public void FailedMerge_FailsClean_MergeErrorsSurfaced_ProjectUntouched()
        {
            var proj = BuildProject();
            proj.ExtraMetadata = new Dictionary<string, string>(StringComparer.Ordinal) { ["keep-me"] = "v" };

            var merge = new MergeResult
            {
                Succeeded = false,
                Errors = new List<string> { "first", "second" },
            };

            PostMergeSnapshotResult result = PostMergeSnapshot.Write(proj, merge, null, "main.xenon", "2.1.0.6");

            Assert.IsFalse(result.Succeeded, "a failed merge must never be snapshot (the previous snapshot stays the BASE)");
            Assert.IsTrue(result.Errors.Any(e => e.Contains("merge did not succeed")),
                "the failure names the failed merge. Got: " + string.Join(" ; ", result.Errors));
            Assert.IsTrue(result.Errors.Any(e => e.Contains("merge error: first")), "the merge's own errors are surfaced. Got: " + string.Join(" ; ", result.Errors));
            Assert.IsTrue(result.Errors.Any(e => e.Contains("merge error: second")), "the merge's own errors are surfaced. Got: " + string.Join(" ; ", result.Errors));
            Assert.HasCount(1, proj.ExtraMetadata, "the project is untouched on failure");
            Assert.AreEqual("v", proj.ExtraMetadata["keep-me"]);
        }

        [TestMethod]
        [DataRow(null)]
        [DataRow("")]
        public void EmptyMergedText_FailsClean_NoWrite(string text)
        {
            var proj = BuildProject();
            var merge = new MergeResult { MergedText = text, Succeeded = true };

            PostMergeSnapshotResult result = PostMergeSnapshot.Write(proj, merge, null, "main.xenon", "2.1.0.6");

            Assert.IsFalse(result.Succeeded, "a merge with no text has no new BASE to snapshot");
            Assert.IsTrue(result.Errors.Any(e => e.Contains("produced no text")),
                "the error names the empty merge. Got: " + string.Join(" ; ", result.Errors));
            Assert.HasCount(0, proj.ExtraMetadata, "nothing was written");
        }

        #endregion
    }
}
