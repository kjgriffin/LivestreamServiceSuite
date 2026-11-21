using System;
using System.Collections.Generic;
using System.IO;
using System.Text.RegularExpressions;

namespace LutheRun.ReImport
{
    /// <summary>
    /// Resolves local asset references in a saved HTML fragment to files on disk and rewrites
    /// them to absolute <c>file:///</c> URIs, so a preview rendered from a temp location (the
    /// re-import diff window's temp page) can still load the source service's sidecar images
    /// and other local assets.
    /// <para>
    /// Pure string/file logic — no I/O outside <c>File.Exists</c> (and that is wrapped), no new
    /// dependencies, never throws. The rewrite only ever replaces a reference whose file
    /// actually exists on disk, and leaves every other reference (absolute, root-relative,
    /// <c>data:</c>, or simply missing) exactly as it was — a rewrite can only ever make a
    /// reference resolve, never break one.
    /// <para>
    /// Handles the reference shapes real saved services use:
    /// <list type="bullet">
    ///   <item><c>src="…"</c> (and <c>data-src="…"</c>) — <c>&lt;img&gt;</c> and friends.</item>
    ///   <item><c>srcset="…"</c> — <c>&lt;picture&gt;/&lt;source&gt;</c>, with each entry's
    ///       descriptor (<c>1x</c>/<c>2x</c>/<c>100w</c>) preserved.</item>
    ///   <item><c>url(…)</c> — <c>background-image</c>, <c>background</c>, <c>@import url(…)</c>,
    ///       quoted or bare.</item>
    /// </list>
    /// The attribute name (<c>src=</c>/<c>srcset=</c>) and the <c>url()</c> wrapper are captured
    /// and echoed back, so the rewrite replaces only the reference value — never the markup
    /// around it. Folder/file names that a browser percent-encoded when saving (a space as
    /// <c>%20</c>) resolve to the real space on disk: the raw reference is tried first, then its
    /// decoded form — the same rule and order the engine already uses to resolve hymn images.
    /// </summary>
    public static class HtmlAssetRefs
    {
        // Group 1 is the attribute/value prefix (src= / srcset= / url() ) and is echoed back by
        // the replacement; only group 2 (the reference value) is ever rewritten.
        private static readonly Regex SrcRegex = new Regex(
            @"(\bsrc\s*=\s*)(""[^""]*""|'[^']*')",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        private static readonly Regex SrcsetRegex = new Regex(
            @"(\bsrcset\s*=\s*)(""[^""]*""|'[^']*')",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        private static readonly Regex UrlRegex = new Regex(
            @"(\burl\s*\()\s*(""[^""]*""|'[^']*'|[^"")]+)\s*(\))",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        /// <summary>
        /// Resolves <paramref name="reference"/> (relative to <paramref name="baseDir"/>) to an
        /// existing file on disk. Returns <c>false</c> (with <c>fullPath = null</c>) when it can't
        /// — including when the reference is absolute/root-relative/scheme-qualified, or the file
        /// is not found. Never throws.
        /// </summary>
        public static bool TryResolveLocal(string baseDir, string reference, out string fullPath)
        {
            fullPath = null;

            if (string.IsNullOrWhiteSpace(baseDir) || string.IsNullOrWhiteSpace(reference))
            {
                return false;
            }

            string value = reference.Trim();

            // Root-relative ("/x") and anything with a scheme or drive letter ("http:", "data:",
            // "file:", "C:") can't be resolved against the source directory — only bare relative
            // paths can.
            if (value.StartsWith("/", StringComparison.Ordinal) || value.IndexOf(':') > 0)
            {
                return false;
            }

            // The on-disk file carries neither a fragment nor a query.
            int cut = value.Length;
            foreach (char c in new[] { '#', '?' })
            {
                int i = value.IndexOf(c);
                if (i >= 0 && i < cut)
                {
                    cut = i;
                }
            }

            value = value.Substring(0, cut).Trim();
            if (value.Length == 0)
            {
                return false;
            }

            // Candidates, in this order: the raw reference, then its percent-decoded form when it
            // differs (a browser-saved space is "%20" in the HTML, a real space on disk). Raw first
            // so a file literally named "a%20b.png" still wins over "a b.png".
            string decoded;
            try
            {
                decoded = Uri.UnescapeDataString(value);
            }
            catch
            {
                decoded = value;
            }

            string[] candidates = (decoded == value)
                ? new[] { value }
                : new[] { value, decoded };

            foreach (string candidate in candidates)
            {
                try
                {
                    string full = Path.GetFullPath(Path.Combine(baseDir, candidate));
                    if (File.Exists(full))
                    {
                        fullPath = full;
                        return true;
                    }
                }
                catch
                {
                    // Illegal path characters / access error — skip this candidate.
                }
            }

            return false;
        }

        /// <summary>
        /// Rewrites the local asset references in <paramref name="html"/> (the shapes listed in
        /// the type remarks) to absolute <c>file:///</c> URIs, resolved against
        /// <paramref name="baseDir"/>. Returns <paramref name="html"/> unchanged when it is
        /// null/empty or <paramref name="baseDir"/> is null/empty. Never throws.
        /// </summary>
        public static string RewriteLocalRefs(string html, string baseDir)
        {
            if (string.IsNullOrEmpty(html) || string.IsNullOrEmpty(baseDir))
            {
                return html;
            }

            string result = SrcRegex.Replace(
                html,
                delegate(Match m) { return m.Groups[1].Value + RewriteValue(m.Groups[2].Value, baseDir); });

            result = SrcsetRegex.Replace(
                result,
                delegate(Match m) { return m.Groups[1].Value + RewriteSrcset(m.Groups[2].Value, baseDir); });

            return UrlRegex.Replace(
                result,
                delegate(Match m) { return m.Groups[1].Value + RewriteValue(m.Groups[2].Value, baseDir) + m.Groups[3].Value; });
        }

        // ── internals ──────────────────────────────────────────────────────────

        /// <summary>
        /// Rewrites a single reference value (a quoted or bare token) to a file URI when its file
        /// exists on disk; otherwise returns the value exactly as it was.
        /// </summary>
        private static string RewriteValue(string value, string baseDir)
        {
            string v = value.Trim();
            if (v.Length == 0)
            {
                return value;
            }

            char quote = QuoteOf(v);
            string raw = (quote != (char)0) ? v.Substring(1, v.Length - 2).Trim() : v;
            if (raw.Length == 0)
            {
                return value;
            }

            if (TryResolveLocal(baseDir, raw, out string full))
            {
                try
                {
                    string uri = new Uri(full).AbsoluteUri;
                    return (quote != (char)0) ? quote + uri + quote : uri;
                }
                catch
                {
                    // URI construction failed — leave the reference alone.
                }
            }

            return value;
        }

        /// <summary>
        /// Rewrites a <c>srcset</c> value: each comma-separated entry's URL is resolved (the
        /// descriptor — <c>1x</c>/<c>2x</c>/<c>w</c> — preserved); unresolvable entries are left
        /// exactly as they were.
        /// </summary>
        private static string RewriteSrcset(string value, string baseDir)
        {
            char quote = QuoteOf(value);
            string raw = (quote != (char)0) ? value.Substring(1, value.Length - 2) : value;
            raw = raw.Trim();
            if (raw.Length == 0)
            {
                return value;
            }

            string[] entries = raw.Split(',');
            var rebuilt = new List<string>(entries.Length);

            foreach (string entry in entries)
            {
                string e = entry.Trim();
                if (e.Length == 0)
                {
                    rebuilt.Add(e);
                    continue;
                }

                // The URL is the first whitespace-delimited token; the remainder (if any) is the
                // descriptor.
                int ws = IndexOfWhitespace(e);
                string url = (ws >= 0) ? e.Substring(0, ws) : e;
                string desc = (ws >= 0) ? e.Substring(ws) : "";

                if (TryResolveLocal(baseDir, url, out string full))
                {
                    try
                    {
                        rebuilt.Add(new Uri(full).AbsoluteUri + desc);
                        continue;
                    }
                    catch
                    {
                        // Fall through — leave the entry alone.
                    }
                }

                rebuilt.Add(e);
            }

            string joined = string.Join(", ", rebuilt);
            return (quote != (char)0) ? quote + joined + quote : joined;
        }

        /// <summary>Returns the surrounding quote character of a quoted token, or 0 if bare.</summary>
        private static char QuoteOf(string s)
        {
            return (s.Length >= 2
                    && (s[0] == '"' || s[0] == '\'')
                    && s[s.Length - 1] == s[0])
                ? s[0]
                : (char)0;
        }

        private static int IndexOfWhitespace(string s)
        {
            for (int i = 0; i < s.Length; i++)
            {
                char c = s[i];
                if (c == ' ' || c == '\t' || c == '\r' || c == '\n')
                {
                    return i;
                }
            }

            return -1;
        }
    }
}
