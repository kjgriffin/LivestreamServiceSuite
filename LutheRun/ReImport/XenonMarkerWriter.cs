using System;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

namespace LutheRun.ReImport
{
    /// <summary>
    /// Emits the <c>/// @lsb-import v1</c> provenance markers that delimit import chunks in the
    /// generated Xenon text (feature-implementation-plan.md §D1, §6.1, W1.1).
    ///
    /// This class is pure emission: it takes already-computed attribute values and produces the
    /// marker lines. It performs no fingerprinting, no DOM access and no I/O, so it can be unit
    /// tested in isolation (W1.4 round-trip tests).
    ///
    /// Grammar (normative, plan §6.1 ABNF):
    ///   start-marker = "/// @lsb-import" SP "v1" SP 1*attr
    ///   end-marker   = "/// @lsb-import" SP "/v1" SP id-attr
    /// Emitters place markers on their own lines, with no leading indentation, ASCII only
    /// (plan §6.1). Attribute values are sanitized to a marker-safe subset: no quotes, no newlines,
    /// no <c>/*</c> or <c>*/</c> (the Xenon lexer strips block comments before single-line comments,
    /// so an unbalanced <c>/*</c> in a value would swallow real code — W0.1 spike, plan §D1).
    /// </summary>
    public class XenonMarkerWriter
    {
        /// <summary>The literal marker prefix shared by start and end markers.</summary>
        public const string MarkerPrefix = "/// @lsb-import";

        /// <summary>Start-marker version token.</summary>
        public const string StartToken = "v1";

        /// <summary>End-marker version token.</summary>
        public const string EndToken = "/v1";

        /// <summary>
        /// Maximum length (chars) of the emitted <c>gen</c> value before it is replaced by a hash
        /// of the full value (plan §D1: "if longer than 120 chars, truncated to a hash").
        /// </summary>
        public const int GenValueMaxLength = 120;

        /// <summary>
        /// Builds a start-marker line (no trailing newline). Attribute order is fixed:
        /// <c>id</c>, <c>type</c>, <c>block</c>, <c>order</c>, <c>inf</c>, <c>src</c>, <c>gen</c>.
        /// Null/absent attributes are omitted.
        /// </summary>
        public static string StartMarker(
            string id,
            string type = null,
            string block = null,
            int? order = null,
            bool? inferred = null,
            string src = null,
            string gen = null)
        {
            StringBuilder sb = new StringBuilder();
            sb.Append(MarkerPrefix).Append(' ').Append(StartToken);
            sb.Append(' ').Append("id=\"").Append(SanitizeId(id)).Append('"');
            if (!string.IsNullOrEmpty(type)) sb.Append(' ').Append("type=\"").Append(SanitizeValue(type)).Append('"');
            if (!string.IsNullOrEmpty(block)) sb.Append(' ').Append("block=\"").Append(SanitizeValue(block)).Append('"');
            if (order.HasValue) sb.Append(' ').Append("order=\"").Append(order.Value.ToString(System.Globalization.CultureInfo.InvariantCulture)).Append('"');
            if (inferred.HasValue) sb.Append(' ').Append("inf=\"").Append(inferred.Value ? "true" : "false").Append('"');
            if (!string.IsNullOrEmpty(src)) sb.Append(' ').Append("src=\"").Append(SanitizeValue(src)).Append('"');
            if (!string.IsNullOrEmpty(gen)) sb.Append(' ').Append("gen=\"").Append(SanitizeGen(gen)).Append('"');
            return sb.ToString();
        }

        /// <summary>
        /// Builds an end-marker line (no trailing newline). The end marker carries only <c>id</c>
        /// (plan §D1: "End marker: <c>id</c> only").
        /// </summary>
        public static string EndMarker(string id)
        {
            return MarkerPrefix + " " + EndToken + " id=\"" + SanitizeId(id) + "\"";
        }

        /// <summary>
        /// Wraps a chunk's content in a start/end marker pair. The start and end markers are each on
        /// their own line with no leading indentation, and the result ends with a newline so that a
        /// chunk concatenated immediately after another keeps its markers on their own lines.
        /// </summary>
        /// <param name="id">The chunk id (<c>el-XXXX</c> or <c>sys:…</c>).</param>
        /// <param name="content">The chunk's Xenon code (the text between the markers).</param>
        /// <param name="type">Element type name (system chunks pass null).</param>
        /// <param name="block">LSB block type name (system chunks pass null).</param>
        /// <param name="order">Element order (system chunks pass null).</param>
        /// <param name="inferred">Whether the element was added by inference (system chunks pass null).</param>
        /// <param name="src">First 16 hex chars of the element fingerprint (system chunks pass null).</param>
        /// <param name="gen">Generator string (system chunks pass null).</param>
        public static string WrapChunk(
            string id,
            string content,
            string type = null,
            string block = null,
            int? order = null,
            bool? inferred = null,
            string src = null,
            string gen = null)
        {
            string nl = Environment.NewLine;
            // Trim only trailing line breaks (not spaces, which may be meaningful) so the end marker
            // sits on its own line immediately after the content.
            string body = (content ?? string.Empty).TrimEnd('\r', '\n');
            return StartMarker(id, type, block, order, inferred, src, gen) + nl + body + nl + EndMarker(id) + nl;
        }

        /// <summary>
        /// Sanitizes a marker <c>id</c> value. Ids are constrained by the ABNF to
        /// <c>el-XXXX</c> / <c>sys:…</c>; this defensively strips anything outside
        /// <c>[a-zA-Z0-9:-]</c> so a malformed id can never break the marker line.
        /// </summary>
        public static string SanitizeId(string id)
        {
            if (string.IsNullOrEmpty(id)) return string.Empty;
            return new string(id.Where(c =>
                (c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z') || (c >= '0' && c <= '9') || c == '-' || c == ':').ToArray());
        }

        /// <summary>
        /// Sanitizes a general attribute value to the marker-safe subset: quotes, newlines and block
        /// comment tokens are neutralized, and non-printable-ASCII characters are dropped (plan §D1,
        /// §6.1: "no quotes, no newlines, no <c>/*</c>, no <c>*/</c>" + "ASCII only").
        /// </summary>
        public static string SanitizeValue(string value)
        {
            if (string.IsNullOrEmpty(value)) return string.Empty;
            value = value.Replace("\"", "'");
            value = value.Replace("\r", " ").Replace("\n", " ");
            value = value.Replace("/*", " ").Replace("*/", " ");
            return new string(value.Where(c => c >= 0x20 && c <= 0x7e).ToArray());
        }

        /// <summary>
        /// Sanitizes the <c>gen</c> value: same rules as <see cref="SanitizeValue"/>, but if the result
        /// exceeds <see cref="GenValueMaxLength"/> chars it is replaced by the first 16 hex chars of
        /// the SHA-1 of the full value (plan §D1: "if longer than 120 chars, truncated to a hash").
        /// The full string lives in the snapshot; the marker copy only needs to be parseable and stable.
        /// </summary>
        public static string SanitizeGen(string value)
        {
            string clean = SanitizeValue(value);
            if (clean.Length <= GenValueMaxLength) return clean;
            using (SHA1 sha1 = SHA1.Create())
            {
                byte[] hash = sha1.ComputeHash(Encoding.UTF8.GetBytes(clean));
                return string.Concat(hash.Select(b => b.ToString("x2"))).Substring(0, 16);
            }
        }
    }
}
