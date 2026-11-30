using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;

using CommonVersionInfo;
using Microsoft.VisualStudio.TestTools.UnitTesting;

using LutheRun.ReImport;
using Xenon.AssetManagment;
using Xenon.SlideAssembly;

namespace LutheRun.ReImport.Tests
{
    /// <summary>
    /// W4.3 — <see cref="PreImportBackup"/> + <see cref="PreImportBackupCodec"/> (feature-implementation-plan.md
    /// §D6.5 step 4; work item row :473): the pre-merge safety net the app has no undo stack for.
    /// Captured just before a re-import write, it holds the target file's pre-merge text, a full
    /// <c>ExtraSourceFiles</c> snapshot, every asset's settable state (the plan's "asset name→path
    /// list"), and the main file's <c>SourceCode</c>; the zip beside the project file adds the
    /// asset BYTES (plan §10 decision 4 — backup-only for v1: old bitmaps live only in
    /// <c>&lt;project&gt;.prereimport-backup.zip</c>).
    /// <para>
    /// Coverage:
    /// <list type="bullet">
    /// <item><b>Capture</b> — main vs. extra target classification (the SAME ordinal
    /// <see cref="ReImportTargets"/> rule the write uses), SourceCode matching the writer's
    /// <c>PreviousText</c>, all eight settable <c>ProjectAsset</c> fields, snapshot-by-copy
    /// semantics, null-project guard (codec tier — throws).</item>
    /// <item><b>Restore</b> — re-applies SourceCode + extras + asset list IN PLACE (other holders
    /// see the update); a capture→modify→restore round trip returns the project to its exact
    /// pre-merge state; null-arg guards fail clean with NO mutation (result tier — never throws).</item>
    /// <item><b>JSON</b> — serialize/deserialize round trip; the formatVersion gate refuses
    /// missing/foreign versions (plan §6.2 style); malformed JSON and null args throw
    /// <c>PreImportBackupFormatException</c>/<c>ArgumentNullException</c>.</item>
    /// <item><b>Zip</b> — write→read round trip INCLUDING asset bytes; missing asset file is a
    /// warning, not an error; overwrite semantics; missing file / corrupt zip / missing manifest /
    /// foreign-version manifest all fail clean (result tier).</item>
    /// <item><b>Path</b> — <see cref="PreImportBackupCodec.BackupPathFor"/> derives
    /// <c>&lt;project&gt;.prereimport-backup.zip</c> (plan step 4's literal name).</item>
    /// </list>
    /// </summary>
    [TestClass]
    public class PreImportBackupTests
    {
        public TestContext TestContext { get; set; }

        static string _workDir = "";

        [ClassInitialize]
        public static void InitializeClass(TestContext _)
        {
            // The Project ctor (Project.cs:117) calls XenonLayoutManager.LoadDefaults, which
            // dereferences Versioning.Version (XenonLayoutManager.cs:299) — null in a bare test
            // host => NullReferenceException before any backup work. Mirror production's
            // 2.1.0.6-Debug (SlideCreater\version.json). Same pin as ProjectWriterTests.
            Xenon.Versioning.Versioning.SetVersion(new BuildVersion(2, 1, 0, 6, "Debug"));

            _workDir = Path.Combine(@"C:\Users\Kristopher\AppData\Local\Temp\opencode",
                "preimportbackup_tests_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_workDir);
        }

        [ClassCleanup]
        public static void CleanupClass()
        {
            if (_workDir != null && Directory.Exists(_workDir))
            {
                try
                {
                    Directory.Delete(_workDir, true);
                }
                catch
                {
                    // best effort
                }
            }
        }

        #region helpers

        /// <summary>A live project with a main source, two extra files, and one asset.</summary>
        static Project BuildProject()
        {
            var proj = new Project(false, false)
            {
                SourceCode = "OLD MAIN TEXT",
            };
            proj.ExtraSourceFiles["LSBImport.xenon"] = "EXTRA TEXT";
            proj.ExtraSourceFiles["other.xenon"] = "OTHER TEXT";
            proj.Assets.Add(new ProjectAsset
            {
                Id = Guid.NewGuid(),
                Name = "background",
                OriginalPath = "http://example.com/bg.png",
                LoadedTempPath = null,
                Type = AssetType.Image,
                Extension = ".png",
                Group = "LSB",
                InternalDisplayName = "Background",
            });
            return proj;
        }

        /// <summary>Asserts all eight settable <see cref="ProjectAsset"/> fields match (the captured-state contract).</summary>
        static void AssertAssetMatches(BackupAsset expected, ProjectAsset actual)
        {
            Assert.AreEqual(expected.Name, actual.Name);
            Assert.AreEqual(expected.OriginalPath, actual.OriginalPath);
            Assert.AreEqual(expected.LoadedTempPath, actual.LoadedTempPath);
            Assert.AreEqual(expected.Id, actual.Id, "asset identity (Id) must survive the round trip");
            Assert.AreEqual(expected.Type, actual.Type);
            Assert.AreEqual(expected.Extension, actual.Extension);
            Assert.AreEqual(expected.Group, actual.Group);
            Assert.AreEqual(expected.InternalDisplayName, actual.InternalDisplayName,
                "InternalDisplayName is the source of truth for the computed DisplayName");
        }

        /// <summary>Asserts two <see cref="BackupAsset"/> snapshots agree field-for-field (the JSON round-trip contract).</summary>
        static void AssertBackupAssetMatches(BackupAsset expected, BackupAsset actual)
        {
            Assert.AreEqual(expected.Name, actual.Name);
            Assert.AreEqual(expected.OriginalPath, actual.OriginalPath);
            Assert.AreEqual(expected.LoadedTempPath, actual.LoadedTempPath);
            Assert.AreEqual(expected.Id, actual.Id, "asset identity (Id) must survive the round trip");
            Assert.AreEqual(expected.Type, actual.Type);
            Assert.AreEqual(expected.Extension, actual.Extension);
            Assert.AreEqual(expected.Group, actual.Group);
            Assert.AreEqual(expected.InternalDisplayName, actual.InternalDisplayName);
        }

        /// <summary>Asserts the two dictionaries hold the same keys and values (order-independent).</summary>
        static void AssertExtrasEqual(Dictionary<string, string> expected, Dictionary<string, string> actual)
        {
            Assert.HasCount(expected.Count, actual);
            foreach (var entry in expected)
            {
                Assert.IsTrue(actual.ContainsKey(entry.Key), "missing extra file key: " + entry.Key);
                Assert.AreEqual(entry.Value, actual[entry.Key], "extra file content mismatch: " + entry.Key);
            }
        }

        #endregion

        #region capture

        [TestMethod]
        public void Capture_MainTarget_ClassifiesAndCapturesEverything()
        {
            var proj = BuildProject();

            PreImportBackup backup = PreImportBackupCodec.Capture(proj, targetFile: null);

            Assert.AreEqual(PreImportBackup.CurrentFormatVersion, backup.FormatVersion, "a captured backup is always the current version");
            Assert.IsTrue(backup.IsMain, "a null target is the main file (ReImportTargets rule)");
            Assert.AreEqual(ReImportTargets.MainFile, backup.TargetFile, "the target is normalized to the app's canonical main name");
            Assert.AreEqual("OLD MAIN TEXT", backup.SourceCode);
            AssertExtrasEqual(proj.ExtraSourceFiles, backup.ExtraSourceFiles);
            Assert.HasCount(1, backup.Assets);
            Assert.AreEqual(DateTimeKind.Utc, backup.CapturedAtUtc.Kind, "the capture time is UTC");
        }

        [TestMethod]
        [DataRow(null)]
        [DataRow("")]
        [DataRow("   ")]
        [DataRow("main.xenon")]
        public void Capture_MainVariants_AllMainTargets(string targetFile)
        {
            var proj = BuildProject();

            PreImportBackup backup = PreImportBackupCodec.Capture(proj, targetFile: targetFile);

            Assert.IsTrue(backup.IsMain, "null/blank/'main.xenon' are all main targets. Got target: " + backup.TargetFile);
            Assert.AreEqual(ReImportTargets.MainFile, backup.TargetFile);
        }

        [TestMethod]
        public void Capture_ExtraTarget_PreservesKey_IsNotMain()
        {
            var proj = BuildProject();

            PreImportBackup backup = PreImportBackupCodec.Capture(proj, targetFile: "LSBImport.xenon");

            Assert.IsFalse(backup.IsMain);
            Assert.AreEqual("LSBImport.xenon", backup.TargetFile, "an extra target keeps its exact key");
        }

        [TestMethod]
        public void Capture_MainCaseVariant_IsAnExtraTarget()
        {
            // The app's machinery compares file names ordinally, so "Main.xenon" is an
            // ExtraSourceFiles key in the app's eyes — the backup must classify it the same way
            // the write does (ReImportTargets is the single shared rule).
            var proj = BuildProject();

            PreImportBackup backup = PreImportBackupCodec.Capture(proj, targetFile: "Main.xenon");

            Assert.IsFalse(backup.IsMain, "'Main.xenon' (case variant) is an extra-file target");
            Assert.AreEqual("Main.xenon", backup.TargetFile);
        }

        [TestMethod]
        public void Capture_SourceCode_MatchesWriterPreviousText()
        {
            // W4.3 feeds on W4.2: the backup's captured SourceCode MUST be exactly the text
            // ProjectWriter reports as PreviousText for the same target — the same pre-write
            // state, captured one step earlier.
            var proj = BuildProject();

            PreImportBackup backup = PreImportBackupCodec.Capture(proj, targetFile: null);
            ProjectWriteResult write = ProjectWriter.Write(proj, targetFile: null, mergedText: "MERGED MAIN");

            Assert.IsTrue(write.Succeeded);
            Assert.AreEqual(write.PreviousText, backup.SourceCode,
                "the backup's SourceCode is the writer's PreviousText — the same pre-merge text");

            var projExtra = BuildProject();
            PreImportBackup backupExtra = PreImportBackupCodec.Capture(projExtra, targetFile: "LSBImport.xenon");
            ProjectWriteResult writeExtra = ProjectWriter.Write(projExtra, targetFile: "LSBImport.xenon", mergedText: "MERGED EXTRA");

            Assert.IsTrue(writeExtra.Succeeded);
            Assert.AreEqual(writeExtra.PreviousText, backupExtra.ExtraSourceFiles["LSBImport.xenon"],
                "the backup's extra-file snapshot is the writer's PreviousText for that key");
        }

        [TestMethod]
        public void Capture_Assets_AllEightSettableFieldsCopied()
        {
            var proj = BuildProject();
            ProjectAsset original = proj.Assets[0];

            PreImportBackup backup = PreImportBackupCodec.Capture(proj, targetFile: null);
            BackupAsset captured = backup.Assets[0];

            AssertAssetMatches(captured, original);
        }

        [TestMethod]
        public void Capture_ExtraFiles_IsACopy_NotAReference()
        {
            // Snapshot semantics: the merge write (which mutates the live dictionary) must not
            // corrupt the backup.
            var proj = BuildProject();

            PreImportBackup backup = PreImportBackupCodec.Capture(proj, targetFile: null);
            proj.ExtraSourceFiles["LSBImport.xenon"] = "TAMPERED AFTER CAPTURE";
            proj.ExtraSourceFiles["rogue.xenon"] = "ROGUE";

            Assert.AreNotSame(proj.ExtraSourceFiles, backup.ExtraSourceFiles, "the snapshot is a copy, not the live dictionary");
            Assert.AreEqual("EXTRA TEXT", backup.ExtraSourceFiles["LSBImport.xenon"], "post-capture mutations do not corrupt the backup");
            Assert.IsFalse(backup.ExtraSourceFiles.ContainsKey("rogue.xenon"));
        }

        [TestMethod]
        public void Capture_NullProject_ThrowsArgumentNullException()
        {
            // Codec tier: a null project is a programmer error — a silent half-capture would be
            // worse than an exception.
            var ex = Assert.Throws<ArgumentNullException>(() => PreImportBackupCodec.Capture(null, targetFile: null));
            Assert.AreEqual("project", ex.ParamName);
        }

        #endregion

        #region restore

        [TestMethod]
        public void Restore_ReappliesSourceCode_ExtrasAndAssets()
        {
            var proj = BuildProject();
            PreImportBackup backup = PreImportBackupCodec.Capture(proj, targetFile: null);

            // The session messes everything up (the re-import write + edits).
            proj.SourceCode = "MERGED MAIN";
            proj.ExtraSourceFiles["LSBImport.xenon"] = "MERGED EXTRA";
            proj.ExtraSourceFiles["rogue.xenon"] = "ROGUE";
            proj.Assets.Clear();
            proj.Assets.Add(new ProjectAsset { Name = "totally-new", Type = AssetType.Video });

            PreImportBackupRestoreResult result = PreImportBackupCodec.Restore(proj, backup);

            Assert.IsTrue(result.Succeeded, "the restore must succeed. Errors: " + string.Join(" ; ", result.Errors));
            Assert.AreEqual("OLD MAIN TEXT", proj.SourceCode, "the main file is back to its pre-merge text");
            AssertExtrasEqual(backup.ExtraSourceFiles, proj.ExtraSourceFiles);
            Assert.IsFalse(proj.ExtraSourceFiles.ContainsKey("rogue.xenon"), "post-capture entries are gone");
            Assert.HasCount(1, proj.Assets, "the asset list is rebuilt from the snapshot");
            AssertAssetMatches(backup.Assets[0], proj.Assets[0]);
            Assert.AreEqual(1, result.RestoredAssetCount);
            Assert.HasCount(0, result.Errors, "no errors expected. Got: " + string.Join(" ; ", result.Errors));
        }

        [TestMethod]
        public void Restore_MutatesExtrasInPlace_SameDictionaryInstance()
        {
            var proj = BuildProject();
            PreImportBackup backup = PreImportBackupCodec.Capture(proj, targetFile: "LSBImport.xenon");

            proj.ExtraSourceFiles["LSBImport.xenon"] = "TAMPERED";
            Dictionary<string, string> holder = proj.ExtraSourceFiles;

            PreImportBackupRestoreResult result = PreImportBackupCodec.Restore(proj, backup);

            Assert.IsTrue(result.Succeeded, "Errors: " + string.Join(" ; ", result.Errors));
            Assert.AreSame(holder, proj.ExtraSourceFiles, "the existing dictionary is mutated in place (other holders see the update)");
            Assert.AreEqual("EXTRA TEXT", holder["LSBImport.xenon"], "the holder sees the restored value");
            Assert.IsFalse(holder.ContainsKey("rogue.xenon"));
        }

        [TestMethod]
        public void Restore_MutatesAssetsInPlace_SameListInstance()
        {
            var proj = BuildProject();
            PreImportBackup backup = PreImportBackupCodec.Capture(proj, targetFile: null);

            List<ProjectAsset> holder = proj.Assets;
            holder.Add(new ProjectAsset { Name = "added-after-capture", Type = AssetType.Audio });

            PreImportBackupRestoreResult result = PreImportBackupCodec.Restore(proj, backup);

            Assert.IsTrue(result.Succeeded, "Errors: " + string.Join(" ; ", result.Errors));
            Assert.AreSame(holder, proj.Assets, "the existing list is mutated in place (other holders see the update)");
            Assert.HasCount(1, holder);
            Assert.AreEqual("background", holder[0].Name);
        }

        [TestMethod]
        public void Restore_AfterHeavyModification_ReturnsProjectByteIdentical()
        {
            // THE W4.3 contract (plan row :477 exit gate: "restore returns project
            // byte-identical"): capture, then a full re-import-style mutation, then restore —
            // every observable state the app reads must equal the pre-merge state exactly.
            var proj = BuildProject();
            PreImportBackup backup = PreImportBackupCodec.Capture(proj, targetFile: null);
            string sourceBefore = proj.SourceCode;
            var extrasBefore = new Dictionary<string, string>(proj.ExtraSourceFiles);
            BackupAsset assetBefore = backup.Assets[0];

            // Full mutation: replace the main text, replace + add extras, swap the whole asset list.
            proj.SourceCode = "TOTALLY NEW MAIN \r\nWITH CRLFS AND \"quotes\"";
            proj.ExtraSourceFiles["LSBImport.xenon"] = "NEW EXTRA";
            proj.ExtraSourceFiles["added.xenon"] = "ADDED EXTRA";
            proj.Assets.Clear();
            proj.Assets.Add(new ProjectAsset
            {
                Id = Guid.NewGuid(),
                Name = "new-asset",
                OriginalPath = "http://example.com/new.png",
                Type = AssetType.Image,
                Extension = ".png",
                Group = "LSB",
                InternalDisplayName = "New",
            });

            PreImportBackupRestoreResult result = PreImportBackupCodec.Restore(proj, backup);

            Assert.IsTrue(result.Succeeded, "Errors: " + string.Join(" ; ", result.Errors));
            Assert.AreEqual(sourceBefore, proj.SourceCode, "byte-identical main text");
            AssertExtrasEqual(extrasBefore, proj.ExtraSourceFiles);
            Assert.HasCount(1, proj.Assets, "byte-identical asset list (count)");
            AssertAssetMatches(assetBefore, proj.Assets[0]);
        }

        [TestMethod]
        public void Restore_NullProject_FailsClean_NoThrow()
        {
            PreImportBackup backup = PreImportBackupCodec.Capture(BuildProject(), targetFile: null);

            PreImportBackupRestoreResult result = PreImportBackupCodec.Restore(null, backup);

            Assert.IsFalse(result.Succeeded, "a null project must fail");
            Assert.HasCount(1, result.Errors, "exactly one error expected. Got: " + string.Join(" ; ", result.Errors));
            Assert.Contains("no project", result.Errors[0], "the error names the missing project. Got: " + result.Errors[0]);
        }

        [TestMethod]
        public void Restore_NullBackup_FailsClean_NoMutation()
        {
            var proj = BuildProject();
            string mainBefore = proj.SourceCode;

            PreImportBackupRestoreResult result = PreImportBackupCodec.Restore(proj, backup: null);

            Assert.IsFalse(result.Succeeded, "a null backup must fail");
            Assert.HasCount(1, result.Errors, "exactly one error expected. Got: " + string.Join(" ; ", result.Errors));
            Assert.Contains("no backup", result.Errors[0], "the error names the missing backup. Got: " + result.Errors[0]);
            Assert.AreEqual(mainBefore, proj.SourceCode, "no mutation on failure");
            Assert.HasCount(2, proj.ExtraSourceFiles, "no mutation on failure");
        }

        [TestMethod]
        public void Restore_NullProjectCollections_CreatesThem()
        {
            // A null collection is an inconsistent state, but the restore must still be able to
            // rebuild state: create the container, then refill it.
            var proj = BuildProject();
            PreImportBackup backup = PreImportBackupCodec.Capture(proj, targetFile: null);

            proj.ExtraSourceFiles = null;
            proj.Assets = null;

            PreImportBackupRestoreResult result = PreImportBackupCodec.Restore(proj, backup);

            Assert.IsTrue(result.Succeeded, "Errors: " + string.Join(" ; ", result.Errors));
            Assert.IsNotNull(proj.ExtraSourceFiles, "a null dictionary is created so the restore can refill it");
            AssertExtrasEqual(backup.ExtraSourceFiles, proj.ExtraSourceFiles);
            Assert.IsNotNull(proj.Assets, "a null list is created so the restore can refill it");
            Assert.HasCount(1, proj.Assets);
            AssertAssetMatches(backup.Assets[0], proj.Assets[0]);
        }

        [TestMethod]
        public void Restore_AfterAuxKeyDeleted_ReturnsItByteIdentical()
        {
            // Phase C undo contract (reimport-multifile.plan.md D6): a multi-file apply may DELETE an
            // aux file from ExtraSourceFiles; the captured backup's FULL extra-files snapshot must
            // bring it back. The restore's Clear+refill semantics re-apply every captured key —
            // including ones deleted after capture — so undo restores every affected file.
            var proj = BuildProject();
            const string AuxName = "LSBImport-Panels.xenon";
            const string AuxText = "panel one\r\npanel two";
            proj.ExtraSourceFiles[AuxName] = AuxText;

            PreImportBackup backup = PreImportBackupCodec.Capture(proj, targetFile: null);

            // The apply rewrites the main file and deletes the aux key.
            proj.SourceCode = "NEW MAIN TEXT";
            proj.ExtraSourceFiles.Remove(AuxName);

            PreImportBackupRestoreResult result = PreImportBackupCodec.Restore(proj, backup);

            Assert.IsTrue(result.Succeeded, "Errors: " + string.Join(" ; ", result.Errors));
            Assert.AreEqual("OLD MAIN TEXT", proj.SourceCode, "the main file is restored to its pre-apply text");
            Assert.IsTrue(proj.ExtraSourceFiles.ContainsKey(AuxName),
                "the deleted aux key is back (Clear+refill restores every captured key)");
            Assert.AreEqual(AuxText, proj.ExtraSourceFiles[AuxName],
                "the restored aux text is byte-identical to the pre-apply state");
        }

        #endregion

        #region json

        [TestMethod]
        public void Serialize_Deserialize_RoundTrip()
        {
            var proj = BuildProject();
            PreImportBackup backup = PreImportBackupCodec.Capture(proj, targetFile: "LSBImport.xenon");
            // Pin the capture time so the round trip is exact (Deserialize otherwise round-trips it).
            backup.CapturedAtUtc = new DateTime(2026, 11, 12, 6, 30, 0, DateTimeKind.Utc);

            string json = PreImportBackupCodec.Serialize(backup);
            PreImportBackup roundTrip = PreImportBackupCodec.Deserialize(json);

            Assert.AreEqual(backup.FormatVersion, roundTrip.FormatVersion);
            Assert.AreEqual(backup.TargetFile, roundTrip.TargetFile);
            Assert.AreEqual(backup.IsMain, roundTrip.IsMain);
            Assert.AreEqual(backup.SourceCode, roundTrip.SourceCode);
            AssertExtrasEqual(backup.ExtraSourceFiles, roundTrip.ExtraSourceFiles);
            Assert.HasCount(backup.Assets.Count, roundTrip.Assets);
            AssertBackupAssetMatches(backup.Assets[0], roundTrip.Assets[0]);
            Assert.AreEqual(backup.CapturedAtUtc, roundTrip.CapturedAtUtc, "the capture time round-trips exactly");
        }

        [TestMethod]
        public void Deserialize_MissingFormatVersion_Throws()
        {
            Assert.Throws<PreImportBackupFormatException>(
                () => PreImportBackupCodec.Deserialize("{\"targetFile\":\"main.xenon\"}"));
        }

        [TestMethod]
        public void Deserialize_WrongFormatVersion_Throws()
        {
            // Plan §6.2: readers must refuse, with a clear message, versions they don't implement.
            string json = PreImportBackupCodec.Serialize(PreImportBackupCodec.Capture(BuildProject(), targetFile: null));
            json = json.Replace("\"formatVersion\": 1", "\"formatVersion\": 99");

            var ex = Assert.Throws<PreImportBackupFormatException>(() => PreImportBackupCodec.Deserialize(json));
            Assert.Contains("99", ex.Message, "the message names the unsupported version. Got: " + ex.Message);
        }

        [TestMethod]
        public void Deserialize_InvalidJson_Throws()
        {
            Assert.Throws<PreImportBackupFormatException>(
                () => PreImportBackupCodec.Deserialize("this is not json"));
        }

        [TestMethod]
        public void Deserialize_Null_ThrowsArgumentNullException()
        {
            var ex = Assert.Throws<ArgumentNullException>(() => PreImportBackupCodec.Deserialize(null));
            Assert.AreEqual("json", ex.ParamName);
        }

        [TestMethod]
        public void Serialize_Null_ThrowsArgumentNullException()
        {
            var ex = Assert.Throws<ArgumentNullException>(() => PreImportBackupCodec.Serialize(null));
            Assert.AreEqual("backup", ex.ParamName);
        }

        #endregion

        #region zip

        /// <summary>A project whose single asset points at a REAL file (the byte round-trip case).</summary>
        static (Project project, byte[] assetBytes) BuildProjectWithAssetFile(string fileName)
        {
            byte[] bytes = { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 1, 2, 3, 0xFF };
            string path = Path.Combine(_workDir, fileName);
            File.WriteAllBytes(path, bytes);

            var proj = new Project(false, false)
            {
                SourceCode = "MAIN TEXT",
            };
            proj.ExtraSourceFiles["LSBImport.xenon"] = "EXTRA TEXT";
            proj.Assets.Add(new ProjectAsset
            {
                Id = Guid.NewGuid(),
                Name = "bg",
                OriginalPath = "http://example.com/bg.png",
                LoadedTempPath = path,
                Type = AssetType.Image,
                Extension = ".png",
                Group = "LSB",
            });
            return (proj, bytes);
        }

        [TestMethod]
        public void WriteToZip_Then_ReadFromZip_RoundTrip_IncludingAssetBytes()
        {
            (Project project, byte[] assetBytes) = BuildProjectWithAssetFile("bg.png");
            PreImportBackup backup = PreImportBackupCodec.Capture(project, targetFile: null);
            string zipPath = Path.Combine(_workDir, "demo.prereimport-backup.zip");

            PreImportBackupWriteResult write = PreImportBackupCodec.WriteToZip(backup, zipPath);
            Assert.IsTrue(write.Succeeded, "the write must succeed. Errors: " + string.Join(" ; ", write.Errors));
            Assert.AreEqual(zipPath, write.Path);
            Assert.HasCount(0, write.Warnings, "the asset file exists, so no warnings. Got: " + string.Join(" ; ", write.Warnings));

            PreImportBackupReadResult read = PreImportBackupCodec.ReadFromZip(zipPath);
            Assert.IsTrue(read.Succeeded, "the read must succeed. Errors: " + string.Join(" ; ", read.Errors));
            Assert.IsNotNull(read.Backup);
            Assert.AreEqual(backup.TargetFile, read.Backup.TargetFile);
            Assert.IsTrue(read.Backup.IsMain);
            Assert.AreEqual(backup.SourceCode, read.Backup.SourceCode);
            AssertExtrasEqual(backup.ExtraSourceFiles, read.Backup.ExtraSourceFiles);
            AssertBackupAssetMatches(backup.Assets[0], read.Backup.Assets[0]);

            // THE plan §10 decision 4 payload: the OLD BYTES, round-tripped through the zip.
            Assert.HasCount(1, read.AssetBytes, "one asset, one bytes slot");
            Assert.IsNotNull(read.AssetBytes[0], "the asset's bytes are present in the zip");
            Assert.IsTrue(read.AssetBytes[0].SequenceEqual(assetBytes),
                "the bytes are byte-identical to the asset file's content at backup time");
        }

        [TestMethod]
        public void WriteToZip_AssetFileMissing_WarnsButSucceeds_ReadYieldsNullBytes()
        {
            // A missing asset file is a WARNING, not an error (the manifest still names it; the
            // old project file on disk has its own copy).
            var proj = BuildProject();
            proj.Assets[0].LoadedTempPath = Path.Combine(_workDir, "does-not-exist.png");
            PreImportBackup backup = PreImportBackupCodec.Capture(proj, targetFile: null);
            string zipPath = Path.Combine(_workDir, "missing-asset.prereimport-backup.zip");

            PreImportBackupWriteResult write = PreImportBackupCodec.WriteToZip(backup, zipPath);
            Assert.IsTrue(write.Succeeded, "a missing asset file must not fail the backup. Errors: " + string.Join(" ; ", write.Errors));
            Assert.IsNotEmpty(write.Warnings, "the missing file is surfaced as a warning");

            PreImportBackupReadResult read = PreImportBackupCodec.ReadFromZip(zipPath);
            Assert.IsTrue(read.Succeeded, "Errors: " + string.Join(" ; ", read.Errors));
            Assert.HasCount(1, read.AssetBytes);
            Assert.IsNull(read.AssetBytes[0], "the absent entry reads back as null bytes");
            Assert.IsNotEmpty(read.Warnings, "the reader notes the absent bytes");
        }

        [TestMethod]
        public void WriteToZip_OverwritesExistingZip()
        {
            (Project projectA, _) = BuildProjectWithAssetFile("a.png");
            PreImportBackup backupA = PreImportBackupCodec.Capture(projectA, targetFile: null);
            string zipPath = Path.Combine(_workDir, "overwrite.prereimport-backup.zip");

            PreImportBackupWriteResult first = PreImportBackupCodec.WriteToZip(backupA, zipPath);
            Assert.IsTrue(first.Succeeded, "Errors: " + string.Join(" ; ", first.Errors));

            // A later capture (fewer assets, different text) REPLACES the zip — v1 keeps no history
            // (plan §10 decision 1): the backup is always the LATEST pre-merge state.
            var projB = new Project(false, false) { SourceCode = "SECOND CAPTURE" };
            PreImportBackup backupB = PreImportBackupCodec.Capture(projB, targetFile: "LSBImport.xenon");
            PreImportBackupWriteResult second = PreImportBackupCodec.WriteToZip(backupB, zipPath);
            Assert.IsTrue(second.Succeeded, "overwriting an existing zip must succeed. Errors: " + string.Join(" ; ", second.Errors));

            PreImportBackupReadResult read = PreImportBackupCodec.ReadFromZip(zipPath);
            Assert.IsTrue(read.Succeeded, "Errors: " + string.Join(" ; ", read.Errors));
            Assert.AreEqual("SECOND CAPTURE", read.Backup.SourceCode, "the zip holds the LATEST capture");
            Assert.HasCount(0, read.AssetBytes, "the first capture's asset entry is gone");
        }

        [TestMethod]
        public void WriteToZip_NullBackup_FailsClean_NoFileCreated()
        {
            string zipPath = Path.Combine(_workDir, "null-backup.prereimport-backup.zip");

            PreImportBackupWriteResult result = PreImportBackupCodec.WriteToZip(null, zipPath);

            Assert.IsFalse(result.Succeeded, "a null backup must fail");
            Assert.HasCount(1, result.Errors, "exactly one error expected. Got: " + string.Join(" ; ", result.Errors));
            Assert.Contains("no backup", result.Errors[0]);
            Assert.IsFalse(File.Exists(zipPath), "no file is created on failure");
        }

        [TestMethod]
        [DataRow(null)]
        [DataRow("")]
        [DataRow("   ")]
        public void WriteToZip_BlankPath_FailsClean(string zipPath)
        {
            PreImportBackup backup = PreImportBackupCodec.Capture(BuildProject(), targetFile: null);

            PreImportBackupWriteResult result = PreImportBackupCodec.WriteToZip(backup, zipPath);

            Assert.IsFalse(result.Succeeded, "a blank path must fail");
            Assert.IsNotEmpty(result.Errors, "the failure is surfaced in Errors, not thrown");
        }

        [TestMethod]
        public void ReadFromZip_MissingFile_FailsClean()
        {
            PreImportBackupReadResult result = PreImportBackupCodec.ReadFromZip(
                Path.Combine(_workDir, "not-there.prereimport-backup.zip"));

            Assert.IsFalse(result.Succeeded);
            Assert.IsNotEmpty(result.Errors);
            Assert.IsNull(result.Backup, "no partial backup on failure");
        }

        [TestMethod]
        [DataRow(null)]
        [DataRow("")]
        public void ReadFromZip_BlankPath_FailsClean(string zipPath)
        {
            PreImportBackupReadResult result = PreImportBackupCodec.ReadFromZip(zipPath);

            Assert.IsFalse(result.Succeeded);
            Assert.IsNotEmpty(result.Errors);
        }

        [TestMethod]
        public void ReadFromZip_CorruptZip_FailsClean()
        {
            string zipPath = Path.Combine(_workDir, "corrupt.prereimport-backup.zip");
            File.WriteAllText(zipPath, "this is definitely not a zip archive");

            PreImportBackupReadResult result = PreImportBackupCodec.ReadFromZip(zipPath);

            Assert.IsFalse(result.Succeeded, "a corrupt zip must fail cleanly, not throw");
            Assert.IsNotEmpty(result.Errors, "the failure is surfaced in Errors. Got none.");
            Assert.IsNull(result.Backup);
        }

        [TestMethod]
        public void ReadFromZip_ZipWithoutManifest_FailsClean()
        {
            string zipPath = Path.Combine(_workDir, "no-manifest.prereimport-backup.zip");
            using (FileStream stream = new FileStream(zipPath, FileMode.Create))
            using (ZipArchive archive = new ZipArchive(stream, ZipArchiveMode.Create))
            {
                ZipArchiveEntry entry = archive.CreateEntry("hello.txt");
                using (Stream entryStream = entry.Open())
                using (StreamWriter writer = new StreamWriter(entryStream))
                {
                    writer.Write("not a backup");
                }
            }

            PreImportBackupReadResult result = PreImportBackupCodec.ReadFromZip(zipPath);

            Assert.IsFalse(result.Succeeded);
            Assert.IsNotEmpty(result.Errors);
            Assert.Contains("backup.json", string.Join(" ; ", result.Errors),
                "the error names the missing manifest. Got: " + string.Join(" ; ", result.Errors));
        }

        [TestMethod]
        public void ReadFromZip_ForeignVersionManifest_FailsClean_WithVersionMessage()
        {
            // The formatVersion gate must hold through the zip too (plan §6.2 style).
            PreImportBackup backup = PreImportBackupCodec.Capture(BuildProject(), targetFile: null);
            string json = PreImportBackupCodec.Serialize(backup);
            json = json.Replace("\"formatVersion\": 1", "\"formatVersion\": 99");

            string zipPath = Path.Combine(_workDir, "foreign-version.prereimport-backup.zip");
            using (FileStream stream = new FileStream(zipPath, FileMode.Create))
            using (ZipArchive archive = new ZipArchive(stream, ZipArchiveMode.Create))
            {
                ZipArchiveEntry entry = archive.CreateEntry("backup.json");
                using (Stream entryStream = entry.Open())
                using (StreamWriter writer = new StreamWriter(entryStream))
                {
                    writer.Write(json);
                }
            }

            PreImportBackupReadResult result = PreImportBackupCodec.ReadFromZip(zipPath);

            Assert.IsFalse(result.Succeeded, "a foreign formatVersion must be refused");
            Assert.IsNotEmpty(result.Errors);
            Assert.Contains("formatVersion", string.Join(" ; ", result.Errors),
                "the error names the version gate. Got: " + string.Join(" ; ", result.Errors));
            Assert.IsNull(result.Backup, "no partial backup on refusal");
        }

        #endregion

        #region path

        [TestMethod]
        public void BackupPathFor_AppendsPrereImportSuffix()
        {
            // Plan step 4's literal name: <project>.prereimport-backup.zip beside the project file.
            Assert.AreEqual(@"C:\projects\demo.pj.prereimport-backup.zip",
                PreImportBackupCodec.BackupPathFor(@"C:\projects\demo.pj"));
        }

        [TestMethod]
        public void BackupPathFor_Null_ThrowsArgumentNullException()
        {
            var ex = Assert.Throws<ArgumentNullException>(() => PreImportBackupCodec.BackupPathFor(null));
            Assert.AreEqual("projectPath", ex.ParamName);
        }

        [TestMethod]
        [DataRow("")]
        [DataRow("   ")]
        public void BackupPathFor_Blank_ThrowsArgumentException(string path)
        {
            Assert.Throws<ArgumentException>(() => PreImportBackupCodec.BackupPathFor(path));
        }

        #endregion
    }
}
