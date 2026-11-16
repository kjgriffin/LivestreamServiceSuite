using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Net;
using System.Threading;

using LutheRun.Elements.LSB;
using LutheRun.Parsers;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace LutheRun.Tests
{
    /// <summary>
    /// Covers the WEB fallback of the asset load (no local file next to the HTML) and the
    /// srcset parsing rules. Self-contained: a local <see cref="HttpListener"/> serves the
    /// PNG, so the suite never depends on an external host being up.
    /// </summary>
    [TestClass]
    public class WebAssetLoadTests
    {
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
        /// Regression: a srcset entry is "&lt;url&gt; [descriptor]". Previously only entries
        /// containing "retina" had their descriptor stripped, so a srcset like
        /// <c>a.png 1x, a.png 2x</c> left <c>ScreenURL = "a.png 2x"</c> — a guaranteed 404 —
        /// which made every bitmap null and the import silently add zero assets.
        /// </summary>
        [TestMethod]
        public void SrcSet_Parse_ScreenURLNeverCarriesSizeDescriptor()
        {
            string dir = Path.Combine(Path.GetTempPath(), "srcsetparse_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            string htmlPath = Path.Combine(dir, "service.html");
            File.WriteAllText(htmlPath, @"<!DOCTYPE html>
<html>
<head><title>Srcset</title></head>
<body>
  <div id=""bulletin_surface"">
    <div><div><div>
      <lsb-service-element class=""hymn"">
        <div class=""caption-text"">Hymn With Descriptors</div>
        <div class=""subcaption-text"">Congregation</div>
        <lsb-content>
          <div class=""image"">
            <picture>
              <source media=""print"" srcset=""img/a.png"" />
              <source media=""screen"" srcset=""img/a.png 1x, img/a.png 2x"" />
              <img src=""img/a.png"" />
            </picture>
          </div>
        </lsb-content>
      </lsb-service-element>
      <lsb-service-element class=""hymn"">
        <div class=""caption-text"">Hymn With Retina</div>
        <div class=""subcaption-text"">Congregation</div>
        <lsb-content>
          <div class=""image"">
            <picture>
              <source media=""print"" srcset=""img/b.png"" />
              <source media=""screen"" srcset=""img/b.png, img/b_retina.png 2x"" />
              <img src=""img/b.png"" />
            </picture>
          </div>
        </lsb-content>
      </lsb-service-element>
      <acknowledgments><p>srcset fixture</p></acknowledgments>
    </div></div></div>
  </div>
</body>
</html>");

            LSBParser parser = new LSBParser();
            parser.ParseHTML(htmlPath).Wait();
            var hymns = parser.ServiceElements.Select(x => x.LSBElement).OfType<LSBElementHymn>().ToList();
            Assert.HasCount(2, hymns, "both hymns should have parsed");

            var descriptors = hymns[0].Images.First();
            Assert.AreEqual("img/a.png", descriptors.ScreenURL,
                "ScreenURL must not carry the ' 2x' size descriptor (it would 404 on download)");

            var retina = hymns[1].Images.First();
            Assert.AreEqual("img/b.png", retina.ScreenURL);
            Assert.AreEqual("img/b_retina.png", retina.RetinaScreenURL,
                "retina entry must keep its URL with the ' 2x' descriptor stripped");

            Directory.Delete(dir, true);
        }

        /// <summary>
        /// Full loader path with NO local file — the bitmap must come over HTTP through the
        /// real <c>WebHelpers.httpClient</c> (Polly retry policy included). The "web server"
        /// is a local <see cref="HttpListener"/> so the test is hermetic.
        /// </summary>
        [TestMethod]
        public void Loader_WebOnly_HttpBitmapLoads()
        {
            byte[] png = MakePngBytes();
            using (LocalPngServer server = new LocalPngServer(png))
            {
                string dir = Path.Combine(Path.GetTempPath(), "webassetload_" + Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(dir);
                string htmlPath = Path.Combine(dir, "service.html");
                // NO local file — img src does not exist on disk; the srcset is the live HTTP URL.
                File.WriteAllText(htmlPath, string.Format(@"<!DOCTYPE html>
<html>
<head><title>Web</title></head>
<body>
  <div id=""bulletin_surface"">
    <div><div><div>
      <lsb-service-element class=""hymn"">
        <div class=""caption-text"">Web Hymn</div>
        <div class=""subcaption-text"">Congregation</div>
        <lsb-content>
          <div class=""image"">
            <picture>
              <source media=""print"" srcset=""{0}"" />
              <source media=""screen"" srcset=""{0}"" />
              <img src=""does-not-exist-locally.png"" />
            </picture>
          </div>
        </lsb-content>
      </lsb-service-element>
      <acknowledgments><p>web fixture</p></acknowledgments>
    </div></div></div>
  </div>
</body>
</html>", server.Url));

                LSBParser parser = new LSBParser();
                parser.ParseHTML(htmlPath).Wait();
                var hymn = parser.ServiceElements.Select(x => x.LSBElement).OfType<LSBElementHymn>().FirstOrDefault();
                Assert.IsNotNull(hymn);
                Assert.HasCount(1, hymn.Images);
                Assert.AreEqual(server.Url, hymn.Images.First().ScreenURL);

                hymn.GetResourcesFromLocalOrWeb(dir).Wait();
                var line = hymn.Images.First();
                Assert.IsTrue(line.Loaded, "image line should load from the web (local file missing)");
                Assert.IsNotNull(line.Bitmap, "Bitmap should be non-null after web load");
                Assert.AreEqual(200, line.Bitmap.Width);
                Assert.AreEqual(40, line.Bitmap.Height);
                Directory.Delete(dir, true);
            }
        }

        static byte[] MakePngBytes()
        {
            using (Bitmap bmp = new Bitmap(200, 40, PixelFormat.Format32bppArgb))
            {
                using (Graphics g = Graphics.FromImage(bmp))
                {
                    g.Clear(Color.White);
                    g.FillRectangle(Brushes.Black, 10, 10, 180, 20);
                }
                using (MemoryStream ms = new MemoryStream())
                {
                    bmp.Save(ms, ImageFormat.Png);
                    return ms.ToArray();
                }
            }
        }

        /// <summary>
        /// Minimal single-file HTTP server: answers every request with the given PNG bytes.
        /// Binds a random localhost port (no admin rights needed for loopback prefixes).
        /// </summary>
        sealed class LocalPngServer : IDisposable
        {
            readonly HttpListener _listener;
            readonly Thread _thread;
            readonly byte[] _png;

            public string Url { get; } = "";

            public LocalPngServer(byte[] png)
            {
                _png = png;
                Exception? last = null;
                for (int i = 0; i < 10 && _listener == null; i++)
                {
                    int port = Random.Shared.Next(20000, 60000);
                    var l = new HttpListener();
                    l.Prefixes.Add($"http://127.0.0.1:{port}/");
                    try
                    {
                        l.Start();
                        _listener = l;
                        Url = $"http://127.0.0.1:{port}/img/hymn.png";
                    }
                    catch (Exception ex)
                    {
                        last = ex;
                        l.Close();
                    }
                }
                if (_listener == null)
                {
                    throw new InvalidOperationException("could not bind a local test server", last);
                }
                _thread = new Thread(ServerLoop) { IsBackground = true, Name = "LocalPngServer" };
                _thread.Start();
            }

            void ServerLoop()
            {
                while (_listener.IsListening)
                {
                    HttpListenerContext ctx;
                    try
                    {
                        ctx = _listener.GetContext();
                    }
                    catch
                    {
                        return; // listener stopped
                    }
                    try
                    {
                        ctx.Response.StatusCode = 200;
                        ctx.Response.ContentType = "image/png";
                        ctx.Response.ContentLength64 = _png.Length;
                        ctx.Response.OutputStream.Write(_png, 0, _png.Length);
                    }
                    catch
                    {
                        // client went away; nothing to do
                    }
                    finally
                    {
                        try
                        {
                            ctx.Response.Close();
                        }
                        catch
                        {
                            // best effort
                        }
                    }
                }
            }

            public void Dispose()
            {
                try
                {
                    _listener.Stop();
                }
                catch
                {
                    // best effort
                }
                try
                {
                    _listener.Close();
                }
                catch
                {
                    // best effort
                }
            }
        }
    }
}
