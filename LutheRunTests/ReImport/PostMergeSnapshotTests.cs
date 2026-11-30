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
    /// <c>elements[]</c>/<c>regions[]</c> are the merged text's own markers in document order,
    /// keyed by the marker's 16-hex <c>src</c> verbatim (the exact key the next run's
    /// <see cref="ChunkAligner"/> and <see cref="ThreeWayChunkDiffer"/> look up), with the G4
    /// degradation (empty element previews) and the run's header (source-HTML identity + options).</item>
    /// <item><b>Mixed markers</b> — the W4.1 composition (kept chunks keep BASE ids/src, adopted
    /// chunks keep THEIRS ids/src) is indexed as-is: each entry carries its own chunk's src, never
    /// a recomputed fingerprint.</item>
    /// <item><b>Assets</b> — <c>elements[].assets</c> is populated from the run's chunk lists by id,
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
    /// </summary>
    [TestClass]
    public class PostMergeSnapshotTests
    {
        // 16-hex source fingerprints (the marker's src identity — first 16 of the element sha1).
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

        /// <summary>A <c>sys:</c> region span, id-only — exactly as the generator emits it.</summary>
        static string Wrap(string id, string body)
        {
            return XenonMarkerWriter.WrapChunk(id, body);
        }

        /// <summary>
        /// An element chunk span with realistic markers (<c>type</c>/<c>src</c>/<c>gen</c> — the
        /// aligner's exact-identity key, plan §D2) — exactly as the generator emits it.
        /// </summary>
        static string El(string id, string src, string type, string body, string gen = null)
        {
            return XenonMarkerWriter.WrapChunk(id, body, type, null, 0, false, src, gen);
        }

        /// <summary>A successful W4.1 merge over the given text.</summary>
        static MergeResult MergeOf(string mergedText)
        {
            return new MergeResult { MergedText = mergedText, Succeeded = true };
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

        #region round-trip — the new BASE is the merged text, indexed by its own markers

        [TestMethod]
        public void Write_FullRun_SnapshotRoundTrips_VerbatimBase_Header_Elements_Regions()
        {
            var proj = BuildProject();

            // A realistic W4.1 composition: user text interleaved with sys: regions and elements.
            string merged = "User preamble\r\n"
                + Wrap("sys:header", "// preamble comment")
                + "middle user text\r\n"
                + El("el-1", SrcA, "Hymn", "hymn one", "GeneratorA")
                + Wrap("sys:pilot", "// pilot block")
                + El("el-2", SrcB, "Anthem", "anthem body\r\nsecond line");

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

            PostMergeSnapshotResult result = PostMergeSnapshot.Write(proj, MergeOf(merged), run, "LSBImport.xenon", "2.1.0.6");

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

            // Elements — the merged text's el-* chunks in document order, keyed by marker src.
            Assert.HasCount(2, s.Elements, "the two el-* chunks of the merged text are indexed");

            SnapshotElement e1 = s.Elements[0];
            Assert.AreEqual("el-1", e1.Id);
            Assert.AreEqual(SrcA, e1.Fingerprint,
                "the stored fingerprint is the marker's src verbatim — the exact key the next run's aligner (16-hex SourceFingerprint) and differ (first 16 chars, OrdinalIgnoreCase) look up (plan §D2)");
            Assert.AreEqual("Hymn", e1.Type);
            Assert.AreEqual(0, e1.ElementOrder);
            Assert.IsFalse(e1.AddedByInference);
            Assert.IsFalse(e1.FilteredFromOutput, "el-* chunks are by definition emitted");
            Assert.AreEqual("GeneratorA", e1.Generator);
            Assert.AreEqual("", e1.SourceHtml.Sha256, "G4 degradation: the element preview is not recoverable from the merged text");
            Assert.AreEqual("", e1.SourceHtml.PreviewHtml);
            Assert.AreEqual(1, e1.BaseChunk.LineCount);
            Assert.AreEqual(OptionsHasher.Sha256Hex("hymn one"), e1.BaseChunk.Sha256, "the base chunk's content identity is the body hash");

            SnapshotElement e2 = s.Elements[1];
            Assert.AreEqual("el-2", e2.Id);
            Assert.AreEqual(SrcB, e2.Fingerprint);
            Assert.AreEqual(2, e2.BaseChunk.LineCount, "a body with one internal newline is two lines");
            Assert.AreEqual(OptionsHasher.Sha256Hex("anthem body\r\nsecond line"), e2.BaseChunk.Sha256);

            // Regions — the merged text's sys:* chunks in document order, with the parse's spans.
            Assert.HasCount(2, s.Regions, "both sys:* chunks are indexed in document order");
            Assert.AreEqual("sys:header", s.Regions[0].Id);
            Assert.AreEqual("sys:pilot", s.Regions[1].Id);

            SnapshotRegion r = s.Regions[0];
            ImportChunk regionChunk = XenonMarkerParser.Parse(merged).Chunks.First(c => c.Id == "sys:header");
            Assert.AreEqual(regionChunk.LineStart, r.StartLine, "the region span is the parse's 1-based marker span");
            Assert.AreEqual(regionChunk.LineEnd, r.EndLine);
            Assert.AreEqual(OptionsHasher.Sha256Hex("// preamble comment"), r.Sha256);
        }

        [TestMethod]
        public void Write_MixedMarkerIds_StoresEachChunk_OwnSrc_NotRecomputed()
        {
            // THE mixed-marker case W4.6 exists for (W4.1 output): el-0001 was KEPT from the BASE
            // (kept markers: BASE id + BASE src); el-0009 was ADOPTED from the fresh run (fresh
            // markers: THEIRS id + THEIRS src). The engine has no ParsedLSBElement list to re-fingerprint
            // against — the index must be exactly the markers present in the merged text.
            var proj = BuildProject();
            string merged = El("el-0001", SrcA, "Hymn", "kept body")
                          + El("el-0009", SrcB, "Hymn", "adopted body");

            PostMergeSnapshotResult result = PostMergeSnapshot.Write(proj, MergeOf(merged), null, "main.xenon", "2.1.0.6");

            Assert.IsTrue(result.Succeeded, "a valid merge must snapshot. Errors: " + string.Join(" ; ", result.Errors));

            ImportSnapshot s = ReadBack(proj);
            Assert.HasCount(2, s.Elements);
            Assert.AreEqual("el-0001", s.Elements[0].Id);
            Assert.AreEqual(SrcA, s.Elements[0].Fingerprint, "the kept chunk keeps the BASE chunk's src — not a recomputed value");
            Assert.AreEqual("el-0009", s.Elements[1].Id);
            Assert.AreEqual(SrcB, s.Elements[1].Fingerprint, "the adopted chunk keeps the fresh run's src — not a recomputed value");
        }

        [TestMethod]
        public void Write_TextWithNoMarkers_StillWrites_VerbatimBase_EmptyIndex()
        {
            // A degenerate merge (user text only) still rebaselines: the text is the new BASE and
            // the index is simply empty.
            var proj = BuildProject();
            string merged = "just user text\r\nwith no markers at all";

            PostMergeSnapshotResult result = PostMergeSnapshot.Write(proj, MergeOf(merged), null, "main.xenon", "2.1.0.6");

            Assert.IsTrue(result.Succeeded, "a marker-free merge still rebaselines. Errors: " + string.Join(" ; ", result.Errors));

            ImportSnapshot s = ReadBack(proj);
            Assert.AreEqual(merged, s.BaseText);
            Assert.HasCount(0, s.Elements, "no el-* markers, no elements");
            Assert.HasCount(0, s.Regions, "no sys:* markers, no regions");
        }

        [TestMethod]
        public void Write_ChunkWithoutSrc_Warns_AndKeyedBy_IdOnly()
        {
            // A chunk whose marker lost its src (hand-built or corrupted) is still indexed — keyed
            // by id only — with a warning telling the UI why the fingerprint key is empty.
            var proj = BuildProject();
            string merged = XenonMarkerWriter.WrapChunk("el-1", "body", "Hymn", null, 0, false, null, null);

            PostMergeSnapshotResult result = PostMergeSnapshot.Write(proj, MergeOf(merged), null, "main.xenon", "2.1.0.6");

            Assert.IsTrue(result.Succeeded, "an id-only chunk must still index. Errors: " + string.Join(" ; ", result.Errors));
            Assert.IsTrue(result.Warnings.Any(w => w.Contains("el-1") && w.Contains("no src")),
                "the UI is told why the element's identity is id-only. Got: " + string.Join(" ; ", result.Warnings));

            ImportSnapshot s = ReadBack(proj);
            Assert.AreEqual("el-1", s.Elements[0].Id);
            Assert.AreEqual("", s.Elements[0].Fingerprint, "no src on the marker, no fingerprint key");
        }

        [TestMethod]
        public void Write_NullTargetFile_AppVersion_DefaultToEmpty()
        {
            var proj = BuildProject();

            PostMergeSnapshotResult result = PostMergeSnapshot.Write(proj, MergeOf(El("el-1", SrcA, "Hymn", "x")), null, null, null);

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
            string merged = El("el-1", SrcA, "Hymn", "body");

            PostMergeSnapshotResult result = PostMergeSnapshot.Write(proj, MergeOf(merged), null, "main.xenon", "2.1.0.6");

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
            Assert.HasCount(1, s.Elements, "the element index is unaffected by the degraded header");
        }

        [TestMethod]
        public void Write_RunWithoutOptions_SourcesHtmlPresent_OptionsEmpty()
        {
            var proj = BuildProject();
            string merged = El("el-1", SrcA, "Hymn", "body");

            var run = new ReImportResult
            {
                SourceHtmlFileName = "s.html",
                SourceHtmlSha256 = "abc123",
                SourceHtmlSizeBytes = 99,
            };

            PostMergeSnapshotResult result = PostMergeSnapshot.Write(proj, MergeOf(merged), run, "main.xenon", "2.1.0.6");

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

        #region assets — informational elements[].assets from the run's chunk lists

        [TestMethod]
        public void Write_Assets_PopulatedFromRun_By_Id_Then_By_Src()
        {
            var proj = BuildProject();

            // el-1 resolves by id (in the run's NewElements); el-2's id is NOT in the run's lists
            // but its src matches a BaseElements chunk (the alignment key); el-3 resolves by neither.
            string merged = El("el-1", SrcA, "Hymn", "a")
                          + El("el-2", SrcB, "Hymn", "b")
                          + El("el-3", SrcC, "Hymn", "c");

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

            PostMergeSnapshotResult result = PostMergeSnapshot.Write(proj, MergeOf(merged), run, "LSBImport.xenon", "2.1.0.6");

            Assert.IsTrue(result.Succeeded, "a valid merge must snapshot. Errors: " + string.Join(" ; ", result.Errors));

            ImportSnapshot s = ReadBack(proj);
            CollectionAssert.AreEqual(new[] { "Hymn_a.jpg" }, s.Elements[0].Assets.ToArray(), "el-1 resolves in the run by id");
            CollectionAssert.AreEqual(new[] { "Hymn_b.jpg", "Hymn_b2.jpg" }, s.Elements[1].Assets.ToArray(),
                "el-2's id is not in the run's lists — its 16-hex src (the alignment key) resolves it");
            Assert.HasCount(0, s.Elements[2].Assets, "el-3 resolves by neither id nor src — assets stay empty");
        }

        [TestMethod]
        public void Write_RunNull_AssetsStayEmpty()
        {
            var proj = BuildProject();
            string merged = El("el-1", SrcA, "Hymn", "a");

            PostMergeSnapshotResult result = PostMergeSnapshot.Write(proj, MergeOf(merged), null, "main.xenon", "2.1.0.6");

            Assert.IsTrue(result.Succeeded, "a missing run must not fail the write. Errors: " + string.Join(" ; ", result.Errors));

            ImportSnapshot s = ReadBack(proj);
            Assert.HasCount(0, s.Elements[0].Assets, "no run, no asset names to carry");
        }

        #endregion

        #region rebaseline — the snapshot is OVERWRITTEN (plan §10.1), other xtra/* untouched

        [TestMethod]
        public void Write_OverwritesPreviousSnapshot_NoMultiGeneration_OtherXtraUntouched()
        {
            var proj = BuildProject();

            // Seed a prior snapshot, as a previous merge would have left it.
            string oldMerged = El("el-0", "0011223344556677", "Hymn", "old body");
            ImportSnapshotCodec.WriteToProject(proj, new ImportSnapshot { TargetFile = "LSBImport.xenon" }, oldMerged);
            Assert.AreEqual(oldMerged, ReadBack(proj).BaseText, "test setup: the prior snapshot is readable");
            proj.ExtraMetadata["xtra/other-consumer.json"] = "opaque-bytes";

            string newMerged = El("el-1", SrcA, "Hymn", "new body");

            PostMergeSnapshotResult result = PostMergeSnapshot.Write(proj, MergeOf(newMerged), null, "LSBImport.xenon", "2.1.0.6");

            Assert.IsTrue(result.Succeeded, "the rebaseline write must succeed. Errors: " + string.Join(" ; ", result.Errors));

            ImportSnapshot s = ReadBack(proj);
            Assert.AreEqual(newMerged, s.BaseText, "the new BASE REPLACES the old one (plan §10.1 — overwrite, no history)");
            Assert.HasCount(1, s.Elements);
            Assert.AreEqual("el-1", s.Elements[0].Id, "the index reflects the new merge's markers");
            Assert.IsFalse(s.Elements.Any(e => e.Id == "el-0"), "no trace of the previous generation remains");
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

            PostMergeSnapshotResult result = PostMergeSnapshot.Write(proj, MergeOf(El("el-1", SrcA, "Hymn", "body")), null, "main.xenon", "2.1.0.6");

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

            PostMergeSnapshotResult result = PostMergeSnapshot.Write(proj, MergeOf(El("el-1", SrcA, "Hymn", "body")), null, "main.xenon", "2.1.0.6", importedAtUtc: fixedAt);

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
            string merged = El("el-1", SrcA, "Hymn", "hymn one");

            var merge = new MergeResult { MergedText = merged, Succeeded = true };
            merge.MergedFiles["main.xenon"] = merged; // the main entry is the BaseText, not an aux entry
            merge.MergedFiles[AuxA] = "p1\r\np2";
            merge.MergedFiles[AuxB] = "z1";

            PostMergeSnapshotResult result = PostMergeSnapshot.Write(proj, merge, null, "main.xenon", "2.1.0.6");

            Assert.IsTrue(result.Succeeded, "Errors: " + string.Join(" ; ", result.Errors));

            ImportSnapshot s = ReadBack(proj);
            CollectionAssert.AreEqual(new[] { AuxA, AuxB }, s.AuxFiles.Select(f => f.Name).ToArray(),
                "the applied aux files are indexed (name-sorted)");
            SnapshotAuxFile a = s.AuxFiles.Single(f => f.Name == AuxA);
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
            prior.AuxFiles.Add(new SnapshotAuxFile { Name = Gone, Sha256 = OptionsHasher.Sha256Hex("GONE"), LineCount = 1 });
            prior.AuxFiles.Add(new SnapshotAuxFile { Name = Kept, Sha256 = OptionsHasher.Sha256Hex("KEPT"), LineCount = 1 });
            ImportSnapshotCodec.WriteToProject(proj, prior, El("el-0", "0011223344556677", "Hymn", "old body"),
                new Dictionary<string, string> { [Gone] = "GONE", [Kept] = "KEPT" });

            // The merge applies only the main file and deletes Gone.
            string merged = El("el-1", SrcA, "Hymn", "new body");
            var merge = new MergeResult { MergedText = merged, Succeeded = true };
            merge.MergedFiles["main.xenon"] = merged;
            merge.DeletedFiles.Add(Gone);

            PostMergeSnapshotResult result = PostMergeSnapshot.Write(proj, merge, null, "main.xenon", "2.1.0.6");

            Assert.IsTrue(result.Succeeded, "Errors: " + string.Join(" ; ", result.Errors));

            ImportSnapshot s = ReadBack(proj);
            CollectionAssert.AreEqual(new[] { Kept }, s.AuxFiles.Select(f => f.Name).ToArray(),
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
            prior.AuxFiles.Add(new SnapshotAuxFile { Name = Aux, Sha256 = OptionsHasher.Sha256Hex("A OLD"), LineCount = 1 });
            ImportSnapshotCodec.WriteToProject(proj, prior, El("el-0", "0011223344556677", "Hymn", "old body"),
                new Dictionary<string, string> { [Aux] = "A OLD" });

            // The merge applies only the main file — the aux file is untouched by this merge.
            string merged = El("el-1", SrcA, "Hymn", "new body");
            var merge = new MergeResult { MergedText = merged, Succeeded = true };
            merge.MergedFiles["main.xenon"] = merged;

            PostMergeSnapshotResult result = PostMergeSnapshot.Write(proj, merge, null, "main.xenon", "2.1.0.6");

            Assert.IsTrue(result.Succeeded, "Errors: " + string.Join(" ; ", result.Errors));

            ImportSnapshot s = ReadBack(proj);
            CollectionAssert.AreEqual(new[] { Aux }, s.AuxFiles.Select(f => f.Name).ToArray(),
                "the untouched aux file is carried forward from the prior snapshot");
            Assert.AreEqual("A OLD", s.AuxFileContents[Aux], "its recorded BASE text survives verbatim");
        }

        [TestMethod]
        public void Write_SingleFileMerge_NoAuxEntries_RegressionGate()
        {
            // Regression gate: a single-file merge (MergedFiles carries only the main entry) writes no aux
            // index entries and no companion texts — exactly the pre-multi-file snapshot shape.
            var proj = BuildProject();
            string merged = El("el-1", SrcA, "Hymn", "body");

            var merge = new MergeResult { MergedText = merged, Succeeded = true };
            merge.MergedFiles["main.xenon"] = merged;

            PostMergeSnapshotResult result = PostMergeSnapshot.Write(proj, merge, null, "main.xenon", "2.1.0.6");

            Assert.IsTrue(result.Succeeded, "Errors: " + string.Join(" ; ", result.Errors));

            ImportSnapshot s = ReadBack(proj);
            Assert.HasCount(0, s.AuxFiles, "no aux files recorded for a single-file merge");
            Assert.HasCount(0, s.AuxFileContents, "no companion texts");
            Assert.IsFalse(proj.ExtraMetadata.Keys.Any(k => k.StartsWith(ImportSnapshot.ExtraMetadataKeyAuxPrefix, StringComparison.Ordinal)),
                "the project carries no xtra/lsbimport-aux/* companion keys. Got: " + string.Join(" ; ", proj.ExtraMetadata.Keys));
        }

        #endregion

        #region input guards — never throw, project untouched (the W4.3 backup stays the recovery path)

        [TestMethod]
        public void NullProject_FailsClean_NoThrow()
        {
            PostMergeSnapshotResult result = PostMergeSnapshot.Write(null, MergeOf(El("el-1", SrcA, "Hymn", "body")), null, "main.xenon", "2.1.0.6");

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
