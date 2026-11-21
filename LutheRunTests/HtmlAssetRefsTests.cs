using System;
using System.Collections.Generic;
using System.IO;

using LutheRun.ReImport;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace LutheRun.Tests
{
    /// <summary>
    /// Unit tests for <see cref="HtmlAssetRefs"/> — the re-import diff window's helper that
    /// resolves a saved service's local asset references (images, sidecar CSS) to files on
    /// disk and rewrites them to absolute <c>file:///</c> URIs so the temp-page preview can
    /// load them. Regression coverage for the "previews don't render images" report: the two
    /// shapes real saved services use that the old UI-only rewriter missed (a
    /// <c>&lt;picture&gt;</c> <c>srcset</c>, and a percent-encoded <c>%20</c> folder name),
    /// plus the markup-preservation guarantee (the <c>src=</c>/<c>srcset=</c>/<c>url()</c>
    /// wrappers survive the rewrite).
    /// </summary>
    [TestClass]
    public class HtmlAssetRefsTests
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
            string dir = Path.Combine(Path.GetTempPath(), "htmlassetrefs_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            TempDirs.Add(dir);
            return dir;
        }

        /// <summary>Creates an empty file (existence is all <see cref="HtmlAssetRefs"/> checks),
        /// creating parent directories as needed.</summary>
        static void Touch(string path)
        {
            string dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
            {
                Directory.CreateDirectory(dir);
            }

            File.WriteAllText(path, "x");
        }

        static string FileUri(string path)
        {
            return new Uri(path).AbsoluteUri;
        }

        // ── TryResolveLocal ───────────────────────────────────────────────────

        [TestMethod]
        public void TryResolveLocal_RawExists_ReturnsFullPath()
        {
            string dir = TempDir();
            string file = Path.Combine(dir, "a.png");
            Touch(file);

            Assert.IsTrue(HtmlAssetRefs.TryResolveLocal(dir, "a.png", out string full),
                "a plain relative ref to an existing file should resolve");
            Assert.AreEqual(file, full, "the resolved path should be the on-disk file");
        }

        [TestMethod]
        public void TryResolveLocal_EncodedFolder_DecodedFormMatches()
        {
            // The reported bug's shape: the saved HTML percent-encodes the space in the
            // sidecar folder ("%20"), the folder on disk has a real space.
            string dir = TempDir();
            string file = Path.Combine(dir, "My Service_files", "img.png");
            Touch(file);

            Assert.IsTrue(HtmlAssetRefs.TryResolveLocal(dir, "My%20Service_files/img.png", out string full),
                "a percent-encoded folder name should resolve to the real-space folder on disk");
            Assert.AreEqual(file, full, "the resolved path should be the on-disk file");
        }

        [TestMethod]
        public void TryResolveLocal_RawCandidateWinsOverDecoded()
        {
            // A file literally named "a%20b.png" must win over the decoded "a b.png".
            string dir = TempDir();
            string literal = Path.Combine(dir, "a%20b.png");
            Touch(literal);
            Touch(Path.Combine(dir, "a b.png"));

            Assert.IsTrue(HtmlAssetRefs.TryResolveLocal(dir, "a%20b.png", out string full),
                "the raw (literal) name should resolve");
            Assert.AreEqual(literal, full, "the raw candidate must be preferred over the decoded one");
        }

        [TestMethod]
        public void TryResolveLocal_AbsoluteRootRelativeScheme_ReturnsFalse()
        {
            string dir = TempDir();
            Touch(Path.Combine(dir, "a.png"));

            Assert.IsFalse(HtmlAssetRefs.TryResolveLocal(dir, "http://example.com/a.png", out _),
                "an http(s) ref is not a local file");
            Assert.IsFalse(HtmlAssetRefs.TryResolveLocal(dir, "//cdn.example.com/a.png", out _),
                "a protocol-relative ref is not a local file");
            Assert.IsFalse(HtmlAssetRefs.TryResolveLocal(dir, "/abs/a.png", out _),
                "a root-relative ref is not resolved against the source dir");
            Assert.IsFalse(HtmlAssetRefs.TryResolveLocal(dir, "data:image/png;base64,AAA", out _),
                "a data: URI is not a local file");
            Assert.IsFalse(HtmlAssetRefs.TryResolveLocal(dir, "C:\\other\\a.png", out _),
                "a drive-letter ref is not resolved against the source dir");
        }

        [TestMethod]
        public void TryResolveLocal_FragmentAndQueryStripped()
        {
            string dir = TempDir();
            string file = Path.Combine(dir, "a.png");
            Touch(file);

            Assert.IsTrue(HtmlAssetRefs.TryResolveLocal(dir, "a.png#frag", out string full1),
                "a fragment should be stripped before the existence check");
            Assert.AreEqual(file, full1);

            Assert.IsTrue(HtmlAssetRefs.TryResolveLocal(dir, "a.png?x=1", out string full2),
                "a query string should be stripped before the existence check");
            Assert.AreEqual(file, full2);
        }

        // ── RewriteLocalRefs: src ─────────────────────────────────────────────

        [TestMethod]
        public void Rewrite_Src_EncodedFolder_RewrittenToFileUri()
        {
            string dir = TempDir();
            string file = Path.Combine(dir, "My Service_files", "img.png");
            Touch(file);

            string html = "<img src=\"My%20Service_files/img.png\" />";
            string expected = FileUri(file);

            string outp = HtmlAssetRefs.RewriteLocalRefs(html, dir);

            Assert.AreEqual("<img src=\"" + expected + "\" />", outp,
                "the src value should become a file URI and the src= attribute must be preserved");
        }

        [TestMethod]
        public void Rewrite_Src_Missing_LeftAlone()
        {
            string dir = TempDir();

            string html = "<img src=\"nope.png\" />";
            Assert.AreEqual(html, HtmlAssetRefs.RewriteLocalRefs(html, dir),
                "a ref whose file is missing must be left exactly as it was");
        }

        // ── RewriteLocalRefs: srcset ──────────────────────────────────────────

        [TestMethod]
        public void Rewrite_Srcset_TokensResolvedDescriptorsPreserved()
        {
            string dir = TempDir();
            string a = Path.Combine(dir, "a.png");
            string b = Path.Combine(dir, "b.png");
            Touch(a);
            Touch(b);

            string html = "<source srcset=\"a.png 1x, b.png 2x\" />";
            string outp = HtmlAssetRefs.RewriteLocalRefs(html, dir);

            string expected = "<source srcset=\"" + FileUri(a) + " 1x, " + FileUri(b) + " 2x\" />";
            Assert.AreEqual(expected, outp,
                "each srcset URL should resolve and its 1x/2x descriptor must be preserved");
        }

        [TestMethod]
        public void Rewrite_Srcset_HymnFixtureShape_AllSourcesResolved()
        {
            // The <picture> shape real hymns use, with an encoded sidecar folder.
            string dir = TempDir();
            string files = Path.Combine(dir, "My Service_files");
            string print = Path.Combine(files, "img_print.png");
            string screen = Path.Combine(files, "img.png");
            string hires = Path.Combine(files, "img_hires.png");
            Touch(print);
            Touch(screen);
            Touch(hires);

            string html =
                "<picture>" +
                "<source media=\"print\" srcset=\"My%20Service_files/img_print.png 1x\" />" +
                "<source media=\"screen\" srcset=\"My%20Service_files/img.png 1x, My%20Service_files/img_hires.png 2x\" />" +
                "<img src=\"My%20Service_files/img.png\" />" +
                "</picture>";

            string outp = HtmlAssetRefs.RewriteLocalRefs(html, dir);

            Assert.IsTrue(outp.Contains("srcset=\"" + FileUri(print) + " 1x\""),
                "the print <source> srcset should resolve");
            Assert.IsTrue(outp.Contains("srcset=\"" + FileUri(screen) + " 1x, " + FileUri(hires) + " 2x\""),
                "both screen <source> srcset entries should resolve, descriptors preserved");
            Assert.IsTrue(outp.Contains("<img src=\"" + FileUri(screen) + "\" />"),
                "the <img> fallback src should resolve");

            // The resolved file:// URIs legitimately contain "My%20Service_files" (AbsoluteUri
            // percent-encodes the on-disk space), so we can't assert the bare folder name is
            // absent. Assert the raw relative ref (with its src=/srcset= prefix) is gone instead.
            Assert.IsFalse(
                outp.Contains("src=\"My%20Service_files") || outp.Contains("srcset=\"My%20Service_files"),
                "no raw relative ref should remain once every file exists");
        }

        [TestMethod]
        public void Rewrite_Srcset_MixedResolvableAndMissing_MissingLeftAlone()
        {
            string dir = TempDir();
            string a = Path.Combine(dir, "a.png");
            Touch(a);

            string html = "<source srcset=\"a.png 1x, missing.png 2x\" />";
            string outp = HtmlAssetRefs.RewriteLocalRefs(html, dir);

            Assert.AreEqual("<source srcset=\"" + FileUri(a) + " 1x, missing.png 2x\" />", outp,
                "the resolvable entry should rewrite; the missing entry must be left alone");
        }

        // ── RewriteLocalRefs: url() ───────────────────────────────────────────

        [TestMethod]
        public void Rewrite_UrlQuotedAndBare_BackgroundsResolved()
        {
            string dir = TempDir();
            string bare = Path.Combine(dir, "bg.png");
            string quoted = Path.Combine(dir, "bg2.png");
            Touch(bare);
            Touch(quoted);

            string html = "x { background-image: url(bg.png); background: url(\"bg2.png\"); }";
            string outp = HtmlAssetRefs.RewriteLocalRefs(html, dir);

            Assert.AreEqual(
                "x { background-image: url(" + FileUri(bare) + "); background: url(\"" + FileUri(quoted) + "\"); }",
                outp,
                "url() refs (bare and quoted) should resolve and the url() wrapper must be preserved");
        }

        // ── guards / no-throw ─────────────────────────────────────────────────

        [TestMethod]
        public void Rewrite_AbsoluteDataRootRelative_Untouched()
        {
            string dir = TempDir();
            Touch(Path.Combine(dir, "a.png"));

            string html =
                "<img src=\"http://example.com/a.png\" />" +
                "<img src=\"//cdn.example.com/a.png\" />" +
                "<img src=\"/abs/a.png\" />" +
                "<img src=\"data:image/png;base64,AAA\" />";

            Assert.AreEqual(html, HtmlAssetRefs.RewriteLocalRefs(html, dir),
                "absolute, protocol-relative, root-relative, and data: refs must all be left alone");
        }

        [TestMethod]
        public void Rewrite_NullsAndEmpty_NoThrow()
        {
            Assert.IsNull(HtmlAssetRefs.RewriteLocalRefs(null, TempDir()),
                "null html should return null (no throw)");
            Assert.AreEqual("", HtmlAssetRefs.RewriteLocalRefs("", TempDir()),
                "empty html should return empty");
            Assert.AreEqual("<img src=\"a.png\" />", HtmlAssetRefs.RewriteLocalRefs("<img src=\"a.png\" />", null),
                "a null baseDir should leave the html unchanged");
            Assert.IsFalse(HtmlAssetRefs.TryResolveLocal(null, "a.png", out _),
                "a null baseDir should not resolve");
            Assert.IsFalse(HtmlAssetRefs.TryResolveLocal(TempDir(), "   ", out _),
                "a whitespace reference should not resolve");
        }
    }
}
