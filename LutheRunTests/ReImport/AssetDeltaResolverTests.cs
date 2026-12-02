using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

using LutheRun.ReImport;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Xenon.AssetManagment;

namespace LutheRun.ReImport.Tests
{
    /// <summary>
    /// W3.3 (feature-implementation-plan.md §D6.2, work item W3.3): <see cref="AssetDeltaResolver"/> —
    /// extracting the image assets the FINAL text references, and the Added / Replaced / Orphans delta
    /// against the project's asset list.
    /// <para>
    /// Coverage: (a) extraction of the four <c>#*image(Name)</c> command forms, the prefab
    /// <c>asset=("Name","fg")</c> form, the <c>img[alias](Name)</c> form (with and without the
    /// <c>$>$></c> prefab-line prefix), and bare <c>Name;</c> lines — scoped to inside
    /// <c>#stitchedimage</c> blocks only; (b) negative cases — pilot lines (<c>run[…]@…;</c>),
    /// <c>#resource(…)</c>, <c>text[…]{…}</c> and <c>#var(…)</c> lines never match; (c) names with
    /// spaces (hymn captions) and first-occurrence dedup; (d) the real golden fixture extracting
    /// exactly its two <c>img[alias]</c> assets; and (e) the delta — Added / Replaced (staged-bytes
    /// hash vs. current file hash) / Orphans (group-LSB only), with the unstaged and identical-byte
    /// no-replace rules.
    /// </para>
    /// </summary>
    [TestClass]
    public class AssetDeltaResolverTests
    {
        public TestContext TestContext { get; set; }

        static readonly List<string> TempDirs = new List<string>();

        [ClassCleanup]
        public static void CleanupClass()
        {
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
            string dir = Path.Combine(Path.GetTempPath(), "lsbimport_w33_tests_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            TempDirs.Add(dir);
            return dir;
        }

        /// <summary>A group-LSB image asset; when <paramref name="fileBytes"/> is given, a real file of those bytes backs it.</summary>
        static ProjectAsset Asset(string name, string group, byte[] fileBytes = null)
        {
            var asset = new ProjectAsset
            {
                Id = Guid.NewGuid(),
                Name = name,
                Group = group,
                Type = AssetType.Image,
                Extension = ".png",
            };
            if (fileBytes != null)
            {
                string file = Path.Combine(NewTempDir(), name + ".png");
                File.WriteAllBytes(file, fileBytes);
                asset.OriginalPath = file;
            }
            return asset;
        }

        static Dictionary<string, byte[]> Staged(params (string name, byte[] bytes)[] entries)
        {
            var dict = new Dictionary<string, byte[]>();
            foreach ((string name, byte[] bytes) e in entries)
            {
                dict[e.name] = e.bytes;
            }
            return dict;
        }

        string FixturePath(string name)
        {
            string p = Path.Combine(AppContext.BaseDirectory, "ReImport", "Fixtures", name);
            Assert.IsTrue(File.Exists(p), $"fixture missing: {p}");
            return p;
        }

        #endregion

        #region extraction

        [TestMethod]
        public void Extract_ImageCommands_AllFourForms()
        {
            string text =
                "#litimage(Alpha)\n" +
                "#fullimage(Beta)\n" +
                "#fitimage(Gamma)\n" +
                "#filterimage(Delta)\n";

            List<string> names = AssetDeltaResolver.ExtractAssetNames(text);

            CollectionAssert.AreEqual(new[] { "Alpha", "Beta", "Gamma", "Delta" }, names.ToArray());
        }

        [TestMethod]
        public void Extract_AssetArg_QuotedAndBare()
        {
            string text =
                "asset=(\"HCLogo-white\", \"fg\")\n" +
                "asset=(BareName)\n";

            List<string> names = AssetDeltaResolver.ExtractAssetNames(text);

            CollectionAssert.AreEqual(new[] { "HCLogo-white", "BareName" }, names.ToArray());
        }

        [TestMethod]
        public void Extract_ImgAlias_WithAndWithoutPrefabPrefix()
        {
            string text =
                "img[hc-logo](HCLogo-white)\n" +
                "$>$>img[church-img](HCChurch-cartoon)\n";

            List<string> names = AssetDeltaResolver.ExtractAssetNames(text);

            CollectionAssert.AreEqual(new[] { "HCLogo-white", "HCChurch-cartoon" }, names.ToArray());
        }

        [TestMethod]
        public void Extract_StitchedImage_BareNameLines_InBlockOnly()
        {
            string text =
                "#stitchedimage(\"Title\", \"Name\", \"1\", \"\")\n" +
                "{\n" +
                "    Hymn_Great Is Thy Faithfulness_1_5;\n" +
                "    Hymn_Great Is Thy Faithfulness_2_5;\n" +
                "}\n" +
                "StrayName;\n"; // outside the block — must NOT match

            List<string> names = AssetDeltaResolver.ExtractAssetNames(text);

            CollectionAssert.AreEqual(
                new[] { "Hymn_Great Is Thy Faithfulness_1_5", "Hymn_Great Is Thy Faithfulness_2_5" },
                names.ToArray());
        }

        [TestMethod]
        public void Extract_NamesWithSpaces_HymnCaption()
        {
            string text = "#litimage(Hymn_Great Is Thy Faithfulness_1_5)\n";

            List<string> names = AssetDeltaResolver.ExtractAssetNames(text);

            CollectionAssert.AreEqual(new[] { "Hymn_Great Is Thy Faithfulness_1_5" }, names.ToArray());
        }

        [TestMethod]
        public void Extract_PilotLines_NotMatched()
        {
            string text = "run[lectern](READING)@15:READING;\n";

            Assert.HasCount(0, AssetDeltaResolver.ExtractAssetNames(text));
        }

        [TestMethod]
        public void Extract_ResourceCommand_NotMatched()
        {
            string text = "#resource(\"MyAsset\",\"image\")\n";

            Assert.HasCount(0, AssetDeltaResolver.ExtractAssetNames(text));
        }

        [TestMethod]
        public void Extract_TextAndVarLines_NotMatched()
        {
            string text =
                "text[annotation]{Great Is Thy Faithfulness}\n" +
                "#var(\"html.Layout\", \"Xenon.HymnTitles::UpNext\")\n" +
                "Just a sentence about the Lord.\n";

            Assert.HasCount(0, AssetDeltaResolver.ExtractAssetNames(text));
        }

        [TestMethod]
        public void Extract_Dedup_FirstOccurrenceOrder()
        {
            string text =
                "#litimage(Alpha)\n" +
                "img[alias](Beta)\n" +
                "asset=(\"Alpha\", \"fg\")\n" +
                "#fullimage(Beta)\n" +
                "#litimage(Alpha)\n";

            List<string> names = AssetDeltaResolver.ExtractAssetNames(text);

            CollectionAssert.AreEqual(new[] { "Alpha", "Beta" }, names.ToArray());
        }

        [TestMethod]
        public void Extract_NullAndEmpty_EmptyList()
        {
            Assert.HasCount(0, AssetDeltaResolver.ExtractAssetNames(null));
            Assert.HasCount(0, AssetDeltaResolver.ExtractAssetNames(""));
            Assert.HasCount(0, AssetDeltaResolver.ExtractAssetNames("   \n  \n"));
        }

        [TestMethod]
        public void Extract_GoldenFixture_OnlyTwoImgAliases()
        {
            // The unmarked legacy golden (G1: the v2 output is this text exactly — markers were inert comment lines).
            string text = File.ReadAllText(FixturePath("fixture1-legacy.xenon"));

            List<string> names = AssetDeltaResolver.ExtractAssetNames(text);

            CollectionAssert.AreEqual(new[] { "HCLogo-white", "HCChurch-cartoon" }, names.ToArray());
        }

        #endregion

        #region delta

        [TestMethod]
        public void Resolve_NewReferenced_AsAdded()
        {
            string text = "#litimage(Alpha)\n";

            AssetDelta delta = AssetDeltaResolver.Resolve(text, new List<ProjectAsset>(), null);

            CollectionAssert.AreEqual(new[] { "Alpha" }, delta.Added.ToArray());
            Assert.HasCount(0, delta.Replaced);
            Assert.HasCount(0, delta.Orphans);
        }

        [TestMethod]
        public void Resolve_UnreferencedGroupLSB_AsOrphans()
        {
            string text = "#litimage(Alpha)\n";
            var assets = new List<ProjectAsset>
            {
                Asset("Alpha", "LSB"),
                Asset("OldBanner", "LSB"),
            };

            AssetDelta delta = AssetDeltaResolver.Resolve(text, assets, null);

            CollectionAssert.AreEqual(new[] { "OldBanner" }, delta.Orphans.ToArray());
            Assert.HasCount(0, delta.Added);
            Assert.HasCount(0, delta.Replaced);
        }

        [TestMethod]
        public void Resolve_Orphans_OnlyGroupLSB()
        {
            string text = "#litimage(Alpha)\n";
            var assets = new List<ProjectAsset>
            {
                Asset("Alpha", "LSB"),
                Asset("CoreLogo", "Xenon.Core"), // unreferenced but not group-LSB → not an orphan
            };

            AssetDelta delta = AssetDeltaResolver.Resolve(text, assets, null);

            Assert.HasCount(0, delta.Added);
            Assert.HasCount(0, delta.Replaced);
            Assert.HasCount(0, delta.Orphans, "only group-LSB assets are reported as orphans");
        }

        [TestMethod]
        public void Resolve_ChangedContent_AsReplaced()
        {
            byte[] currentBytes = Encoding.UTF8.GetBytes("old-png-bytes");
            byte[] newBytes = Encoding.UTF8.GetBytes("new-png-bytes");
            var asset = Asset("Alpha", "LSB", currentBytes);
            string text = "#litimage(Alpha)\n";

            AssetDelta delta = AssetDeltaResolver.Resolve(text, new List<ProjectAsset> { asset }, Staged(("Alpha", newBytes)));

            Assert.HasCount(1, delta.Replaced);
            AssetReplace r = delta.Replaced[0];
            Assert.AreEqual("Alpha", r.Name);
            Assert.AreEqual(AssetDeltaResolver.Sha256Hex(currentBytes), r.CurrentSha256);
            Assert.AreEqual(AssetDeltaResolver.Sha256Hex(newBytes), r.NewSha256);
            Assert.HasCount(0, delta.Added);
            Assert.HasCount(0, delta.Orphans);
        }

        [TestMethod]
        public void Resolve_Unstaged_Present_NotReplaced()
        {
            byte[] currentBytes = Encoding.UTF8.GetBytes("old-png-bytes");
            var asset = Asset("Alpha", "LSB", currentBytes);
            string text = "#litimage(Alpha)\n";

            // No staged bytes → present, but no new content → not replaced.
            AssetDelta delta = AssetDeltaResolver.Resolve(text, new List<ProjectAsset> { asset }, null);

            Assert.HasCount(0, delta.Replaced);
            Assert.HasCount(0, delta.Added);
        }

        [TestMethod]
        public void Resolve_SameContent_NotReplaced()
        {
            byte[] sameBytes = Encoding.UTF8.GetBytes("png-bytes");
            var asset = Asset("Alpha", "LSB", sameBytes);
            string text = "#litimage(Alpha)\n";

            AssetDelta delta = AssetDeltaResolver.Resolve(text, new List<ProjectAsset> { asset }, Staged(("Alpha", sameBytes)));

            Assert.HasCount(0, delta.Replaced, "identical bytes → no replacement");
        }

        [TestMethod]
        public void Resolve_NoCurrentAssets_AllAdded()
        {
            string text = "#litimage(Alpha)\n#fullimage(Beta)\n";

            AssetDelta delta = AssetDeltaResolver.Resolve(text, null, null);

            CollectionAssert.AreEqual(new[] { "Alpha", "Beta" }, delta.Added.ToArray());
        }

        [TestMethod]
        public void Resolve_NullFinalText_Throws()
        {
            Assert.Throws<ArgumentNullException>(() => AssetDeltaResolver.Resolve(null, null, null));
        }

        #endregion
    }
}
