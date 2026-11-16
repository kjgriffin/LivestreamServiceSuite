using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

using LutheRun.Elements.Interface;
using LutheRun.Elements.LSB;
using LutheRun.Parsers;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Xenon.SlideAssembly;

namespace LutheRun.Tests
{
    /// <summary>
    /// Reproduction for: "importing a service loads zero image assets" —
    /// the original import flow (MainWindow.ClickImportService):
    /// <c>ParseHTML</c> → <c>Serviceify</c> → <c>LoadWebAssets(addAsset)</c>, where a hymn with
    /// an image line should end up with a non-null <see cref="Bitmap"/> from the local file
    /// (no network required).
    /// </summary>
    [TestClass]
    public class ImportAssetLoadTests
    {
        static List<string> TempDirs = new List<string>();

        [ClassCleanup]
        public static void ClassCleanup()
        {
            foreach (string dir in TempDirs)
            {
                try
                {
                    Directory.Delete(dir, true);
                }
                catch
                {
                    // best effort
                }
            }
        }

        static string TempDir()
        {
            string dir = Path.Combine(Path.GetTempPath(), "importassetload_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            TempDirs.Add(dir);
            return dir;
        }

        static string WritePng(string path)
        {
            using (Bitmap bmp = new Bitmap(200, 40, PixelFormat.Format32bppArgb))
            {
                using (Graphics g = Graphics.FromImage(bmp))
                {
                    g.Clear(Color.White);
                    g.FillRectangle(Brushes.Black, 10, 10, 180, 20);
                }
                bmp.Save(path, ImageFormat.Png);
            }
            return path;
        }

        /// <summary>
        /// The minimal LSB bulletin shape the parser expects, with one image hymn whose
        /// <c>img src</c> points at a real local PNG next to the HTML file.
        /// </summary>
        const string HtmlWithImageHymn = @"<!DOCTYPE html>
<html>
<head>
  <title>Repro - Image Hymn</title>
</head>
<body>
  <div id=""bulletin_surface"">
    <div>
      <div>
        <div>
          <lsb-service-element class=""hymn"">
            <div class=""caption-text"">O God Our Help in Ages Past</div>
            <div class=""subcaption-text"">Congregation</div>
            <lsb-content>
              <div class=""image"">
                <picture>
                  <source media=""print"" srcset=""o_god_our_help_print.png"" />
                  <source media=""screen"" srcset=""o_god_our_help.png, o_god_our_help_retina.png 2x"" />
                  <img src=""o_god_our_help.png"" />
                </picture>
              </div>
            </lsb-content>
          </lsb-service-element>
          <acknowledgments>
            <p>Repro fixture.</p>
          </acknowledgments>
        </div>
      </div>
    </div>
  </div>
</body>
</html>";

        /// <summary>
        /// The real-world shape behind the "zero image assets" bug: the saved HTML
        /// percent-encodes the spaces in the "_files" folder name ("%20") while the
        /// folder on disk has real spaces. The bitmap must load from the local file.
        /// </summary>
        const string HtmlWithImageHymn_EncodedFolder = @"<!DOCTYPE html>
<html>
<head>
  <title>Repro - Encoded folder name</title>
</head>
<body>
  <div id=""bulletin_surface"">
    <div>
      <div>
        <div>
          <lsb-service-element class=""hymn"">
            <div class=""caption-text"">O God Our Help in Ages Past</div>
            <div class=""subcaption-text"">Congregation</div>
            <lsb-content>
              <div class=""image"">
                <picture>
                  <source media=""print"" srcset=""My%20Service_files/img.png 1x"" />
                  <source media=""screen"" srcset=""My%20Service_files/img.png 1x, My%20Service_files/img_hires.png 2x"" />
                  <img src=""My%20Service_files/img.png"" />
                </picture>
              </div>
            </lsb-content>
          </lsb-service-element>
          <acknowledgments>
            <p>Repro fixture.</p>
          </acknowledgments>
        </div>
      </div>
    </div>
  </div>
</body>
</html>";

        [TestMethod]
        public void ImportFlow_ImageHymn_LocalFile_BitmapLoads()
        {
            string dir = TempDir();
            WritePng(Path.Combine(dir, "o_god_our_help.png"));
            string htmlPath = Path.Combine(dir, "service.html");
            File.WriteAllText(htmlPath, HtmlWithImageHymn);

            LSBParser parser = new LSBParser();
            parser.LSBImportOptions = new LSBImportOptions();
            parser.ParseHTML(htmlPath).Wait();
            parser.Serviceify(parser.LSBImportOptions);

            List<ILSBElement> elements = parser.ServiceElements
                .Where(x => !x.FilterFromOutput)
                .Select(x => x.LSBElement)
                .ToList();
            var hymn = elements.OfType<LSBElementHymn>().FirstOrDefault();
            Assert.IsNotNull(hymn, "hymn element should have parsed and survived the filter");
            Assert.AreEqual(1, hymn.Images.Count(), "hymn should have exactly one image line");

            List<(Bitmap bmp, string url, string name, string group)> added = new();
            parser.LoadWebAssets((bmp, url, name, group) => added.Add((bmp, url, name, group))).Wait();

            Assert.HasCount(1, added, "exactly one asset should have been added");
            Assert.IsNotNull(added[0].bmp,
                "image.Bitmap was null after GetResourcesFromLocalOrWeb — " +
                $"LocalPath='{hymn.Images.First().LocalPath}', " +
                $"ScreenURL='{hymn.Images.First().ScreenURL}'");
        }

        /// <summary>
        /// Same, but bypasses the full parser to isolate the loader: a hymn parsed directly
        /// from the DOM, then <c>GetResourcesFromLocalOrWeb(dir)</c> straight.
        /// </summary>
        [TestMethod]
        public void DirectLoader_HymnImageLine_LocalFile_BitmapLoads()
        {
            string dir = TempDir();
            WritePng(Path.Combine(dir, "img.png"));
            string htmlPath = Path.Combine(dir, "service.html");
            File.WriteAllText(htmlPath, HtmlWithImageHymn.Replace("o_god_our_help.png", "img.png")
                                                          .Replace("o_god_our_help_print.png", "img.png")
                                                          .Replace("o_god_our_help_retina.png", "img.png"));

            LSBParser parser = new LSBParser();
            parser.ParseHTML(htmlPath).Wait();
            var hymn = parser.ServiceElements.Select(x => x.LSBElement).OfType<LSBElementHymn>().FirstOrDefault();
            Assert.IsNotNull(hymn);
            Assert.AreEqual(1, hymn.Images.Count());

            hymn.GetResourcesFromLocalOrWeb(dir).Wait();
            var line = hymn.Images.First();
            Assert.IsTrue(line.Loaded, "image line should be marked Loaded after local file load");
            Assert.IsNotNull(line.Bitmap, "Bitmap should be non-null after local file load");
        }

        /// <summary>
        /// Regression for the "importing a service loads zero image assets" bug:
        /// folder/file names with spaces are percent-encoded ("%20") in the saved
        /// HTML, so the raw path never matched the name on disk and every bitmap
        /// came out null. The local file must be found and loaded.
        /// </summary>
        [TestMethod]
        public void ImportFlow_EncodedFolderName_LocalFile_BitmapLoads()
        {
            string dir = TempDir();
            string filesDir = Path.Combine(dir, "My Service_files");
            Directory.CreateDirectory(filesDir);
            WritePng(Path.Combine(filesDir, "img.png"));
            string htmlPath = Path.Combine(dir, "service.html");
            File.WriteAllText(htmlPath, HtmlWithImageHymn_EncodedFolder);

            LSBParser parser = new LSBParser();
            parser.LSBImportOptions = new LSBImportOptions();
            parser.ParseHTML(htmlPath).Wait();
            parser.Serviceify(parser.LSBImportOptions);

            List<ILSBElement> elements = parser.ServiceElements
                .Where(x => !x.FilterFromOutput)
                .Select(x => x.LSBElement)
                .ToList();
            var hymn = elements.OfType<LSBElementHymn>().FirstOrDefault();
            Assert.IsNotNull(hymn, "hymn element should have parsed and survived the filter");
            Assert.AreEqual(1, hymn.Images.Count(), "hymn should have exactly one image line");

            List<(Bitmap bmp, string url, string name, string group)> added = new();
            parser.LoadWebAssets((bmp, url, name, group) => added.Add((bmp, url, name, group))).Wait();

            Assert.HasCount(1, added, "exactly one asset should have been added");
            Assert.IsNotNull(added[0].bmp,
                "image.Bitmap was null after GetResourcesFromLocalOrWeb — the percent-encoded " +
                $"folder name was not matched against the name on disk (LocalPath='{hymn.Images.First().LocalPath}')");
            Assert.IsFalse(string.IsNullOrEmpty(added[0].url),
                "asset source url should not be empty (no retina entry in this fixture)");
        }

        /// <summary>
        /// Regression: a failed image load used to reach <see cref="Project.CreateImageAsset"/>
        /// with a null Bitmap — a first-chance NullReferenceException in the debugger,
        /// swallowed by the catch, with the asset silently dropped.
        /// </summary>
        [TestMethod]
        public void CreateImageAsset_NullBitmap_NoThrow()
        {
            Project proj = new Project(true, false);
            try
            {
                proj.CreateImageAsset(null, "missing.png", "Hymn_1");
                Assert.AreEqual(0, proj.Assets.Count, "no asset should be created for a null bitmap");
            }
            finally
            {
                proj.CleanupResources();
            }
        }

        /// <summary>
        /// Regression: services whose srcsets have no "retina" entry used to call
        /// <see cref="Project.CreateImageAsset"/> with an empty source url — the derived
        /// asset path collapsed to the assets directory itself and the save failed
        /// inside the catch, dropping every asset.
        /// </summary>
        [TestMethod]
        public void CreateImageAsset_EmptySourceUrl_NoThrow()
        {
            Project proj = new Project(true, false);
            Bitmap bmp = new Bitmap(16, 16);
            try
            {
                proj.CreateImageAsset(bmp, "", "Hymn_1");
                Assert.AreEqual(0, proj.Assets.Count, "no asset should be created without a source url");
            }
            finally
            {
                bmp.Dispose();
                proj.CleanupResources();
            }
        }
    }
}
