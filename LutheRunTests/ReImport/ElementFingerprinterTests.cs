using System.Text.RegularExpressions;

using LutheRun.Elements;
using LutheRun.Elements.Interface;
using LutheRun.Elements.LSB;
using LutheRun.Pilot;
using LutheRun.ReImport;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace LutheRun.ReImport.Tests
{
    /// <summary>
    /// W2.1 unit tests (feature-implementation-plan.md §D2): the §D2 fingerprint is the element's
    /// cross-run identity, so these pin its normative properties — the canonical() form, the exact
    /// sha1 over the five §D2 fields, determinism, per-field sensitivity, and the id/src derivations
    /// that the snapshot index and the (W3.1) chunk aligner rely on.
    /// </summary>
    [TestClass]
    public class ElementFingerprinterTests
    {
        #region Canonical

        [TestMethod]
        public void Canonical_TrimsCollapsesLowercasesAndStripsPunctuation()
        {
            Assert.AreEqual("o lord, our god", ElementFingerprinter.Canonical("  O  Lord, our God! "));
            Assert.AreEqual("a b c", ElementFingerprinter.Canonical("A\tB  C"));
            Assert.AreEqual("heading", ElementFingerprinter.Canonical("##heading##"));
            Assert.AreEqual("psalm 23", ElementFingerprinter.Canonical("Psalm\t23"));
            Assert.AreEqual("491", ElementFingerprinter.Canonical("  491  "));
        }

        [TestMethod]
        public void Canonical_AllPunctuationNullAndEmptyBecomeEmptyString()
        {
            Assert.AreEqual("", ElementFingerprinter.Canonical("..."));
            Assert.AreEqual("", ElementFingerprinter.Canonical("!!!"));
            Assert.AreEqual("", ElementFingerprinter.Canonical(null));
            Assert.AreEqual("", ElementFingerprinter.Canonical(""));
            Assert.AreEqual("", ElementFingerprinter.Canonical("   "));
        }

        #endregion

        #region fingerprint core

        [TestMethod]
        public void Fingerprint_Is40CharLowercaseHex()
        {
            string fp = ElementFingerprinter.Fingerprint("LSBElementHymn", "O Lord", "", "491", 0);
            Assert.AreEqual(40, fp.Length);
            Assert.IsTrue(Regex.IsMatch(fp, "^[0-9a-f]{40}$"), $"expected 40 lowercase hex chars, got '{fp}'");
        }

        [TestMethod]
        public void Fingerprint_IsDeterministic()
        {
            string a = ElementFingerprinter.Fingerprint("LSBElementHymn", "O Lord", "", "491", 0);
            string b = ElementFingerprinter.Fingerprint("LSBElementHymn", "O Lord", "", "491", 0);
            Assert.AreEqual(a, b);
        }

        [TestMethod]
        public void Fingerprint_IsSensitiveToEveryField()
        {
            string baseFp = ElementFingerprinter.Fingerprint("LSBElementHymn", "O Lord", "", "491", 0);
            Assert.AreNotEqual(baseFp, ElementFingerprinter.Fingerprint("LSBElementCaption", "O Lord", "", "491", 0), "type must affect the fingerprint");
            Assert.AreNotEqual(baseFp, ElementFingerprinter.Fingerprint("LSBElementHymn", "O Lord, Our God", "", "491", 0), "caption must affect the fingerprint");
            Assert.AreNotEqual(baseFp, ElementFingerprinter.Fingerprint("LSBElementHymn", "O Lord", "sub", "491", 0), "subcaption must affect the fingerprint");
            Assert.AreNotEqual(baseFp, ElementFingerprinter.Fingerprint("LSBElementHymn", "O Lord", "", "492", 0), "reference/title must affect the fingerprint");
            Assert.AreNotEqual(baseFp, ElementFingerprinter.Fingerprint("LSBElementHymn", "O Lord", "", "491", 1), "intra-type index must affect the fingerprint");
        }

        [TestMethod]
        public void Fingerprint_CanonicalizesTrivialVariants()
        {
            // Same identity under §D2 canonicalization (trim/collapse/lowercase/strip punctuation).
            string a = ElementFingerprinter.Fingerprint("LSBElementHymn", "  O  Lord, Our God! ", null, null, 0);
            string b = ElementFingerprinter.Fingerprint("LSBElementHymn", "o lord, our god", "", "", 0);
            Assert.AreEqual(a, b);
        }

        [TestMethod]
        public void Fingerprint_TreatsNullAndEmptyPartsIdentically()
        {
            Assert.AreEqual(
                ElementFingerprinter.Fingerprint("T", null, null, null, 0),
                ElementFingerprinter.Fingerprint("T", "", "", "", 0));
        }

        #endregion

        #region id and src derivation

        [TestMethod]
        public void ShortId_IsElPrefixPlusFirstFourHex()
        {
            string fp = ElementFingerprinter.Fingerprint("LSBElementHymn", "O Lord", "", "", 3);
            string id = ElementFingerprinter.ShortId(fp);
            Assert.AreEqual("el-" + fp.Substring(0, 4), id);
            // ABNF id-value for elements (plan §6.1): el- + 1-4 hex.
            Assert.IsTrue(Regex.IsMatch(id, "^el-[0-9a-f]{4}$"), $"id '{id}' violates the ABNF id-value shape");
        }

        [TestMethod]
        public void ShortSrc_IsFirstSixteenHex()
        {
            string fp = ElementFingerprinter.Fingerprint("LSBElementHymn", "O Lord", "", "", 3);
            string src = ElementFingerprinter.ShortSrc(fp);
            Assert.AreEqual(fp.Substring(0, 16), src);
            Assert.AreEqual(16, src.Length);
        }

        #endregion

        #region per-type extraction

        [TestMethod]
        public void ExtractParts_LSBElementIsPrefab_UsesPrefabAndSourceText()
        {
            ElementFingerprinter.Parts parts = ElementFingerprinter.ExtractParts(
                new LSBElementIsPrefab("prefab 'my-prefab'", "source text", null, Pilot.BlockType.UNKNOWN));
            Assert.AreEqual("prefab 'my-prefab'", parts.Caption);
            Assert.AreEqual("source text", parts.ReferenceOrTitle);
            Assert.IsTrue(string.IsNullOrEmpty(parts.SubCaption));
        }

        [TestMethod]
        public void ExtractParts_ExternalPrefab_UsesCommandAndTypeIdentifier()
        {
            ElementFingerprinter.Parts parts = ElementFingerprinter.ExtractParts(
                new ExternalPrefab("prefab 'x'", "Hymn491", Pilot.BlockType.UNKNOWN));
            Assert.AreEqual("prefab 'x'", parts.Caption);
            Assert.AreEqual("Hymn491", parts.ReferenceOrTitle);
        }

        [TestMethod]
        public void ExtractParts_UnknownTypesReturnEmptyParts()
        {
            // InsertTitlepage has no stable public label — identity is type + intra-type index.
            ElementFingerprinter.Parts parts = ElementFingerprinter.ExtractParts(new InsertTitlepage());
            Assert.IsTrue(string.IsNullOrEmpty(parts.Caption));
            Assert.IsTrue(string.IsNullOrEmpty(parts.SubCaption));
            Assert.IsTrue(string.IsNullOrEmpty(parts.ReferenceOrTitle));
        }

        [TestMethod]
        public void Fingerprint_NullElement_UsesRawTypeNameFallback()
        {
#pragma warning disable CS8600 // Intentional: exercising the null-element fallback path.
            ILSBElement nullElement = null;
#pragma warning restore CS8600
            Assert.AreEqual(
                ElementFingerprinter.Fingerprint(nullElement, 2),
                ElementFingerprinter.Fingerprint(ElementFingerprinter.RawElementTypeName, null, null, null, 2));
        }

        [TestMethod]
        public void TypeNameOf_UsesConcreteTypeSimpleName()
        {
            Assert.AreEqual("LSBElementIsPrefab", ElementFingerprinter.TypeNameOf(new LSBElementIsPrefab("c", "t", null, Pilot.BlockType.UNKNOWN)));
#pragma warning disable CS8600 // Intentional: exercising the null-element fallback path.
            Assert.AreEqual(ElementFingerprinter.RawElementTypeName, ElementFingerprinter.TypeNameOf((ILSBElement)null));
#pragma warning restore CS8600
        }

        #endregion
    }
}
