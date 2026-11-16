using LutheRun.Elements;
using LutheRun.Elements.Interface;
using LutheRun.Elements.LSB;

using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace LutheRun.ReImport
{
    /// <summary>
    /// Deterministic cross-run element identity (feature-implementation-plan.md §D2, W2.1).
    ///
    /// <c>ElementOrder</c> is a per-run sequence number and <c>Ancestory</c> a per-run Guid —
    /// neither is stable across re-imports. The fingerprint is (plan §D2):
    ///
    ///   fingerprint = sha1( type
    ///                 + "|" + canonical(caption)
    ///                 + "|" + canonical(subcaption)
    ///                 + "|" + canonical(referenceOrTitle)
    ///                 + "|" + intraTypeIndex )
    ///
    /// where <see cref="Canonical"/> is trim, collapse whitespace, lowercase, strip
    /// leading/trailing punctuation, and intraTypeIndex is the 0-based index among same-type
    /// elements in document order. The fingerprint is the element's identity for the three-way
    /// diff/merge: marker id = first 4 hex (ABNF el-XXXX, plan §6.1), marker src = first 16 hex
    /// (plan §D1), and the full value is what the snapshot (plan §D3) and the chunk aligner (W3.1)
    /// key on.
    ///
    /// Pure and total: no I/O, no DOM access, null-safe on parts — unit-testable in isolation.
    /// </summary>
    public static class ElementFingerprinter
    {
        /// <summary>
        /// Fallback type name for an emitted element with no <see cref="ILSBElement"/> backing
        /// (an element emitted from raw XenonCode only). A stable literal distinct from every
        /// real element type name, so such elements still get a well-formed id and src.
        /// </summary>
        public const string RawElementTypeName = "LSBElement";

        static readonly Regex WhitespaceCollapse = new Regex("\\s+");

        /// <summary>
        /// The §D2 fingerprint: sha1 over <c>type | canonical(caption) | canonical(subcaption) |
        /// canonical(referenceOrTitle) | intraTypeIndex</c> as lowercase hex (40 chars). Pure:
        /// null parts are treated as empty strings.
        /// </summary>
        public static string Fingerprint(string typeSimpleName, string caption, string subcaption, string referenceOrTitle, int intraTypeIndex)
        {
            string input = typeSimpleName
                + "|" + Canonical(caption)
                + "|" + Canonical(subcaption)
                + "|" + Canonical(referenceOrTitle)
                + "|" + intraTypeIndex.ToString(System.Globalization.CultureInfo.InvariantCulture);
            return Sha1Hex(input);
        }

        /// <summary>
        /// Fingerprint of a parsed element at its intra-type index. A null element (raw XenonCode
        /// only) is fingerprinted under <see cref="RawElementTypeName"/> with empty parts.
        /// </summary>
        public static string Fingerprint(ILSBElement element, int intraTypeIndex)
        {
            Parts parts = element != null ? ExtractParts(element) : new Parts();
            return Fingerprint(TypeNameOf(element), parts.Caption, parts.SubCaption, parts.ReferenceOrTitle, intraTypeIndex);
        }

        /// <summary>
        /// The type name used in the fingerprint: the concrete element type's simple name, or
        /// <see cref="RawElementTypeName"/> for a null element.
        /// </summary>
        public static string TypeNameOf(ILSBElement element)
        {
            return element != null ? element.GetType().Name : RawElementTypeName;
        }

        /// <summary>
        /// The marker id for a fingerprint: <c>el-</c> + first 4 hex (ABNF id-value, plan §6.1).
        /// </summary>
        public static string ShortId(string fingerprint)
        {
            return "el-" + fingerprint.Substring(0, 4);
        }

        /// <summary>
        /// The marker <c>src</c> attribute: first 16 hex of the fingerprint (plan §D1).
        /// </summary>
        public static string ShortSrc(string fingerprint)
        {
            return fingerprint.Substring(0, 16);
        }

        /// <summary>
        /// The §D2 canonical form: trim, collapse internal whitespace to single spaces, lowercase
        /// (invariant culture), strip leading/trailing punctuation. Null/empty → empty string.
        /// </summary>
        public static string Canonical(string value)
        {
            if (string.IsNullOrEmpty(value)) return string.Empty;
            string s = WhitespaceCollapse.Replace(value.Trim(), " ").ToLowerInvariant();
            int start = 0;
            while (start < s.Length && char.IsPunctuation(s[start])) start++;
            int end = s.Length;
            while (end > start && char.IsPunctuation(s[end - 1])) end--;
            return s.Substring(start, end - start);
        }

        /// <summary>
        /// The per-type identity attribute mapping (plan §D2: "a small per-type mapping table"):
        /// each element type's caption, subcaption and reference-or-title from its public
        /// properties. Types without a stable public label (<c>LSBElementLiturgySung</c>,
        /// <c>LSBElementResponsiveLiturgy</c>, <c>InsertTitlepage</c>, <c>ScriptedWrapper</c>)
        /// fingerprint on type + intra-type index alone.
        /// </summary>
        public static Parts ExtractParts(ILSBElement element)
        {
            switch (element)
            {
                case LSBElementHymn hymn:
                    return new Parts { Caption = hymn.Caption, SubCaption = hymn.SubCaption };
                case LSBElementCaption caption:
                    return new Parts { Caption = caption.Caption, SubCaption = caption.SubCaption };
                case LSBElementReading reading:
                    return new Parts { Caption = reading.ReadingTitle, ReferenceOrTitle = reading.ReadingReference };
                case LSBElementReadingComplex complexReading:
                    return new Parts { Caption = complexReading.ReadingTitle, ReferenceOrTitle = complexReading.ReadingReference };
                case LSBElementLiturgy liturgy:
                    return new Parts { Caption = liturgy.LiturgyText };
                case LSBElementIntroit introit:
                    return new Parts { Caption = introit.Caption };
                case LSBElementHeading heading:
                    return new Parts { Caption = heading.Heading };
                case LSBElementAcknowledments acknowledments:
                    return new Parts { Caption = acknowledments.Text };
                case LSBElementIsPrefab prefab:
                    return new Parts { Caption = prefab.Prefab, ReferenceOrTitle = prefab.SourceText };
                case LSBElementUnknown unknown:
                    return new Parts { Caption = unknown.Unknown };
                case LSBElementUnknownFromContent fromContent:
                    return new Parts { Caption = fromContent.TextContent };
                case ExternalPrefab externalPrefab:
                    return new Parts { Caption = externalPrefab.PrefabCommand, ReferenceOrTitle = externalPrefab.TypeIdentifier };
                // LSBElementLiturgySung, LSBElementResponsiveLiturgy, InsertTitlepage and ScriptedWrapper
                // have no stable public label, so they fall through to default and fingerprint on
                // type + intra-type index alone (ScriptedWrapper's contents are private).
                default:
                    return new Parts();
            }
        }

        private static string Sha1Hex(string input)
        {
            byte[] hash;
            using (SHA1 sha1 = SHA1.Create())
            {
                hash = sha1.ComputeHash(Encoding.UTF8.GetBytes(input));
            }
            StringBuilder sb = new StringBuilder(hash.Length * 2);
            for (int i = 0; i < hash.Length; i++)
            {
                sb.Append(hash[i].ToString("x2", System.Globalization.CultureInfo.InvariantCulture));
            }
            return sb.ToString();
        }

        /// <summary>The three §D2 identity slots (caption, subcaption, reference-or-title).</summary>
        public class Parts
        {
            public string Caption { get; set; }
            public string SubCaption { get; set; }
            public string ReferenceOrTitle { get; set; }
        }
    }
}
