using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;

using CommonVersionInfo;
using Microsoft.VisualStudio.TestTools.UnitTesting;

using LutheRun.ReImport;
using Xenon.AssetManagment;
using Xenon.SlideAssembly;

namespace LutheRun.ReImport.Tests
{
    /// <summary>
    /// W4.5 — <see cref="AssetApplier"/> (feature-implementation-plan.md §D6.2 step 2, work item row :475):
    /// the UI-free asset-apply step of the re-import merge. It materializes the W3.3
    /// <see cref="AssetDelta"/> in the live <see cref="Project"/>:
    /// <list type="bullet">
    /// <item><b>Added</b> — created from the run's staged bitmaps with EXACTLY the
    /// <see cref="Project.CreateImageAsset"/> field shape (Project.cs:187-209): fresh
    /// <c>Guid</c>, <c>OriginalPath</c> = the source URL, <c>LoadedTempPath</c> =
    /// <c>{LoadTmpPath}\assets\{last URL segment}</c>, <c>Type</c> = Image, <c>Extension</c>
    /// from the URL, <c>Group</c> = the staged group ("LSB" for imports). The applier mirrors
    /// the convention instead of calling the method: its catch-all swallows every failure
    /// (Project.cs:205-207) and it cannot serve Replaced (it always mints a fresh asset).</item>
    /// <item><b>Replaced</b> — the new bitmap is saved and the EXISTING
    /// <see cref="ProjectAsset"/> is re-pointed at it IN PLACE (same instance — every other
    /// holder sees it), keeping <c>Name</c> and <c>Id</c> so existing references stay valid
    /// (R4: "replace-by-name keeps ProjectAsset.Id stable"); <c>Group</c>, <c>Type</c>,
    /// <c>Extension</c>, <c>InternalDisplayName</c> and <c>OriginalPath</c> are untouched.</item>
    /// <item><b>Orphans</b> — REPORT ONLY (NG4: v1 is backup-only restore, no auto-delete; the
    /// applier never deletes, and the project is untouched by them).</item>
    /// </list>
    /// <para>
    /// The never-throw, per-asset-degrade contract (R8: "merge can proceed … — never a hard
    /// fail") is pinned throughout: a failed asset is named in <c>Errors</c> and skipped while
    /// the other assets apply; each failure mode (null project, null delta, no staged bitmap,
    /// null-bitmap soft-fail, blank URL, blank <c>LoadTmpPath</c>, a name that would duplicate)
    /// leaves that asset's state untouched.
    /// </para>
    /// <para>
    /// <see cref="Project"/> construction requires the production version pin (the ctor calls
    /// <c>XenonLayoutManager.LoadDefaults</c>, which dereferences <c>Versioning.Version</c>) —
    /// same pin as ProjectWriterTests/PreImportBackupTests. Projects that save assets are built
    /// with <c>new Project(true, false)</c> (the production pattern, TrustySave.cs:33), which
    /// gives them a real <c>LoadTmpPath</c> + <c>assets\</c> folder; <c>adddefaultassets: false</c>
    /// keeps the asset list empty.
    /// </para>
    /// </summary>
    [TestClass]
    public class AssetApplierTests
    {
        public TestContext TestContext { get; set; }

        static readonly List<string> TempDirs = new List<string>();
        static readonly List<Bitmap> Bitmaps = new List<Bitmap>();

        [ClassInitialize]
        public static void InitializeClass(TestContext _)
        {
            // The Project ctor (Project.cs:117) calls XenonLayoutManager.LoadDefaults, which
            // dereferences Versioning.Version (XenonLayoutManager.cs:299) — null in a bare test
            // host => NullReferenceException before any apply work. Mirror production's
            // 2.1.0.6-Debug (SlideCreater\version.json). Same pin as ProjectWriterTests.
            Xenon.Versioning.Versioning.SetVersion(new BuildVersion(2, 1, 0, 6, "Debug"));
        }

        [ClassCleanup]
        public static void CleanupClass()
        {
            foreach (Bitmap bmp in Bitmaps)
            {
                try
                {
                    bmp.Dispose();
                }
                catch
                {
                    // best effort
                }
            }
            Bitmaps.Clear();

            foreach (string dir in TempDirs)
            {
                try
                {
                    Directory.Delete(dir, true);
                }
                catch
                {
                    // best-effort cleanup
                }
            }
        }

        #region helpers

        static string NewTempDir()
        {
            string dir = Path.Combine(Path.GetTempPath(), "lsbimport_w45_tests_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            TempDirs.Add(dir);
            return dir;
        }

        /// <summary>
        /// A project with a REAL temp asset store (<c>LoadTmpPath</c> + <c>assets\</c> created by
        /// the ctor — the production pattern, TrustySave.cs:33) and an empty asset list.
        /// </summary>
        static Project NewProjectWithAssetStore()
        {
            var proj = new Project(true, false);
            TempDirs.Add(proj.LoadTmpPath);
            return proj;
        }

        /// <summary>A 1x1 bitmap with a solid center pixel (tracked for disposal); distinct colors give distinct PNG bytes.</summary>
        static Bitmap Bitmap1x1(Color color)
        {
            var bmp = new Bitmap(1, 1, PixelFormat.Format32bppArgb);
            bmp.SetPixel(0, 0, color);
            Bitmaps.Add(bmp);
            return bmp;
        }

        static StagedAsset Staged(Bitmap bitmap, string url, string group = "LSB")
        {
            return new StagedAsset { Bitmap = bitmap, Url = url, Group = group };
        }

        static Dictionary<string, StagedAsset> StagedAssets(params (string name, StagedAsset asset)[] entries)
        {
            var dict = new Dictionary<string, StagedAsset>(StringComparer.Ordinal);
            foreach ((string name, StagedAsset asset) e in entries)
            {
                dict[e.name] = e.asset;
            }
            return dict;
        }

        /// <summary>A group-LSB asset; when <paramref name="currentFileBytes"/> is given, a real file of those bytes backs its CurrentPath.</summary>
        static ProjectAsset ExistingAsset(string name, byte[]? currentFileBytes = null)
        {
            var asset = new ProjectAsset
            {
                Id = Guid.NewGuid(),
                Name = name,
                Group = "LSB",
                Type = AssetType.Image,
                Extension = ".png",
                OriginalPath = "https://cdn.example.com/hymns/" + name.ToLowerInvariant() + ".png",
            };
            if (currentFileBytes != null)
            {
                asset.LoadedTempPath = Path.Combine(NewTempDir(), name + ".png");
                File.WriteAllBytes(asset.LoadedTempPath, currentFileBytes);
            }
            return asset;
        }

        static string Sha256File(string path)
        {
            return AssetDeltaResolver.Sha256Hex(File.ReadAllBytes(path));
        }

        #endregion

        #region guards

        [TestMethod]
        public void NullProject_FailsClean_NoThrow()
        {
            var staged = StagedAssets(("Alpha", Staged(Bitmap1x1(Color.Red), "https://cdn.example.com/a.png")));

            AssetApplyResult result = AssetApplier.Apply(null, new AssetDelta { Added = new List<string> { "Alpha" } }, staged);

            Assert.IsFalse(result.Succeeded, "a null project must fail");
            Assert.HasCount(1, result.Errors, "exactly one error expected. Got: " + string.Join(" ; ", result.Errors));
            Assert.Contains("no project", result.Errors[0], "the error names the missing project. Got: " + result.Errors[0]);
            Assert.AreEqual(0, result.AddedApplied);
            Assert.AreEqual(0, result.ReplacedApplied);
        }

        [TestMethod]
        public void NullDelta_FailsClean_NoMutation()
        {
            var proj = NewProjectWithAssetStore();
            proj.Assets.Add(ExistingAsset("Alpha"));

            AssetApplyResult result = AssetApplier.Apply(proj, null, StagedAssets());

            Assert.IsFalse(result.Succeeded, "a null delta must fail");
            Assert.HasCount(1, result.Errors, "exactly one error expected. Got: " + string.Join(" ; ", result.Errors));
            Assert.Contains("no asset delta", result.Errors[0], "the error names the missing delta. Got: " + result.Errors[0]);
            Assert.HasCount(1, proj.Assets, "no mutation on failure");
        }

        [TestMethod]
        public void EmptyDelta_Succeeds_NoMutation()
        {
            var proj = NewProjectWithAssetStore();
            proj.Assets.Add(ExistingAsset("Alpha"));

            AssetApplyResult result = AssetApplier.Apply(proj, new AssetDelta(), StagedAssets());

            Assert.IsTrue(result.Succeeded, "an empty delta applies cleanly. Errors: " + string.Join(" ; ", result.Errors));
            Assert.HasCount(0, result.Errors);
            Assert.AreEqual(0, result.AddedApplied);
            Assert.AreEqual(0, result.ReplacedApplied);
            Assert.HasCount(0, result.Orphans);
            Assert.HasCount(1, proj.Assets, "the project is untouched");
        }

        #endregion

        #region orphans (NG4 — report only)

        [TestMethod]
        public void Orphans_PassThrough_ReportOnly_ProjectUntouched()
        {
            var proj = NewProjectWithAssetStore();
            var alpha = ExistingAsset("Alpha");
            var banner = ExistingAsset("OldBanner");
            proj.Assets.Add(alpha);
            proj.Assets.Add(banner);

            var delta = new AssetDelta { Orphans = new List<string> { "OldBanner" } };

            AssetApplyResult result = AssetApplier.Apply(proj, delta, StagedAssets());

            Assert.IsTrue(result.Succeeded, "orphans are report-only — not a failure. Errors: " + string.Join(" ; ", result.Errors));
            CollectionAssert.AreEqual(new[] { "OldBanner" }, result.Orphans.ToArray(), "the orphans carry through to the post-merge report");
            Assert.HasCount(2, proj.Assets, "NG4: the applier never deletes — the orphan asset remains in the project");
            Assert.AreSame(banner, proj.Assets[1], "the orphan asset is untouched");
            Assert.AreEqual(0, result.AddedApplied);
            Assert.AreEqual(0, result.ReplacedApplied);
        }

        #endregion

        #region added

        [TestMethod]
        public void Added_CreatesAsset_CreateImageAssetFieldShape()
        {
            var proj = NewProjectWithAssetStore();
            const string Url = "https://cdn.example.com/hymns/alpha.png";
            var staged = StagedAssets(("Alpha", Staged(Bitmap1x1(Color.Red), Url)));

            AssetApplyResult result = AssetApplier.Apply(proj, new AssetDelta { Added = new List<string> { "Alpha" } }, staged);

            Assert.IsTrue(result.Succeeded, "the Added apply must succeed. Errors: " + string.Join(" ; ", result.Errors));
            Assert.AreEqual(1, result.AddedApplied);
            Assert.HasCount(1, proj.Assets);

            ProjectAsset asset = proj.Assets[0];
            Assert.AreNotEqual(Guid.Empty, asset.Id, "a fresh Guid is minted (CreateImageAsset, Project.cs:195)");
            Assert.AreEqual("Alpha", asset.Name);
            Assert.AreEqual(Url, asset.OriginalPath, "OriginalPath = the source URL (Project.cs:198)");
            Assert.AreEqual(AssetType.Image, asset.Type, "Type = Image (Project.cs:199)");
            Assert.AreEqual(".png", asset.Extension, "Extension = Path.GetExtension(url) (Project.cs:200)");
            Assert.AreEqual("LSB", asset.Group, "group 'LSB' for imports (plan §D6.2)");

            // The CreateImageAsset save convention (Project.cs:189): {LoadTmpPath}\assets\{last URL segment}.
            string expected = Path.Combine(proj.LoadTmpPath, "assets", "alpha.png");
            Assert.AreEqual(expected, asset.LoadedTempPath, "the staged bitmap is saved under the CreateImageAsset convention");
            Assert.IsTrue(File.Exists(asset.LoadedTempPath), "the saved file must exist (the panel and the save path read CurrentPath)");
            Assert.AreEqual(expected, asset.CurrentPath, "CurrentPath serves the saved temp file");
        }

        [TestMethod]
        public void Added_StagedGroup_Preserved()
        {
            var proj = NewProjectWithAssetStore();
            var staged = StagedAssets(("Alpha", Staged(Bitmap1x1(Color.Red), "https://cdn.example.com/a.png", group: "Custom")));

            AssetApplyResult result = AssetApplier.Apply(proj, new AssetDelta { Added = new List<string> { "Alpha" } }, staged);

            Assert.IsTrue(result.Succeeded, "Errors: " + string.Join(" ; ", result.Errors));
            Assert.AreEqual("Custom", proj.Assets[0].Group, "the staged group is the group (the staging callback's, e.g. 'LSB')");
        }

        [TestMethod]
        public void Added_MissingStagedBitmap_PerAssetError_OthersStillApplied()
        {
            // R8: a download/staging failure degrades to "asset not applied" — the OTHER assets apply.
            var proj = NewProjectWithAssetStore();
            var staged = StagedAssets(("Beta", Staged(Bitmap1x1(Color.Blue), "https://cdn.example.com/beta.png")));

            var delta = new AssetDelta { Added = new List<string> { "Alpha", "Beta" } }; // Alpha is not staged

            AssetApplyResult result = AssetApplier.Apply(proj, delta, staged);

            Assert.IsFalse(result.Succeeded, "the unstaged asset must be reported");
            Assert.HasCount(1, result.Errors, "exactly one per-asset error. Got: " + string.Join(" ; ", result.Errors));
            Assert.Contains("'Alpha'", result.Errors[0], "the error names the failed asset. Got: " + result.Errors[0]);
            Assert.AreEqual(1, result.AddedApplied, "Beta still applied (R8: the merge proceeds)");
            Assert.HasCount(1, proj.Assets, "only Beta was created — no partial asset for Alpha");
            Assert.AreEqual("Beta", proj.Assets[0].Name);
        }

        [TestMethod]
        public void Added_NullBitmapSoftFail_PerAssetError()
        {
            // The staging callback's soft-fail shape (PipelineRunnerTests: a null-bitmap line is
            // "recorded with no bytes") — the applier must treat it as "no staged bitmap".
            var proj = NewProjectWithAssetStore();
            var staged = StagedAssets(("Alpha", new StagedAsset { Bitmap = null, Url = "https://cdn.example.com/a.png", Group = "LSB" }));

            AssetApplyResult result = AssetApplier.Apply(proj, new AssetDelta { Added = new List<string> { "Alpha" } }, staged);

            Assert.IsFalse(result.Succeeded, "a null-bitmap staging entry has nothing to save");
            Assert.HasCount(1, result.Errors, "Got: " + string.Join(" ; ", result.Errors));
            Assert.HasCount(0, proj.Assets, "no asset was created for the soft-failed download");
        }

        [TestMethod]
        public void Added_NullStagedDictionary_PerAssetError()
        {
            var proj = NewProjectWithAssetStore();

            AssetApplyResult result = AssetApplier.Apply(proj, new AssetDelta { Added = new List<string> { "Alpha" } }, null);

            Assert.IsFalse(result.Succeeded);
            Assert.HasCount(1, result.Errors, "Got: " + string.Join(" ; ", result.Errors));
            Assert.HasCount(0, proj.Assets);
        }

        [TestMethod]
        public void Added_BlankUrl_NoFileName_CannotApply()
        {
            // The CreateImageAsset convention derives the file name from the URL's last segment
            // (Project.cs:189) — without a URL there is no name, so the asset cannot be saved.
            var proj = NewProjectWithAssetStore();
            var staged = StagedAssets(("Alpha", Staged(Bitmap1x1(Color.Red), url: "")));

            AssetApplyResult result = AssetApplier.Apply(proj, new AssetDelta { Added = new List<string> { "Alpha" } }, staged);

            Assert.IsFalse(result.Succeeded, "a blank URL cannot derive the asset file name");
            Assert.HasCount(1, result.Errors, "Got: " + string.Join(" ; ", result.Errors));
            Assert.HasCount(0, proj.Assets, "no asset was created");
        }

        [TestMethod]
        public void Added_BlankLoadTmpPath_PerAssetError_NoAssetCreated()
        {
            // A project without a temp asset store (new Project(false, …) — LoadTmpPath == "")
            // cannot save the bitmap: a clean per-asset error, never a throw.
            var proj = new Project(false, false);
            var staged = StagedAssets(("Alpha", Staged(Bitmap1x1(Color.Red), "https://cdn.example.com/a.png")));

            AssetApplyResult result = AssetApplier.Apply(proj, new AssetDelta { Added = new List<string> { "Alpha" } }, staged);

            Assert.IsFalse(result.Succeeded, "no asset store, nothing saved");
            Assert.HasCount(1, result.Errors, "Got: " + string.Join(" ; ", result.Errors));
            Assert.Contains("LoadTmpPath", result.Errors[0], "the error names the missing asset store. Got: " + result.Errors[0]);
            Assert.HasCount(0, proj.Assets, "no asset was created");
        }

        [TestMethod]
        public void Added_DuplicateName_Refused_NoTwin()
        {
            // A name the project already holds would create a duplicate — the compiler resolves
            // assets by name (first occurrence wins), so a twin would be dead weight. Refused.
            var proj = NewProjectWithAssetStore();
            var existing = ExistingAsset("Alpha");
            proj.Assets.Add(existing);
            var staged = StagedAssets(("Alpha", Staged(Bitmap1x1(Color.Red), "https://cdn.example.com/a.png")));

            AssetApplyResult result = AssetApplier.Apply(proj, new AssetDelta { Added = new List<string> { "Alpha" } }, staged);

            Assert.IsFalse(result.Succeeded, "a duplicate name must be refused");
            Assert.HasCount(1, result.Errors, "Got: " + string.Join(" ; ", result.Errors));
            Assert.Contains("already has an asset with that name", result.Errors[0], "the error names the duplicate. Got: " + result.Errors[0]);
            Assert.HasCount(1, proj.Assets, "no twin was created");
            Assert.AreSame(existing, proj.Assets[0], "the existing asset is untouched");
            Assert.AreEqual(0, result.AddedApplied);
        }

        [TestMethod]
        public void Added_MissingAssetsFolder_CreatedIdempotently()
        {
            // The ctor's assets\ folder (Project.cs:115) may be gone (a partial load, a user
            // cleanup) — the applier re-creates it instead of failing the save.
            var proj = NewProjectWithAssetStore();
            // Recursive: the ctor names its store tmpprojassets_newproj_{yyyyMMddhhmmss}
            // (Project.cs:113), so projects built in the same second SHARE the folder and it
            // may hold files from already-completed tests (no [Parallelize] — sequential run).
            // The applier's Directory.CreateDirectory (AssetApplier.SaveStagedBitmap) is the
            // re-creation this test asserts.
            Directory.Delete(Path.Combine(proj.LoadTmpPath, "assets"), true);
            var staged = StagedAssets(("Alpha", Staged(Bitmap1x1(Color.Red), "https://cdn.example.com/alpha.png")));

            AssetApplyResult result = AssetApplier.Apply(proj, new AssetDelta { Added = new List<string> { "Alpha" } }, staged);

            Assert.IsTrue(result.Succeeded, "the missing assets folder is re-created, not a failure. Errors: " + string.Join(" ; ", result.Errors));
            Assert.IsTrue(File.Exists(proj.Assets[0].LoadedTempPath), "the file landed in the re-created folder");
        }

        [TestMethod]
        public void Added_MultipleAssets_AllCreated_DistinctIds()
        {
            var proj = NewProjectWithAssetStore();
            var staged = StagedAssets(
                ("Alpha", Staged(Bitmap1x1(Color.Red), "https://cdn.example.com/alpha.png")),
                ("Beta", Staged(Bitmap1x1(Color.Blue), "https://cdn.example.com/beta.png")));

            AssetApplyResult result = AssetApplier.Apply(
                proj,
                new AssetDelta { Added = new List<string> { "Alpha", "Beta" } },
                staged);

            Assert.IsTrue(result.Succeeded, "Errors: " + string.Join(" ; ", result.Errors));
            Assert.AreEqual(2, result.AddedApplied);
            Assert.HasCount(2, proj.Assets);
            Assert.AreNotEqual(proj.Assets[0].Id, proj.Assets[1].Id, "each asset gets its own fresh Guid");
            CollectionAssert.AreEquivalent(new[] { "Alpha", "Beta" }, proj.Assets.Select(a => a.Name).ToArray());
        }

        #endregion

        #region replaced (R4 — keep Name/Id)

        [TestMethod]
        public void Replaced_SwapsBitmapInPlace_KeepsIdentity()
        {
            var proj = NewProjectWithAssetStore();
            string oldUrl = "https://cdn.example.com/hymns/alpha.png";
            var existing = ExistingAsset("Alpha", new byte[] { 1, 2, 3, 4, 5 });
            existing.OriginalPath = oldUrl;
            existing.InternalDisplayName = "Alpha (hymn)";
            proj.Assets.Add(existing);
            string oldHash = Sha256File(existing.CurrentPath);

            // The NEW staged bitmap — same asset name, different bytes (a re-fetched hymn image).
            var staged = StagedAssets(("Alpha", Staged(Bitmap1x1(Color.Blue), "https://cdn.example.com/hymns/alpha-v2.png")));

            AssetApplyResult result = AssetApplier.Apply(
                proj,
                new AssetDelta { Replaced = new List<AssetReplace> { new AssetReplace { Name = "Alpha" } } },
                staged);

            Assert.IsTrue(result.Succeeded, "the Replaced apply must succeed. Errors: " + string.Join(" ; ", result.Errors));
            Assert.AreEqual(1, result.ReplacedApplied);
            Assert.HasCount(1, proj.Assets, "no second asset was created — the existing one was updated");

            ProjectAsset asset = proj.Assets[0];
            Assert.AreSame(existing, asset, "the SAME ProjectAsset instance is mutated (every other holder sees it)");
            Assert.AreEqual(existing.Id, asset.Id, "R4: Id is stable — existing references stay valid");
            Assert.AreEqual("Alpha", asset.Name, "R4: Name is stable");
            Assert.AreEqual(oldUrl, asset.OriginalPath, "provenance (the original source) is untouched");
            Assert.AreEqual("LSB", asset.Group, "the group is untouched");
            Assert.AreEqual(AssetType.Image, asset.Type, "the type is untouched");
            Assert.AreEqual(".png", asset.Extension, "the extension is untouched");
            Assert.AreEqual("Alpha (hymn)", asset.InternalDisplayName, "the display name is untouched");

            // The bytes flipped: CurrentPath now serves the NEW file with different content.
            string newHash = Sha256File(asset.CurrentPath);
            Assert.AreNotEqual(oldHash, newHash, "CurrentPath serves the new bytes");
            Assert.IsNotNull(asset.LoadedTempPath, "LoadedTempPath points at the saved new file");
            Assert.IsTrue(File.Exists(asset.LoadedTempPath));
            Assert.AreEqual(asset.LoadedTempPath, asset.CurrentPath, "CurrentPath = LoadedTempPath (ProjectAsset.cs:8-18)");
        }

        [TestMethod]
        public void Replaced_MissingName_PerAssetError_NoAssetCreated()
        {
            // A Replaced entry for a name the project does not hold is an inconsistent delta —
            // it is reported (never invented, never thrown), and nothing is created.
            var proj = NewProjectWithAssetStore();
            var staged = StagedAssets(("Ghost", Staged(Bitmap1x1(Color.Red), "https://cdn.example.com/ghost.png")));

            AssetApplyResult result = AssetApplier.Apply(
                proj,
                new AssetDelta { Replaced = new List<AssetReplace> { new AssetReplace { Name = "Ghost" } } },
                staged);

            Assert.IsFalse(result.Succeeded, "a Replaced asset with no existing asset must fail");
            Assert.HasCount(1, result.Errors, "Got: " + string.Join(" ; ", result.Errors));
            Assert.Contains("'Ghost'", result.Errors[0], "the error names the missing asset. Got: " + result.Errors[0]);
            Assert.HasCount(0, proj.Assets, "no asset was invented");
            Assert.AreEqual(0, result.ReplacedApplied);
        }

        [TestMethod]
        public void Replaced_MissingStagedBitmap_PerAssetError_ExistingUntouched()
        {
            // R8: no new bytes (download failed) → the existing asset is left exactly as it was.
            var proj = NewProjectWithAssetStore();
            var existing = ExistingAsset("Alpha", new byte[] { 9, 8, 7 });
            proj.Assets.Add(existing);
            string oldPath = existing.CurrentPath;
            string oldHash = Sha256File(oldPath);

            AssetApplyResult result = AssetApplier.Apply(
                proj,
                new AssetDelta { Replaced = new List<AssetReplace> { new AssetReplace { Name = "Alpha" } } },
                StagedAssets()); // nothing staged

            Assert.IsFalse(result.Succeeded);
            Assert.HasCount(1, result.Errors, "Got: " + string.Join(" ; ", result.Errors));
            Assert.HasCount(1, proj.Assets);
            Assert.AreSame(existing, proj.Assets[0]);
            Assert.AreEqual(oldPath, existing.CurrentPath, "the existing asset's path is untouched");
            Assert.AreEqual(oldHash, Sha256File(existing.CurrentPath), "the existing bytes are untouched");
            Assert.AreEqual(0, result.ReplacedApplied);
        }

        [TestMethod]
        public void Replaced_MixedWithAdded_BothApply_Independently()
        {
            // The realistic merge: one new asset (Added) and one changed asset (Replaced) in the
            // same delta — each applies on its own, in one pass.
            var proj = NewProjectWithAssetStore();
            proj.Assets.Add(ExistingAsset("Alpha", new byte[] { 1, 1, 1 }));
            var staged = StagedAssets(
                ("Alpha", Staged(Bitmap1x1(Color.Blue), "https://cdn.example.com/alpha-v2.png")),
                ("Beta", Staged(Bitmap1x1(Color.Green), "https://cdn.example.com/beta.png")));

            AssetApplyResult result = AssetApplier.Apply(
                proj,
                new AssetDelta
                {
                    Added = new List<string> { "Beta" },
                    Replaced = new List<AssetReplace> { new AssetReplace { Name = "Alpha" } },
                },
                staged);

            Assert.IsTrue(result.Succeeded, "Errors: " + string.Join(" ; ", result.Errors));
            Assert.AreEqual(1, result.AddedApplied);
            Assert.AreEqual(1, result.ReplacedApplied);
            Assert.HasCount(2, proj.Assets, "one replaced in place + one added — no duplicates");
            CollectionAssert.AreEquivalent(new[] { "Alpha", "Beta" }, proj.Assets.Select(a => a.Name).ToArray());
        }

        #endregion

        #region null Assets list

        [TestMethod]
        public void NullAssetsList_Created_AddedStillApplies()
        {
            // A null project.Assets is an inconsistent state (the property initializer always
            // creates it, Project.cs:32) — the applier creates the list rather than failing,
            // mirroring PreImportBackupCodec.Restore.
            var proj = NewProjectWithAssetStore();
            proj.Assets = null;
            var staged = StagedAssets(("Alpha", Staged(Bitmap1x1(Color.Red), "https://cdn.example.com/alpha.png")));

            AssetApplyResult result = AssetApplier.Apply(proj, new AssetDelta { Added = new List<string> { "Alpha" } }, staged);

            Assert.IsTrue(result.Succeeded, "a null Assets list is repaired, not fatal. Errors: " + string.Join(" ; ", result.Errors));
            Assert.IsNotNull(proj.Assets, "the list was created");
            Assert.HasCount(1, proj.Assets);
            Assert.AreEqual("Alpha", proj.Assets[0].Name);
        }

        #endregion

        #region helpers (unit)

        [TestMethod]
        [DataRow("https://cdn.example.com/hymns/alpha.png", "alpha.png")]
        [DataRow("https://cdn.example.com/a/b/c.png", "c.png")]
        [DataRow("https://cdn.example.com/file-with-dashes_2.png", "file-with-dashes_2.png")]
        [DataRow("barename.png", "barename.png")]
        [DataRow("", "")]
        [DataRow(null, "")]
        public void FileLeaf_LastSegmentOfUrl(string url, string expected)
        {
            Assert.AreEqual(expected, AssetApplier.FileLeaf(url), "input: " + (url ?? "(null)"));
        }

        [TestMethod]
        public void FindAsset_FirstOccurrenceOrdinal_NoThrow()
        {
            var proj = NewProjectWithAssetStore();
            var first = ExistingAsset("Alpha");
            var twin = ExistingAsset("Alpha");
            var other = ExistingAsset("beta");
            proj.Assets.Add(first);
            proj.Assets.Add(twin);
            proj.Assets.Add(other);

            Assert.AreSame(first, AssetApplier.FindAsset(proj, "Alpha"), "first occurrence wins (compiler name resolution)");
            Assert.AreSame(other, AssetApplier.FindAsset(proj, "beta"));
            Assert.IsNull(AssetApplier.FindAsset(proj, "Alpha "), "ordinal: 'Alpha ' is a different name");
            Assert.IsNull(AssetApplier.FindAsset(proj, "ALPHA"), "ordinal: case-sensitive");
            Assert.IsNull(AssetApplier.FindAsset(proj, "Missing"));
            Assert.IsNull(AssetApplier.FindAsset(proj, ""));
            Assert.IsNull(AssetApplier.FindAsset(proj, null));
            Assert.IsNull(AssetApplier.FindAsset(null, "Alpha"), "null project — no throw");
        }

        #endregion
    }
}
