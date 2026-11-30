using System;
using System.Collections.Generic;

using CommonVersionInfo;
using Microsoft.VisualStudio.TestTools.UnitTesting;

using LutheRun.ReImport;
using Xenon.SlideAssembly;

namespace LutheRun.ReImport.Tests
{
    /// <summary>
    /// W4.2 — <see cref="ProjectWriter"/> (feature-implementation-plan.md §D6.5 step 5; work item
    /// row :472): the UI-free re-import write path with REPLACE semantics — the merged text
    /// replaces the target file's current content (main → <c>SourceCode</c>, extra →
    /// <c>ExtraSourceFiles[key]</c>, creating the entry when absent). This is deliberately NOT
    /// the skip-if-exists <c>AddXenonFileToProj</c> (SlideCreater\MainWindow.xaml.cs:2433): that
    /// guard would silently no-op the re-import on any target that already exists.
    /// <para>
    /// Coverage:
    /// <list type="bullet">
    /// <item><b>Main targets</b> — null, blank, and the exact app name "main.xenon" all write
    /// <c>SourceCode</c>; a case variant ("Main.xenon") is an ExtraSourceFiles key, mirroring the
    /// app's ordinal file-name machinery (SourceEditorTabManager.defaults, UpdateEditorTreeView).</item>
    /// <item><b>Extra targets</b> — a new key creates the entry (<c>CreatedNewFile</c>); an existing
    /// key is REPLACED in place (the W4.2 contract that contrasts with AddXenonFileToProj); other
    /// entries are untouched (same values, same dictionary instance).</item>
    /// <item><b>Byte-exactness</b> — the written text is the SAME string reference the caller
    /// passed (no copy), so the byte-exactness the merge built survives the write.</item>
    /// <item><b>Input guards</b> — null project, empty text, and a null <c>ExtraSourceFiles</c>
    /// fail cleanly (populated <c>Errors</c>, no throw, NO mutation — the project stays
    /// byte-identical, so a failed write is safe to retry or roll back, plan §D6.5 step 4).</item>
    /// </list>
    /// </summary>
    [TestClass]
    public class ProjectWriterTests
    {
        public TestContext TestContext { get; set; }

        [ClassInitialize]
        public static void InitializeClass(TestContext _)
        {
            // The Project ctor (Project.cs:117) calls XenonLayoutManager.LoadDefaults, which
            // dereferences Versioning.Version (XenonLayoutManager.cs:299) — null in a bare test
            // host => NullReferenceException before any write work. Mirror production's
            // 2.1.0.6-Debug (SlideCreater\version.json). Same pin as CompileGateTests.
            Xenon.Versioning.Versioning.SetVersion(new BuildVersion(2, 1, 0, 6, "Debug"));
        }

        #region helpers

        /// <summary>A live project with a main source and one pre-existing extra file.</summary>
        static Project BuildProject()
        {
            var proj = new Project(false, false)
            {
                SourceCode = "OLD MAIN TEXT",
            };
            proj.ExtraSourceFiles["other.xenon"] = "OTHER EXTRA TEXT";
            return proj;
        }

        #endregion

        #region main targets

        [TestMethod]
        public void MainTarget_NullTargetFile_WritesSourceCode()
        {
            var proj = BuildProject();

            ProjectWriteResult result = ProjectWriter.Write(proj, targetFile: null, mergedText: "MERGED MAIN");

            Assert.IsTrue(result.Succeeded, "a main write must succeed. Errors: " + string.Join(" ; ", result.Errors));
            Assert.AreEqual("MERGED MAIN", proj.SourceCode);
            Assert.AreEqual("main.xenon", result.Target, "the result names the app's canonical main file");
            Assert.AreEqual("OLD MAIN TEXT", result.PreviousText, "the pre-write text is captured for W4.3's backup");
            Assert.IsFalse(result.CreatedNewFile, "a main write is never a 'new file'");
            Assert.HasCount(0, result.Errors, "no errors expected. Got: " + string.Join(" ; ", result.Errors));
        }

        [TestMethod]
        [DataRow("")]
        [DataRow("   ")]
        public void MainTarget_BlankTargetFile_WritesSourceCode(string blank)
        {
            var proj = BuildProject();

            ProjectWriteResult result = ProjectWriter.Write(proj, targetFile: blank, mergedText: "MERGED MAIN");

            Assert.IsTrue(result.Succeeded, "a blank target means the main file. Errors: " + string.Join(" ; ", result.Errors));
            Assert.AreEqual("MERGED MAIN", proj.SourceCode);
            Assert.AreEqual("main.xenon", result.Target);
        }

        [TestMethod]
        public void MainTarget_MainXenonName_WritesSourceCode_ExtrasUntouched()
        {
            var proj = BuildProject();
            Dictionary<string, string> extrasBefore = proj.ExtraSourceFiles;

            ProjectWriteResult result = ProjectWriter.Write(proj, targetFile: "main.xenon", mergedText: "MERGED MAIN");

            Assert.IsTrue(result.Succeeded, "a 'main.xenon' write must succeed. Errors: " + string.Join(" ; ", result.Errors));
            Assert.AreEqual("MERGED MAIN", proj.SourceCode, "'main.xenon' is the app's canonical main name");
            Assert.AreSame(extrasBefore, proj.ExtraSourceFiles, "a main write must not replace the extras dictionary");
            Assert.AreEqual("OTHER EXTRA TEXT", proj.ExtraSourceFiles["other.xenon"], "a main write leaves extra files untouched");
            Assert.IsFalse(result.CreatedNewFile);
        }

        [TestMethod]
        public void MainTarget_CaseVariantName_IsAnExtraFile()
        {
            // The app's machinery compares file names ordinally (SourceEditorTabManager.defaults
            // uses the default Dictionary<string, T> comparer = StringComparer.Ordinal;
            // UpdateEditorTreeView tests != "main.xenon"), so "Main.xenon" is an ExtraSourceFiles
            // key in the app's eyes — and the write must put the text where the app looks for it.
            var proj = BuildProject();

            ProjectWriteResult result = ProjectWriter.Write(proj, targetFile: "Main.xenon", mergedText: "MERGED");

            Assert.IsTrue(result.Succeeded, "a case-variant target is a valid extra-file key. Errors: " + string.Join(" ; ", result.Errors));
            Assert.AreEqual("OLD MAIN TEXT", proj.SourceCode, "the real main file must stay untouched");
            Assert.AreEqual("MERGED", proj.ExtraSourceFiles["Main.xenon"], "the text lands in the extra file the app would show for that name");
            Assert.AreEqual("Main.xenon", result.Target);
            Assert.IsTrue(result.CreatedNewFile, "the entry did not previously exist");
        }

        #endregion

        #region extra targets

        [TestMethod]
        public void ExtraTarget_NewKey_CreatesEntry_OtherEntriesUntouched()
        {
            var proj = BuildProject();
            Dictionary<string, string> extrasBefore = proj.ExtraSourceFiles;

            ProjectWriteResult result = ProjectWriter.Write(proj, targetFile: "LSBImport.xenon", mergedText: "MERGED EXTRA");

            Assert.IsTrue(result.Succeeded, "a new-extra write must succeed. Errors: " + string.Join(" ; ", result.Errors));
            Assert.AreEqual("LSBImport.xenon", result.Target);
            Assert.AreEqual("MERGED EXTRA", proj.ExtraSourceFiles["LSBImport.xenon"]);
            Assert.IsTrue(result.CreatedNewFile, "the entry did not previously exist");
            Assert.AreEqual("", result.PreviousText, "a new entry has no previous text");
            Assert.AreSame(extrasBefore, proj.ExtraSourceFiles, "the existing dictionary is mutated in place (other holders see the update)");
            Assert.AreEqual("OTHER EXTRA TEXT", proj.ExtraSourceFiles["other.xenon"], "other entries are untouched");
            Assert.AreEqual("OLD MAIN TEXT", proj.SourceCode, "an extra write leaves the main file untouched");
        }

        [TestMethod]
        public void ExtraTarget_ExistingKey_ReplacesInPlace()
        {
            // THE W4.2 contract (plan §D6.5 step 5 / row :472): the write REPLACES the target
            // entry. Under the skip-if-exists AddXenonFileToProj guard this write would be a
            // silent no-op (the re-import delivered nothing) — exactly the anti-pattern the
            // plan names. Here the pre-existing text is captured (PreviousText feeds W4.3's
            // backup) and then replaced.
            var proj = BuildProject();
            proj.ExtraSourceFiles["LSBImport.xenon"] = "STALE PREVIOUS MERGE";

            ProjectWriteResult result = ProjectWriter.Write(proj, targetFile: "LSBImport.xenon", mergedText: "FRESH MERGE");

            Assert.IsTrue(result.Succeeded, "a replace write must succeed. Errors: " + string.Join(" ; ", result.Errors));
            Assert.AreEqual("FRESH MERGE", proj.ExtraSourceFiles["LSBImport.xenon"], "the existing entry is REPLACED, not skipped");
            Assert.IsFalse(result.CreatedNewFile, "the entry already existed — this is a replace");
            Assert.AreEqual("STALE PREVIOUS MERGE", result.PreviousText, "the pre-write text is captured for W4.3's backup");
        }

        #endregion

        #region byte-exactness

        [TestMethod]
        public void Write_Main_IsByteExact_SameStringReference()
        {
            var proj = BuildProject();
            const string Merged = "MERGED MAIN \r\nWITH CRLFS AND \"quotes\"";

            ProjectWriteResult result = ProjectWriter.Write(proj, targetFile: null, mergedText: Merged);

            Assert.IsTrue(result.Succeeded);
            Assert.AreSame(Merged, proj.SourceCode, "the write assigns the caller's string — no copy, no re-encoding");
        }

        [TestMethod]
        public void Write_Extra_IsByteExact_SameStringReference()
        {
            var proj = BuildProject();
            const string Merged = "MERGED EXTRA \r\nWITH CRLFS AND \"quotes\"";

            ProjectWriteResult result = ProjectWriter.Write(proj, targetFile: "LSBImport.xenon", mergedText: Merged);

            Assert.IsTrue(result.Succeeded);
            Assert.AreSame(Merged, proj.ExtraSourceFiles["LSBImport.xenon"], "the write assigns the caller's string — no copy, no re-encoding");
        }

        #endregion

        #region input guards

        [TestMethod]
        public void NullProject_FailsClean_NoThrow()
        {
            ProjectWriteResult result = ProjectWriter.Write(null, targetFile: null, mergedText: "MERGED MAIN");

            Assert.IsFalse(result.Succeeded, "a null project must fail");
            Assert.HasCount(1, result.Errors, "exactly one error expected. Got: " + string.Join(" ; ", result.Errors));
            Assert.Contains("no project", result.Errors[0], "the error names the missing project. Got: " + result.Errors[0]);
        }

        [TestMethod]
        [DataRow(null)]
        [DataRow("")]
        [DataRow("   ")]
        public void EmptyText_FailsClean_NoMutation(string text)
        {
            var proj = BuildProject();
            string mainBefore = proj.SourceCode;
            string extraBefore = proj.ExtraSourceFiles["other.xenon"];
            int extraCountBefore = proj.ExtraSourceFiles.Count;

            ProjectWriteResult main = ProjectWriter.Write(proj, targetFile: null, mergedText: text);
            ProjectWriteResult extra = ProjectWriter.Write(proj, targetFile: "LSBImport.xenon", mergedText: text);

            Assert.IsFalse(main.Succeeded, "an empty main write must fail");
            Assert.IsFalse(extra.Succeeded, "an empty extra write must fail");
            Assert.IsNotEmpty(main.Errors, "the failure is surfaced in Errors, not thrown");
            Assert.IsNotEmpty(extra.Errors, "the failure is surfaced in Errors, not thrown");
            Assert.AreEqual(mainBefore, proj.SourceCode, "no mutation on failure");
            Assert.AreEqual(extraBefore, proj.ExtraSourceFiles["other.xenon"], "no mutation on failure");
            Assert.HasCount(extraCountBefore, proj.ExtraSourceFiles, "no new entry on failure");
        }

        [TestMethod]
        public void NullExtraSourceFiles_ExtraTarget_FailsClean_NoMutation()
        {
            // A null ExtraSourceFiles is an inconsistent project state (TrustySave always
            // initializes it, Xenon\SaveLoad\TrustySave.cs:71). The writer fails cleanly —
            // surfacing the state — rather than silently inventing a dictionary.
            var proj = BuildProject();
            proj.ExtraSourceFiles = null;
            string mainBefore = proj.SourceCode;

            ProjectWriteResult result = ProjectWriter.Write(proj, targetFile: "LSBImport.xenon", mergedText: "MERGED");

            Assert.IsFalse(result.Succeeded, "a null ExtraSourceFiles must fail cleanly");
            Assert.HasCount(1, result.Errors, "exactly one error expected. Got: " + string.Join(" ; ", result.Errors));
            Assert.Contains("ExtraSourceFiles is null", result.Errors[0], "the error names the inconsistent state. Got: " + result.Errors[0]);
            Assert.IsNull(proj.ExtraSourceFiles, "no dictionary was invented");
            Assert.AreEqual(mainBefore, proj.SourceCode, "no mutation on failure");
        }

        [TestMethod]
        public void NullProject_ExtraTarget_FailsClean_NoThrow()
        {
            ProjectWriteResult result = ProjectWriter.Write(null, targetFile: "LSBImport.xenon", mergedText: "MERGED");

            Assert.IsFalse(result.Succeeded, "a null project must fail");
            Assert.HasCount(1, result.Errors);
        }

        #endregion

        #region WriteBatch (reimport-multifile.plan.md D6)

        /// <summary>A live project with a main source and two pre-existing aux files.</summary>
        static Project BuildMultiFileProject()
        {
            var proj = new Project(false, false)
            {
                SourceCode = "OLD MAIN TEXT",
            };
            proj.ExtraSourceFiles["a-panels.xenon"] = "A OLD";
            proj.ExtraSourceFiles["b-panels.xenon"] = "B OLD";
            return proj;
        }

        [TestMethod]
        public void WriteBatch_MainOnly_MirrorsTheSingleFileWrite()
        {
            // Regression gate (D6): a batch carrying only the main file is byte-identical to the
            // old single-target write — same final text, same pre-write capture, same reference.
            var projA = BuildProject();
            var projB = BuildProject();
            string mergedText = "MERGED MAIN";

            ProjectWriteResult single = ProjectWriter.Write(projA, targetFile: ReImportTargets.MainFile, mergedText: mergedText);
            ProjectBatchWriteResult batch = ProjectWriter.WriteBatch(
                projB,
                new Dictionary<string, string>(StringComparer.Ordinal) { [ReImportTargets.MainFile] = mergedText },
                null);

            Assert.IsTrue(single.Succeeded, "the single write succeeds. Errors: " + string.Join(" ; ", single.Errors));
            Assert.IsTrue(batch.Succeeded, "the main-only batch succeeds. Errors: " + string.Join(" ; ", batch.Errors));
            Assert.AreEqual(projA.SourceCode, projB.SourceCode, "the final main text is byte-identical across both paths");
            Assert.AreSame(mergedText, projB.SourceCode, "the batch assigns the caller's string — no copy");
            ProjectWriteResult mainEntry = batch.Files.Single(f => f != null && f.Target == ReImportTargets.MainFile);
            Assert.AreEqual(single.PreviousText, mainEntry.PreviousText, "the pre-write capture matches the single write");
            Assert.IsFalse(mainEntry.SkippedUnchanged, "a changed main file is written, not skipped");
        }

        [TestMethod]
        public void WriteBatch_WritesChangedFiles_SkipsUnchanged_KeepsExistingReference()
        {
            // D6: only files whose outcome differs from CURRENT are written; an unchanged file
            // keeps its EXISTING string reference (no copy, no reference churn — the byte-exactness
            // rail) and is recorded as SkippedUnchanged.
            var proj = BuildMultiFileProject();
            string aOld = "A OLD";
            string mainNew = "MAIN NEW";

            ProjectBatchWriteResult batch = ProjectWriter.WriteBatch(
                proj,
                new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    ["main.xenon"] = mainNew,
                    ["a-panels.xenon"] = aOld, // unchanged → skipped
                    ["b-panels.xenon"] = "B NEW", // changed → written
                },
                null);

            Assert.IsTrue(batch.Succeeded, "Errors: " + string.Join(" ; ", batch.Errors));
            Assert.AreEqual(mainNew, proj.SourceCode, "the changed main file was written");
            Assert.AreSame(aOld, proj.ExtraSourceFiles["a-panels.xenon"], "the unchanged aux file keeps its existing reference");
            Assert.AreEqual("B NEW", proj.ExtraSourceFiles["b-panels.xenon"], "the changed aux file was replaced in place");

            // One result PER INPUT FILE (in Ordinal key order), each carrying its own flags.
            CollectionAssert.AreEqual(
                new[] { "a-panels.xenon", "b-panels.xenon", "main.xenon" },
                batch.Files.Select(f => f.Target).ToList(),
                "the per-file results are in Ordinal key order");
            ProjectWriteResult a = batch.Files.Single(f => f.Target == "a-panels.xenon");
            Assert.IsTrue(a.SkippedUnchanged, "the unchanged file is flagged SkippedUnchanged");
            Assert.IsTrue(a.Succeeded, "a skip is still a success (the outcome is identical)");
            ProjectWriteResult b = batch.Files.Single(f => f.Target == "b-panels.xenon");
            Assert.IsFalse(b.SkippedUnchanged);
            Assert.AreEqual("B OLD", b.PreviousText, "the pre-write text is captured per file");
        }

        [TestMethod]
        public void WriteBatch_Deletions_RemoveKeys_ListedInDeleted_MainKeyIgnored_AbsentKeyNotListed()
        {
            // D6: deletion = remove the ExtraSourceFiles key. A main key in the deletions is
            // ignored (the main file is never deletable); a key that was already absent removes
            // nothing and is not listed.
            var proj = BuildProject();
            proj.ExtraSourceFiles["gone.xenon"] = "GONE";

            ProjectBatchWriteResult batch = ProjectWriter.WriteBatch(
                proj,
                new Dictionary<string, string>(StringComparer.Ordinal) { ["main.xenon"] = "MAIN NEW" },
                new List<string> { "gone.xenon", ReImportTargets.MainFile, "absent.xenon" });

            Assert.IsTrue(batch.Succeeded, "Errors: " + string.Join(" ; ", batch.Errors));
            CollectionAssert.AreEqual(new[] { "gone.xenon" }, batch.Deleted, "only the key actually removed is listed");
            Assert.IsFalse(proj.ExtraSourceFiles.ContainsKey("gone.xenon"), "the deleted key is gone from ExtraSourceFiles");
            Assert.AreEqual("OTHER EXTRA TEXT", proj.ExtraSourceFiles["other.xenon"], "untouched extras survive");
            Assert.AreEqual("MAIN NEW", proj.SourceCode, "a main deletion request never touches SourceCode");
        }

        [TestMethod]
        public void WriteBatch_NewAuxFile_CreatedNewFileTrue()
        {
            // D6: an ADDED aux file (adopted by default) lands as a new ExtraSourceFiles entry —
            // the CreatedNewFile flag the UI's per-file summary reads.
            var proj = BuildProject();

            ProjectBatchWriteResult batch = ProjectWriter.WriteBatch(
                proj,
                new Dictionary<string, string>(StringComparer.Ordinal) { ["new-panels.xenon"] = "NP1" },
                null);

            Assert.IsTrue(batch.Succeeded, "Errors: " + string.Join(" ; ", batch.Errors));
            Assert.AreEqual("NP1", proj.ExtraSourceFiles["new-panels.xenon"], "the new aux file was created");
            ProjectWriteResult entry = batch.Files.Single(f => f.Target == "new-panels.xenon");
            Assert.IsTrue(entry.CreatedNewFile, "a previously absent key is a new file");
            Assert.AreEqual("", entry.PreviousText, "a new file has no pre-write text");
        }

        [TestMethod]
        public void WriteBatch_EmptyAuxText_IsALegalWrite()
        {
            // D6: an empty AUX text is a legal write (the user emptied the file) — unlike the
            // single-file guard, which protects the main file.
            var proj = BuildProject();
            proj.ExtraSourceFiles["emptied.xenon"] = "WAS SOMETHING";

            ProjectBatchWriteResult batch = ProjectWriter.WriteBatch(
                proj,
                new Dictionary<string, string>(StringComparer.Ordinal) { ["emptied.xenon"] = "" },
                null);

            Assert.IsTrue(batch.Succeeded, "an empty aux write must succeed. Errors: " + string.Join(" ; ", batch.Errors));
            Assert.AreEqual("", proj.ExtraSourceFiles["emptied.xenon"], "the file was emptied in place");
        }

        [TestMethod]
        public void WriteBatch_EmptyMainText_FailsTheWholeBatch_NoMutation()
        {
            // The single-file G7 guard, generalized: an empty MAIN text fails the batch (nothing to
            // write) and writes NOTHING — mirroring the single-file contract.
            var proj = BuildMultiFileProject();

            ProjectBatchWriteResult batch = ProjectWriter.WriteBatch(
                proj,
                new Dictionary<string, string>(StringComparer.Ordinal) { ["main.xenon"] = "" },
                null);

            Assert.IsFalse(batch.Succeeded, "an empty main text must fail the batch");
            Assert.IsNotEmpty(batch.Errors, "the failure is surfaced in Errors, not thrown");
            Assert.AreEqual("OLD MAIN TEXT", proj.SourceCode, "no mutation on failure");
            Assert.AreEqual("A OLD", proj.ExtraSourceFiles["a-panels.xenon"], "no mutation on failure");
        }

        [TestMethod]
        public void WriteBatch_NullProject_FailsClean_NoThrow()
        {
            ProjectBatchWriteResult batch = ProjectWriter.WriteBatch(
                null,
                new Dictionary<string, string>(StringComparer.Ordinal) { ["main.xenon"] = "X" },
                null);

            Assert.IsFalse(batch.Succeeded, "a null project must fail");
            Assert.HasCount(1, batch.Errors, "exactly one error expected. Got: " + string.Join(" ; ", batch.Errors));
            Assert.Contains("no project", batch.Errors[0], "the error names the missing project. Got: " + batch.Errors[0]);
        }

        [TestMethod]
        public void WriteBatch_NullExtraSourceFiles_WithAnExtraTarget_FailsClean_NoMutation()
        {
            // The single-file guard, generalized: a null ExtraSourceFiles is an inconsistent project
            // state — the batch fails cleanly (writing NOTHING) instead of inventing a dictionary.
            var proj = BuildProject();
            proj.ExtraSourceFiles = null;
            string mainBefore = proj.SourceCode;

            ProjectBatchWriteResult batch = ProjectWriter.WriteBatch(
                proj,
                new Dictionary<string, string>(StringComparer.Ordinal) { ["LSBImport.xenon"] = "MERGED" },
                null);

            Assert.IsFalse(batch.Succeeded, "a null ExtraSourceFiles must fail cleanly");
            Assert.HasCount(1, batch.Errors, "exactly one error expected. Got: " + string.Join(" ; ", batch.Errors));
            Assert.Contains("ExtraSourceFiles is null", batch.Errors[0], "the error names the inconsistent state. Got: " + batch.Errors[0]);
            Assert.IsNull(proj.ExtraSourceFiles, "no dictionary was invented");
            Assert.AreEqual(mainBefore, proj.SourceCode, "nothing was written (batch-level guard)");
        }

        [TestMethod]
        public void WriteBatch_FilesAreInOrdinalKeyOrder_RegardlessOfInputOrder()
        {
            // The input dictionary's order is unspecified — the batch sorts its per-file results
            // Ordinal so consumers (the UI summary, the tests) see a deterministic order.
            var proj = BuildProject();

            ProjectBatchWriteResult batch = ProjectWriter.WriteBatch(
                proj,
                new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    ["z-panels.xenon"] = "Z",
                    ["main.xenon"] = "MAIN NEW",
                    ["a-panels.xenon"] = "A",
                },
                null);

            Assert.IsTrue(batch.Succeeded, "Errors: " + string.Join(" ; ", batch.Errors));
            CollectionAssert.AreEqual(
                new[] { "a-panels.xenon", "main.xenon", "z-panels.xenon" },
                batch.Files.Select(f => f.Target).ToList(),
                "the per-file results are Ordinal-sorted");
        }

        #endregion
    }
}
