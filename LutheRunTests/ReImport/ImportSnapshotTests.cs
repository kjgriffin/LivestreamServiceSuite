using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

using CommonVersionInfo;
using LutheRun.Parsers;
using LutheRun.Parsers.DataModel;
using LutheRun.ReImport;
using Microsoft.VisualStudio.TestTools.UnitTesting;

using Xenon.SaveLoad;
using Xenon.SlideAssembly;

namespace LutheRun.ReImport.Tests
{
    /// <summary>
    /// W2.3 (feature-implementation-plan.md §D3, §6.2; work item W2.3): the import-snapshot writer/reader
    /// and its storage mechanism. The snapshot rides inside the <c>.trusty.zip</c> as the reserved
    /// <c>xtra/lsbimport.json</c> + <c>xtra/lsbimport-base.xenon</c> entries via
    /// <see cref="Project.ExtraMetadata"/> (mechanism A), which <c>TrustySave</c> round-trips explicitly.
    /// <para>
    /// Coverage: (a) the JSON codec shape (schema v1, camelCase, <c>BaseText</c> excluded) and the
    /// <c>formatVersion</c> gate (plan §6.2: readers refuse versions they don't implement);
    /// (b) base64 encode/decode pairing of the two reserved entries, including corrupt-input refusal;
    /// (c) the <see cref="Project"/> adapter (reserved keys written, foreign <c>xtra/*</c> keys preserved);
    /// (d) the W2.3 exit gate — save → load through <c>TrustySave</c> leaves the snapshot intact, and a
    /// project with no snapshot (pre-feature) still loads cleanly (R6).
    /// </para>
    /// </summary>
    [TestClass]
    public class ImportSnapshotTests
    {
        [ClassInitialize]
        public static void InitializeClass(TestContext _)
        {
            // The Project ctor calls XenonLayoutManager.LoadDefaults (Project.cs:117), which dereferences
            // Versioning.Version — null in a bare test host => NullReferenceException. Mirror production's
            // 2.1.0.6-Debug (SlideCreater\version.json), as LSBImportMarkerInertnessTests does.
            Xenon.Versioning.Versioning.SetVersion(new BuildVersion(2, 1, 0, 6, "Debug"));
        }

        #region test data

        /// <summary>A fully-populated v1 snapshot — the fixture every codec assertion reads from.</summary>
        static ImportSnapshot MakeSampleSnapshot()
        {
            return new ImportSnapshot
            {
                FormatVersion = ImportSnapshot.CurrentFormatVersion,
                Schema = ImportSnapshot.SchemaId,
                ImportedAtUtc = new DateTimeOffset(2026, 11, 10, 12, 30, 0, TimeSpan.Zero),
                AppVersion = "2.1.0.6-Debug",
                TargetFile = "LSBImport.xenon",
                SourceHtml = new SnapshotSourceHtml
                {
                    FileName = "2026-11-01 service.html",
                    Sha256 = new string('a', 64),
                    SizeBytes = 12345,
                },
                Options = new SnapshotOptions
                {
                    Sha256 = new string('b', 64),
                    Settings = new Dictionary<string, bool>
                    {
                        ["EmitProvenance"] = true,
                        ["UsePIPHymns"] = false,
                        ["OnlyKnownCaptions"] = true,
                    },
                },
                Elements = new List<SnapshotElement>
                {
                    new SnapshotElement
                    {
                        Id = "el-1a2b",
                        Fingerprint = "1a2b3c4d5e6f708192a3b4c5d6e7f8091a2b3c4d",
                        Type = "LSBElementHymn",
                        BlockType = "hymn",
                        ElementOrder = 1,
                        Generator = "XenonGenerator",
                        SourceHtml = new SnapshotElementSourceHtml
                        {
                            Sha256 = new string('c', 64),
                            PreviewHtml = "<div class=\"hymn\"><p>Verse 1</p></div>",
                        },
                        BaseChunk = new SnapshotElementBaseChunk
                        {
                            LineCount = 12,
                            Sha256 = new string('d', 64),
                        },
                        Assets = new List<string> { "hymn_bg.png", "logo.png" },
                    },
                    new SnapshotElement
                    {
                        Id = "el-9f8e",
                        Fingerprint = "9f8e7d6c5b4a32109876543210fedcba98765432",
                        Type = "LSBElementReading",
                        BlockType = "reading",
                        ElementOrder = 2,
                        AddedByInference = true,
                        Generator = "XenonGenerator",
                        SourceHtml = new SnapshotElementSourceHtml
                        {
                            Sha256 = new string('e', 64),
                            PreviewHtml = "<p>Reading…</p>",
                        },
                        BaseChunk = new SnapshotElementBaseChunk
                        {
                            LineCount = 4,
                            Sha256 = new string('f', 64),
                        },
                    },
                },
                Regions = new List<SnapshotRegion>
                {
                    new SnapshotRegion { Id = "sys:header", StartLine = 1, EndLine = 5, Sha256 = new string('0', 64) },
                    new SnapshotRegion { Id = "sys:seasonal", StartLine = 6, EndLine = 9, Sha256 = new string('9', 64) },
                },
            };
        }

        /// <summary>
        /// BASE-side text exercising the fidelity edge cases: CRLF line endings (the generator's output
        /// form), quotes, and non-ASCII characters — all must survive base64 round-trip exactly.
        /// </summary>
        static string MakeSampleBaseText()
        {
            return string.Join(Environment.NewLine, new[]
            {
                "/// @lsb-import v1",
                "/// @lsb-import v1 el-1a2b type=LSBElementHymn block=hymn order=1",
                "    #var(\"hymn.Title\", \"Amazing Grace\")",
                "/// @lsb-import /v1",
                "/// user edit: Café ☕ \"quotes\"",
            });
        }

        /// <summary>Encodes the sample snapshot + base text into the two reserved entries (the codec's public write path).</summary>
        static Dictionary<string, string> EncodeSample()
        {
            return ImportSnapshotCodec.Encode(MakeSampleSnapshot(), MakeSampleBaseText());
        }

        #endregion

        #region JSON codec (shape + formatVersion gate)

        [TestMethod]
        public void Serialize_ProducesV1Shape_WithSchemaAndCamelCaseFields()
        {
            string json = ImportSnapshotCodec.Serialize(MakeSampleSnapshot());

            Assert.Contains("\"$schema\": \"lsbimport/1\"", json);
            Assert.Contains("\"formatVersion\": 1", json);
            Assert.Contains("\"sourceHtml\"", json);
            Assert.Contains("\"elements\"", json);
            Assert.Contains("\"regions\"", json);
            Assert.Contains("\"baseChunk\"", json);
            Assert.Contains("\"previewHtml\"", json);
        }

        [TestMethod]
        public void Serialize_ExcludesBaseText_FromJson()
        {
            // BaseText lives in the companion xtra/lsbimport-base.xenon entry, never in the JSON index (plan §D3).
            string json = ImportSnapshotCodec.Serialize(MakeSampleSnapshot());

            Assert.DoesNotContain("BaseText", json);
        }

        [TestMethod]
        public void Deserialize_MissingFormatVersion_Refuses()
        {
            ImportSnapshotFormatException ex = Assert.Throws<ImportSnapshotFormatException>(
                () => ImportSnapshotCodec.Deserialize("{\"elements\": []}"));

            Assert.Contains("formatVersion", ex.Message);
        }

        [TestMethod]
        public void Deserialize_NonNumericFormatVersion_Refuses()
        {
            ImportSnapshotFormatException ex = Assert.Throws<ImportSnapshotFormatException>(
                () => ImportSnapshotCodec.Deserialize("{\"formatVersion\": \"1\"}"));

            Assert.Contains("formatVersion", ex.Message);
        }

        [TestMethod]
        public void Deserialize_UnsupportedFormatVersion_Refuses_WithBothVersionsInMessage()
        {
            ImportSnapshotFormatException ex = Assert.Throws<ImportSnapshotFormatException>(
                () => ImportSnapshotCodec.Deserialize("{\"formatVersion\": 2}"));

            Assert.Contains("2", ex.Message);
            Assert.Contains(ImportSnapshot.CurrentFormatVersion.ToString(), ex.Message);
        }

        [TestMethod]
        public void Deserialize_MalformedJson_Throws()
        {
            Assert.Throws<ImportSnapshotFormatException>(
                () => ImportSnapshotCodec.Deserialize("{ not json"));
        }

        [TestMethod]
        public void Deserialize_NonObjectJson_Throws()
        {
            Assert.Throws<ImportSnapshotFormatException>(
                () => ImportSnapshotCodec.Deserialize("[1, 2, 3]"));
        }

        [TestMethod]
        public void SerializeDeserialize_RoundTrips_AllFields()
        {
            ImportSnapshot sample = MakeSampleSnapshot();
            string json = ImportSnapshotCodec.Serialize(sample);
            ImportSnapshot back = ImportSnapshotCodec.Deserialize(json);

            Assert.AreEqual(sample.FormatVersion, back.FormatVersion);
            Assert.AreEqual(sample.Schema, back.Schema);
            Assert.AreEqual(sample.ImportedAtUtc, back.ImportedAtUtc);
            Assert.AreEqual(sample.AppVersion, back.AppVersion);
            Assert.AreEqual(sample.TargetFile, back.TargetFile);
            Assert.AreEqual(sample.SourceHtml.FileName, back.SourceHtml.FileName);
            Assert.AreEqual(sample.SourceHtml.Sha256, back.SourceHtml.Sha256);
            Assert.AreEqual(sample.SourceHtml.SizeBytes, back.SourceHtml.SizeBytes);
            Assert.AreEqual(sample.Options.Sha256, back.Options.Sha256);
            Assert.HasCount(sample.Options.Settings.Count, back.Options.Settings);
            Assert.IsTrue(back.Options.Settings["EmitProvenance"]);
            Assert.IsFalse(back.Options.Settings["UsePIPHymns"]);

            Assert.HasCount(sample.Elements.Count, back.Elements);
            for (int i = 0; i < sample.Elements.Count; i++)
            {
                Assert.AreEqual(sample.Elements[i].Id, back.Elements[i].Id);
                Assert.AreEqual(sample.Elements[i].Fingerprint, back.Elements[i].Fingerprint);
                Assert.AreEqual(sample.Elements[i].Type, back.Elements[i].Type);
                Assert.AreEqual(sample.Elements[i].ElementOrder, back.Elements[i].ElementOrder);
                Assert.AreEqual(sample.Elements[i].AddedByInference, back.Elements[i].AddedByInference);
                Assert.AreEqual(sample.Elements[i].SourceHtml.PreviewHtml, back.Elements[i].SourceHtml.PreviewHtml);
                Assert.AreEqual(sample.Elements[i].BaseChunk.LineCount, back.Elements[i].BaseChunk.LineCount);
                Assert.AreEqual(sample.Elements[i].BaseChunk.Sha256, back.Elements[i].BaseChunk.Sha256);
                CollectionAssert.AreEqual(sample.Elements[i].Assets.ToArray(), back.Elements[i].Assets.ToArray());
            }

            Assert.HasCount(sample.Regions.Count, back.Regions);
            for (int i = 0; i < sample.Regions.Count; i++)
            {
                Assert.AreEqual(sample.Regions[i].Id, back.Regions[i].Id);
                Assert.AreEqual(sample.Regions[i].StartLine, back.Regions[i].StartLine);
                Assert.AreEqual(sample.Regions[i].EndLine, back.Regions[i].EndLine);
                Assert.AreEqual(sample.Regions[i].Sha256, back.Regions[i].Sha256);
            }

            // BaseText is [JsonIgnore] — the JSON path never populates it; the pairing path does (tested below).
            Assert.AreEqual("", back.BaseText);
        }

        #endregion

        #region encode / decode (base64 pairing)

        [TestMethod]
        public void Encode_ProducesExactlyTheTwoReservedKeys()
        {
            Dictionary<string, string> entries = EncodeSample();

            Assert.HasCount(2, entries);
            Assert.IsTrue(entries.ContainsKey(ImportSnapshot.ExtraMetadataKeyJson));
            Assert.IsTrue(entries.ContainsKey(ImportSnapshot.ExtraMetadataKeyBase));
        }

        [TestMethod]
        public void Encode_ProducesValidBase64_Values()
        {
            Dictionary<string, string> entries = EncodeSample();

            foreach (string key in new[] { ImportSnapshot.ExtraMetadataKeyJson, ImportSnapshot.ExtraMetadataKeyBase })
            {
                // must decode without throwing, and re-encode to itself (canonical base64)
                byte[] round = Convert.FromBase64String(entries[key]);
                Assert.AreEqual(entries[key], Convert.ToBase64String(round));
            }
        }

        [TestMethod]
        public void EncodeDecode_RoundTrips_SnapshotAndBaseText()
        {
            ImportSnapshot sample = MakeSampleSnapshot();
            string baseText = MakeSampleBaseText();
            ImportSnapshot back = ImportSnapshotCodec.Decode(EncodeSample());

            Assert.AreEqual(baseText, back.BaseText);
            Assert.AreEqual(sample.TargetFile, back.TargetFile);
            Assert.HasCount(sample.Elements.Count, back.Elements);
            Assert.AreEqual(sample.Elements[0].Id, back.Elements[0].Id);
            Assert.AreEqual(sample.Regions[1].Sha256, back.Regions[1].Sha256);
            Assert.AreEqual(sample.Options.Settings["OnlyKnownCaptions"], back.Options.Settings["OnlyKnownCaptions"]);
        }

        [TestMethod]
        public void EncodeDecode_PreservesCrlfAndUnicode_InBaseText()
        {
            string baseText = MakeSampleBaseText();
            Assert.Contains(Environment.NewLine, baseText, "fixture must contain CRLF to exercise the case");

            ImportSnapshot back = ImportSnapshotCodec.Decode(EncodeSample());

            Assert.AreEqual(baseText, back.BaseText);
        }

        [TestMethod]
        public void Encode_IsDeterministic()
        {
            string a = ImportSnapshotCodec.Encode(MakeSampleSnapshot(), MakeSampleBaseText())[ImportSnapshot.ExtraMetadataKeyJson];
            string b = ImportSnapshotCodec.Encode(MakeSampleSnapshot(), MakeSampleBaseText())[ImportSnapshot.ExtraMetadataKeyJson];

            Assert.AreEqual(a, b);
        }

        [TestMethod]
        public void Decode_MissingJsonEntry_Refuses_WithKeyInMessage()
        {
            Dictionary<string, string> dict = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                [ImportSnapshot.ExtraMetadataKeyBase] = Convert.ToBase64String(Encoding.UTF8.GetBytes(MakeSampleBaseText())),
            };

            ImportSnapshotFormatException ex = Assert.Throws<ImportSnapshotFormatException>(
                () => ImportSnapshotCodec.Decode(dict));

            Assert.Contains(ImportSnapshot.ExtraMetadataKeyJson, ex.Message);
        }

        [TestMethod]
        public void Decode_MissingBaseEntry_Refuses_WithKeyInMessage()
        {
            Dictionary<string, string> dict = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                [ImportSnapshot.ExtraMetadataKeyJson] = Convert.ToBase64String(Encoding.UTF8.GetBytes(ImportSnapshotCodec.Serialize(MakeSampleSnapshot()))),
            };

            ImportSnapshotFormatException ex = Assert.Throws<ImportSnapshotFormatException>(
                () => ImportSnapshotCodec.Decode(dict));

            Assert.Contains(ImportSnapshot.ExtraMetadataKeyBase, ex.Message);
        }

        [TestMethod]
        public void Decode_CorruptBase64_Refuses()
        {
            Dictionary<string, string> dict = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                [ImportSnapshot.ExtraMetadataKeyJson] = "!!!not base64!!!",
                [ImportSnapshot.ExtraMetadataKeyBase] = "!!!not base64!!!",
            };

            Assert.Throws<ImportSnapshotFormatException>(() => ImportSnapshotCodec.Decode(dict));
        }

        [TestMethod]
        public void TryDecode_NoSnapshot_ReturnsFalse_WithClearMessage()
        {
            bool ok = ImportSnapshotCodec.TryDecode(
                new Dictionary<string, string>(StringComparer.Ordinal), out ImportSnapshot snapshot, out string error);

            Assert.IsFalse(ok);
            Assert.IsNull(snapshot);
            Assert.IsFalse(string.IsNullOrEmpty(error));
            Assert.Contains("re-import is unavailable", error);
        }

        [TestMethod]
        public void TryDecode_ValidSnapshot_ReturnsTrue()
        {
            bool ok = ImportSnapshotCodec.TryDecode(EncodeSample(), out ImportSnapshot snapshot, out string error);

            Assert.IsTrue(ok);
            Assert.IsNull(error);
            Assert.IsNotNull(snapshot);
        }

        #endregion

        #region Project adapter (mechanism A)

        [TestMethod]
        public void WriteToProject_PopulatesExactlyTheTwoReservedKeys()
        {
            Project proj = new Project(false, false);
            ImportSnapshotCodec.WriteToProject(proj, MakeSampleSnapshot(), MakeSampleBaseText());

            Assert.HasCount(2, proj.ExtraMetadata);
            Assert.IsTrue(proj.ExtraMetadata.ContainsKey(ImportSnapshot.ExtraMetadataKeyJson));
            Assert.IsTrue(proj.ExtraMetadata.ContainsKey(ImportSnapshot.ExtraMetadataKeyBase));
        }

        [TestMethod]
        public void WriteToProject_PreservesForeignXtraKeys()
        {
            // Other consumers may own their own namespaced xtra/* keys (plan §D3) — the snapshot write
            // must not clobber them.
            Project proj = new Project(false, false);
            proj.ExtraMetadata["xtra/other-consumer.json"] = Convert.ToBase64String(Encoding.UTF8.GetBytes("hello"));

            ImportSnapshotCodec.WriteToProject(proj, MakeSampleSnapshot(), MakeSampleBaseText());

            Assert.HasCount(3, proj.ExtraMetadata);
            Assert.AreEqual("hello", Encoding.UTF8.GetString(Convert.FromBase64String(proj.ExtraMetadata["xtra/other-consumer.json"])));
        }

        [TestMethod]
        public void WriteThenReadFromProject_RoundTrips()
        {
            ImportSnapshot sample = MakeSampleSnapshot();
            string baseText = MakeSampleBaseText();
            Project proj = new Project(false, false);

            ImportSnapshotCodec.WriteToProject(proj, sample, baseText);
            ImportSnapshot back = ImportSnapshotCodec.ReadFromProject(proj);

            Assert.AreEqual(baseText, back.BaseText);
            Assert.AreEqual(sample.TargetFile, back.TargetFile);
            Assert.HasCount(sample.Elements.Count, back.Elements);
            Assert.AreEqual(sample.Elements[0].Fingerprint, back.Elements[0].Fingerprint);
        }

        [TestMethod]
        public void TryReadFromProject_ProjectWithoutSnapshot_ReturnsFalse_WithClearMessage()
        {
            Project proj = new Project(false, false);

            bool ok = ImportSnapshotCodec.TryReadFromProject(proj, out ImportSnapshot snapshot, out string error);

            Assert.IsFalse(ok);
            Assert.IsNull(snapshot);
            Assert.Contains("re-import is unavailable", error);
        }

        #endregion

        #region TrustySave round-trip (W2.3 exit gate)

        static string NewTestZipPath()
        {
            return Path.Combine(Path.GetTempPath(), "lsbimport_w23_tests_" + Guid.NewGuid().ToString("N"), "test.trusty.zip");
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
        public async Task TrustySave_RoundTrip_SnapshotIntact()
        {
            // W2.3 exit gate: import → save → load → snapshot intact.
            string zip = NewTestZipPath();
            Project loaded = null!;
            try
            {
                ImportSnapshot sample = MakeSampleSnapshot();
                string baseText = MakeSampleBaseText();

                Project proj = new Project(false, false);
                proj.SourceCode = string.Join(Environment.NewLine, new[] { "/// header", "    #var(\"x\", \"y\")" });
                ImportSnapshotCodec.WriteToProject(proj, sample, baseText);

                await TrustySave.SaveTrustily(proj, zip, null, "2.1.0.6-Debug");

                ResetLoadTempDir();
                var (project, assetfilemap, assetdisplaynames, assetextensions, assetgroups) =
                    await TrustySave.OpenTrustily(new BuildVersion(2, 1, 0, 6, "Debug"), zip, null, null);
                loaded = project;

                // only the two reserved keys — no other zip entries may leak into ExtraMetadata
                Assert.HasCount(2, loaded.ExtraMetadata);
                Assert.IsTrue(loaded.ExtraMetadata.ContainsKey(ImportSnapshot.ExtraMetadataKeyJson));
                Assert.IsTrue(loaded.ExtraMetadata.ContainsKey(ImportSnapshot.ExtraMetadataKeyBase));

                // decode and compare against the original
                ImportSnapshot back = ImportSnapshotCodec.Decode(loaded.ExtraMetadata);
                Assert.AreEqual(baseText, back.BaseText);
                Assert.AreEqual(sample.TargetFile, back.TargetFile);
                Assert.AreEqual(sample.ImportedAtUtc, back.ImportedAtUtc);
                Assert.AreEqual(sample.AppVersion, back.AppVersion);
                Assert.HasCount(sample.Elements.Count, back.Elements);
                Assert.AreEqual(sample.Elements[0].Id, back.Elements[0].Id);
                Assert.AreEqual(sample.Elements[0].Fingerprint, back.Elements[0].Fingerprint);
                Assert.HasCount(sample.Regions.Count, back.Regions);
                Assert.AreEqual(sample.Regions[0].Id, back.Regions[0].Id);
                Assert.AreEqual(sample.Options.Sha256, back.Options.Sha256);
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

        [TestMethod]
        public async Task TrustySave_Save_WritesReservedXtraEntries()
        {
            // The saved archive must carry the two reserved entries under the xtra/ folder (plan §D3).
            // Note: ZipArchiveEntry.Name is the leaf name only — the folder is in FullName.
            string zip = NewTestZipPath();
            try
            {
                Project proj = new Project(false, false);
                ImportSnapshotCodec.WriteToProject(proj, MakeSampleSnapshot(), MakeSampleBaseText());
                await TrustySave.SaveTrustily(proj, zip, null, "2.1.0.6-Debug");
                using (var archive = System.IO.Compression.ZipFile.OpenRead(zip))
                {
                    string fullnames = string.Join("\n", archive.Entries.Select(e => e.FullName));
                    Assert.Contains("xtra/lsbimport.json", fullnames);
                    Assert.Contains("xtra/lsbimport-base.xenon", fullnames);
                }
            }
            finally
            {
                string? dir = Path.GetDirectoryName(zip);
                if (dir != null && Directory.Exists(dir))
                {
                    Directory.Delete(dir, true);
                }
            }
        }

        [TestMethod]
        public async Task TrustySave_RoundTrip_ProjectWithoutSnapshot_LoadsCleanly()
        {
            // R6: a pre-feature project (no xtra/* entries) must still load, with no usable snapshot.
            string zip = NewTestZipPath();
            Project loaded = null!;
            try
            {
                Project proj = new Project(false, false);
                proj.SourceCode = "/// a pre-feature project";

                await TrustySave.SaveTrustily(proj, zip, null, "2.1.0.6-Debug");

                ResetLoadTempDir();
                var (project, assetfilemap, assetdisplaynames, assetextensions, assetgroups) =
                    await TrustySave.OpenTrustily(new BuildVersion(2, 1, 0, 6, "Debug"), zip, null, null);
                loaded = project;

                Assert.HasCount(0, loaded.ExtraMetadata);
                bool ok = ImportSnapshotCodec.TryReadFromProject(loaded, out ImportSnapshot snapshot, out string error);
                Assert.IsFalse(ok);
                Assert.IsNull(snapshot);
                Assert.Contains("re-import is unavailable", error);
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

        #region aux files (reimport-multifile.plan.md D4)

        /// <summary>
        /// BASE-side texts for two aux files — CRLF line endings, quotes and non-ASCII: all must
        /// survive the base64 round-trip exactly.
        /// </summary>
        static Dictionary<string, string> MakeSampleAuxContents()
        {
            return new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["LSBImport-Panels.xenon"] = "#define PANEL_A\r\n#var(\"panel.Title\", \"Panels\")\r\n/// user edit: Café ☕",
                ["LSBImport-Extras.xenon"] = "/// extra panel definitions",
            };
        }

        /// <summary>One aux index entry for the given text (plan §6.2 hash rule + the builder's line-count convention).</summary>
        static SnapshotAuxFile MakeSampleAuxIndex(string name, string text)
        {
            int lines = 0;
            if (!string.IsNullOrEmpty(text))
            {
                lines = 1;
                foreach (char c in text)
                {
                    if (c == '\n')
                    {
                        lines++;
                    }
                }
            }

            return new SnapshotAuxFile
            {
                Name = name,
                Sha256 = OptionsHasher.Sha256Hex(text ?? ""),
                LineCount = lines,
            };
        }

        [TestMethod]
        public void Encode_WithAuxFiles_WritesOneCompanionEntryPerFile()
        {
            // reimport-multifile.plan.md D4: one xtra/lsbimport-aux/<name> companion entry per aux file,
            // the BASE text verbatim (base64-encoded like everything else). A null value encodes as "".
            Dictionary<string, string> aux = MakeSampleAuxContents();
            aux["LSBImport-Empty.xenon"] = null;

            Dictionary<string, string> entries = ImportSnapshotCodec.Encode(MakeSampleSnapshot(), MakeSampleBaseText(), aux);

            Assert.IsTrue(entries.ContainsKey(ImportSnapshot.ExtraMetadataKeyJson));
            Assert.IsTrue(entries.ContainsKey(ImportSnapshot.ExtraMetadataKeyBase));
            foreach (var kv in aux)
            {
                string key = ImportSnapshot.ExtraMetadataKeyAuxPrefix + kv.Key;
                Assert.IsTrue(entries.ContainsKey(key), $"missing companion entry for {kv.Key}");
                string decoded = Encoding.UTF8.GetString(Convert.FromBase64String(entries[key]));
                Assert.AreEqual(kv.Value ?? "", decoded, $"{kv.Key}: the aux BASE text must round-trip verbatim");
            }
        }

        [TestMethod]
        public void WriteToProject_ThenReadFromProject_RoundTrips_AuxFilesByteStable()
        {
            // Phase A acceptance: a snapshot with N aux files round-trips byte-stably — the companion
            // entries land alongside the two reserved keys, the reader pairs them into AuxFileContents,
            // and the serialized JSON is identical across the round trip.
            ImportSnapshot sample = MakeSampleSnapshot();
            Dictionary<string, string> aux = MakeSampleAuxContents();
            foreach (var kv in aux)
            {
                sample.AuxFiles.Add(MakeSampleAuxIndex(kv.Key, kv.Value));
            }

            Project proj = new Project(false, false);
            ImportSnapshotCodec.WriteToProject(proj, sample, MakeSampleBaseText(), aux);

            Assert.HasCount(2 + aux.Count, proj.ExtraMetadata, "two reserved keys + one companion entry per aux file");

            ImportSnapshot back = ImportSnapshotCodec.ReadFromProject(proj);

            // The reader pairs every companion entry into AuxFileContents (mirroring BaseText).
            CollectionAssert.AreEqual(aux.Keys.OrderBy(k => k, StringComparer.Ordinal).ToList(), back.AuxFileContents.Keys.OrderBy(k => k, StringComparer.Ordinal).ToList());
            foreach (var kv in aux)
            {
                Assert.AreEqual(kv.Value, back.AuxFileContents[kv.Key], $"{kv.Key}: verbatim round-trip");
            }

            // The index round-trips…
            CollectionAssert.AreEqual(sample.AuxFiles.Select(a => a.Name).ToList(), back.AuxFiles.Select(a => a.Name).ToList());
            for (int i = 0; i < sample.AuxFiles.Count; i++)
            {
                Assert.AreEqual(sample.AuxFiles[i].Sha256, back.AuxFiles[i].Sha256);
                Assert.AreEqual(sample.AuxFiles[i].LineCount, back.AuxFiles[i].LineCount);
            }

            // …and the serialized JSON is byte-stable across the round trip.
            Assert.AreEqual(ImportSnapshotCodec.Serialize(sample), ImportSnapshotCodec.Serialize(back));
        }

        [TestMethod]
        public void Decode_OldV1Snapshot_NoAuxEntries_DecodesEmptySet()
        {
            // Phase A acceptance: a v1-era snapshot (no "auxFiles" property, no companion entries)
            // decodes to an empty aux set without error — additive schema, no version bump.
            string json = "{\"$schema\":\"lsbimport/1\",\"formatVersion\":1,\"targetFile\":\"LSBImport.xenon\"}";
            var entries = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                [ImportSnapshot.ExtraMetadataKeyJson] = Convert.ToBase64String(Encoding.UTF8.GetBytes(json)),
                [ImportSnapshot.ExtraMetadataKeyBase] = Convert.ToBase64String(Encoding.UTF8.GetBytes("/// base text")),
            };

            ImportSnapshot back = ImportSnapshotCodec.Decode(entries);

            Assert.IsNotNull(back.AuxFiles, "the aux index must decode to an empty list, not null");
            Assert.HasCount(0, back.AuxFiles);
            Assert.HasCount(0, back.AuxFileContents);
        }

        [TestMethod]
        public void Decode_CorruptAuxEntry_SkippedNotRefused()
        {
            // A corrupt companion entry degrades that file (D3: no recorded BASE → USER_EDITED
            // keep-current + note) instead of refusing the whole snapshot — re-import stays available.
            var entries = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                [ImportSnapshot.ExtraMetadataKeyJson] = Convert.ToBase64String(Encoding.UTF8.GetBytes("{\"$schema\":\"lsbimport/1\",\"formatVersion\":1}")),
                [ImportSnapshot.ExtraMetadataKeyBase] = Convert.ToBase64String(Encoding.UTF8.GetBytes("/// base text")),
                [ImportSnapshot.ExtraMetadataKeyAuxPrefix + "good.xenon"] = Convert.ToBase64String(Encoding.UTF8.GetBytes("panel text")),
                [ImportSnapshot.ExtraMetadataKeyAuxPrefix + "corrupt.xenon"] = "!!!not-base64!!!",
            };

            ImportSnapshot back = ImportSnapshotCodec.Decode(entries);

            Assert.HasCount(1, back.AuxFileContents, "the corrupt entry is skipped, the good one survives");
            Assert.AreEqual("panel text", back.AuxFileContents["good.xenon"]);
        }

        [TestMethod]
        public void WriteToProject_RemovesStaleAuxKeys_PreservesForeignXtra()
        {
            // The caller's aux set is authoritative: a companion entry from a prior import that is not in
            // the new set must not leave a stale BASE behind (the next re-import would diff against a
            // file this import did not generate). Other namespaced xtra/* keys stay untouched.
            Project proj = new Project(false, false);
            proj.ExtraMetadata[ImportSnapshot.ExtraMetadataKeyAuxPrefix + "stale-panels.xenon"] = Convert.ToBase64String(Encoding.UTF8.GetBytes("old"));
            proj.ExtraMetadata["xtra/other-consumer.json"] = Convert.ToBase64String(Encoding.UTF8.GetBytes("hello"));

            ImportSnapshotCodec.WriteToProject(proj, MakeSampleSnapshot(), MakeSampleBaseText(), MakeSampleAuxContents());

            Assert.IsFalse(proj.ExtraMetadata.ContainsKey(ImportSnapshot.ExtraMetadataKeyAuxPrefix + "stale-panels.xenon"), "the stale aux entry must be removed");
            Assert.IsTrue(proj.ExtraMetadata.ContainsKey(ImportSnapshot.ExtraMetadataKeyAuxPrefix + "LSBImport-Panels.xenon"));
            Assert.AreEqual("hello", Encoding.UTF8.GetString(Convert.FromBase64String(proj.ExtraMetadata["xtra/other-consumer.json"])));
        }

        [TestMethod]
        public void WriteToProject_NullAuxSet_RemovesStaleEntries()
        {
            // A single-file re-import (no aux files) clears the prior import's companion entries —
            // the 3-arg write path is the no-aux case, not a "keep what was there" case.
            Project proj = new Project(false, false);
            proj.ExtraMetadata[ImportSnapshot.ExtraMetadataKeyAuxPrefix + "stale-panels.xenon"] = Convert.ToBase64String(Encoding.UTF8.GetBytes("old"));

            ImportSnapshotCodec.WriteToProject(proj, MakeSampleSnapshot(), MakeSampleBaseText());

            Assert.IsFalse(proj.ExtraMetadata.ContainsKey(ImportSnapshot.ExtraMetadataKeyAuxPrefix + "stale-panels.xenon"));
        }

        [TestMethod]
        public void Build_WithAuxFileContents_PopulatesSortedIndex()
        {
            // reimport-multifile.plan.md D4: one index entry per aux file — whole-file identity
            // (sha256 + line count), sorted by name for deterministic JSON regardless of the caller's
            // dictionary order. A null text is indexed as the empty string.
            Dictionary<string, string> aux = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["b-panels.xenon"] = "line1\r\nline2",
                ["a-extras.xenon"] = "only line",
                ["c-empty.xenon"] = null,
            };

            ImportSnapshot snapshot = ImportSnapshotBuilder.Build(
                new List<ParsedLSBElement>(),
                MakeSampleBaseText(),
                OptionsSnapshot.Capture(new LSBImportOptions()),
                "service.html",
                new string('a', 64),
                123,
                "LSBImport.xenon",
                "2.1.0.6-Debug",
                null,
                aux);

            CollectionAssert.AreEqual(new List<string> { "a-extras.xenon", "b-panels.xenon", "c-empty.xenon" }, snapshot.AuxFiles.Select(a => a.Name).ToList());
            Assert.AreEqual(OptionsHasher.Sha256Hex("only line"), snapshot.AuxFiles[0].Sha256);
            Assert.AreEqual(1, snapshot.AuxFiles[0].LineCount);
            Assert.AreEqual(OptionsHasher.Sha256Hex("line1\r\nline2"), snapshot.AuxFiles[1].Sha256);
            Assert.AreEqual(2, snapshot.AuxFiles[1].LineCount);
            Assert.AreEqual(OptionsHasher.Sha256Hex(""), snapshot.AuxFiles[2].Sha256, "a null text is indexed as the empty string");
            Assert.AreEqual(0, snapshot.AuxFiles[2].LineCount);
        }

        [TestMethod]
        public void Build_WithoutAuxFileContents_EmptyIndex()
        {
            // Existing callers (no aux parameter) are unchanged: no index entries.
            ImportSnapshot snapshot = ImportSnapshotBuilder.Build(
                new List<ParsedLSBElement>(),
                MakeSampleBaseText(),
                OptionsSnapshot.Capture(new LSBImportOptions()),
                "service.html",
                new string('a', 64),
                123,
                "LSBImport.xenon",
                "2.1.0.6-Debug");

            Assert.HasCount(0, snapshot.AuxFiles);
        }

        #endregion
    }
}
