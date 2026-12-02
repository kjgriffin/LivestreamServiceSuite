using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;

using LutheRun.Parsers;
using LutheRun.Pilot;
using LutheRun.ReImport;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace LutheRun.ReImport.Tests
{
    /// <summary>
    /// W2.2 unit tests (feature-implementation-plan.md §D3, §6.3): the options fingerprint is the
    /// "options changed / base is stale" safety signal for re-import, so these pin its normative
    /// properties — determinism, sensitivity to every hashed input, the D6 macro rule (count +
    /// sha256, NOT count alone), the R10 capture isolation, and the (last, current) delta shape
    /// the options review panel binds to.
    /// </summary>
    [TestClass]
    public class OptionsHasherTests
    {
        #region Capture (shape + R10 isolation)

        [TestMethod]
        public void Capture_CapturesSettingsThemeLibsFilterAndCamerasByValue()
        {
            var options = new LSBImportOptions();
            options.Macros["Lib@Greeting"] = "Grace and peace";
            options.Macros["Lib@Signoff"] = "Go in peace";

            OptionsSnapshot snap = OptionsSnapshot.Capture(options);

            // Settings: the [BoolSetting] surface, name-keyed.
            Assert.IsTrue(snap.Settings.ContainsKey("UsePIPHymns"));
            Assert.IsTrue(snap.Settings["UsePIPHymns"]);
            Assert.IsFalse(snap.Settings["SoLikeImDoingAFuneralHereAndPsalm23sGonnaBeDoneResponsivelySoJustOverrideAnyOtherComplexReadingSettingsThatGetInTheWay"]);
            Assert.IsTrue(snap.Settings["RunWithSubPanels"], "internal-setter [BoolSetting] props must be captured too (read-only reflection)");

            // Theme lib names.
            Assert.AreEqual("Xenon.CommonColored", snap.ServiceThemeLib);
            Assert.AreEqual("Xenon.Anthems", snap.ServiceThemeLibAnthems);

            // Filter and PlannedCameras are captured as value-copied [BoolSetting] bools (plan :381).
            Assert.IsTrue(snap.Filter["Hymn"]);
            Assert.IsFalse(snap.Filter["Heading"]);
            Assert.IsTrue(snap.PlannedCameras["Pulpit"]);
            Assert.IsFalse(snap.PlannedCameras["Back"]);

            // Macros: count + sha256 (D6).
            Assert.AreEqual(2, snap.MacroCount);
            Assert.AreEqual(OptionsHasher.MacrosFingerprint(options.Macros), snap.MacrosSha256);
        }

        [TestMethod]
        public void Capture_IsIsolatedFromLaterMutationOfSharedOptions_R10()
        {
            var options = new LSBImportOptions();
            options.Macros["Lib@A"] = "1";

            OptionsSnapshot snap = OptionsSnapshot.Capture(options);
            string hashBefore = snap.Sha256;

            // Mutate the shared UI options AFTER capture (the R10 scenario: the UI copy moves on).
            options.UsePIPHymns = false;
            options.ServiceThemeLib = "Something.Else";
            options.Macros["Lib@B"] = "2";
            options.Filter.Hymn = false;

            Assert.IsTrue(snap.Settings["UsePIPHymns"], "captured settings must not move with the shared options");
            Assert.AreEqual("Xenon.CommonColored", snap.ServiceThemeLib);
            Assert.AreEqual(1, snap.MacroCount);
            Assert.IsTrue(snap.Filter["Hymn"]);
            Assert.AreEqual(hashBefore, snap.Sha256);
        }

        #endregion

        #region Hash (determinism + sensitivity)

        [TestMethod]
        public void Hash_Is64CharLowercaseHex()
        {
            OptionsSnapshot snap = OptionsSnapshot.Capture(new LSBImportOptions());
            Assert.AreEqual(64, snap.Sha256.Length);
            Assert.IsTrue(Regex.IsMatch(snap.Sha256, "^[0-9a-f]{64}$"), $"expected 64 lowercase hex chars, got '{snap.Sha256}'");
        }

        [TestMethod]
        public void Hash_IsDeterministic_AcrossInstancesAndDictionaryOrder()
        {
            OptionsSnapshot a = OptionsSnapshot.Capture(new LSBImportOptions());
            OptionsSnapshot b = OptionsSnapshot.Capture(new LSBImportOptions());
            Assert.AreEqual(a.Sha256, b.Sha256);
        }

        [TestMethod]
        public void Hash_IsSensitiveToEachHashedInput()
        {
            string baseHash = OptionsSnapshot.Capture(new LSBImportOptions()).Sha256;

            var o = new LSBImportOptions();
            o.OnlyKnownCaptions = false;
            Assert.AreNotEqual(baseHash, OptionsSnapshot.Capture(o).Sha256, "a [BoolSetting] flip must change the hash");

            o = new LSBImportOptions();
            o.ServiceThemeLib = "Xenon.Other";
            Assert.AreNotEqual(baseHash, OptionsSnapshot.Capture(o).Sha256, "service theme lib must change the hash");

            o = new LSBImportOptions();
            o.ServiceThemeLib_Anthems = "Xenon.Other";
            Assert.AreNotEqual(baseHash, OptionsSnapshot.Capture(o).Sha256, "anthem theme lib must change the hash");

            o = new LSBImportOptions();
            o.Filter.Hymn = false;
            Assert.AreNotEqual(baseHash, OptionsSnapshot.Capture(o).Sha256, "filter must change the hash");

            o = new LSBImportOptions();
            o.PlannedCameras.Organ = true;
            Assert.AreNotEqual(baseHash, OptionsSnapshot.Capture(o).Sha256, "planned cameras must change the hash");
        }

        [TestMethod]
        public void Hash_MacroValueChangeWithSameCount_ChangesHash_D6()
        {
            string baseHash = OptionsSnapshot.Capture(new LSBImportOptions()).Sha256;

            var o = new LSBImportOptions();
            o.Macros["Lib@Key"] = "value-1";
            string withMacro = OptionsSnapshot.Capture(o).Sha256;
            Assert.AreNotEqual(baseHash, withMacro, "adding a macro must change the hash");

            o.Macros["Lib@Key"] = "value-2"; // same count, new value
            Assert.AreNotEqual(withMacro, OptionsSnapshot.Capture(o).Sha256, "D6: a macro VALUE change at the same count must change the hash");
        }

        [TestMethod]
        public void Hash_PilotMapsAreNotHashed()
        {
            string baseHash = OptionsSnapshot.Capture(new LSBImportOptions()).Sha256;

            var o = new LSBImportOptions();
            o.PilotCamIdMap[CameraID.CENTER] = "CUSTOM";
            o.PilotPresetMap["center:sermon"] = "OTHER";
            o.PilotZoomMap["back:wide"] = "OTHER";
            Assert.AreEqual(baseHash, OptionsSnapshot.Capture(o).Sha256, "Pilot*Map dictionaries are operational, not generation-affecting");
        }

        #endregion

        #region MacrosFingerprint

        [TestMethod]
        public void MacrosFingerprint_IsIndependentOfInsertionOrder()
        {
            var a = new Dictionary<string, string> { ["x"] = "1", ["y"] = "2", ["z"] = "3" };
            var b = new Dictionary<string, string> { ["z"] = "3", ["y"] = "2", ["x"] = "1" };
            Assert.AreEqual(OptionsHasher.MacrosFingerprint(a), OptionsHasher.MacrosFingerprint(b));
        }

        [TestMethod]
        public void MacrosFingerprint_IsSensitiveToKeysValuesAndCount()
        {
            var a = new Dictionary<string, string> { ["k"] = "v" };
            Assert.AreNotEqual(OptionsHasher.MacrosFingerprint(a), OptionsHasher.MacrosFingerprint(new Dictionary<string, string> { ["k"] = "w" }), "value change");
            Assert.AreNotEqual(OptionsHasher.MacrosFingerprint(a), OptionsHasher.MacrosFingerprint(new Dictionary<string, string> { ["j"] = "v" }), "key change");
            Assert.AreNotEqual(OptionsHasher.MacrosFingerprint(a), OptionsHasher.MacrosFingerprint(new Dictionary<string, string> { ["k"] = "v", ["n"] = "x" }), "count change");
        }

        [TestMethod]
        public void MacrosFingerprint_NullAndEmptyAreTheSameDeterministicValue()
        {
            string n = OptionsHasher.MacrosFingerprint(null);
            string e = OptionsHasher.MacrosFingerprint(new Dictionary<string, string>());
            Assert.AreEqual(n, e);
            Assert.AreEqual(64, n.Length);
        }

        #endregion

        #region CanonicalJson

        [TestMethod]
        public void CanonicalJson_HasSpecFieldOrder_EscapesHostileValues()
        {
            var snap = new OptionsSnapshot
            {
                // Hostile value: quotes + backslash must be JSON-escaped in the canonical form.
                ServiceThemeLib = "we\"ird\\lib",
                // B inserted first: name-ordering (not insertion order) must win in the canonical form.
                Settings = new Dictionary<string, bool> { ["B"] = true, ["A"] = false },
            };

            string json = OptionsHasher.CanonicalJson(snap);

            int iSettings = json.IndexOf("\"settings\"", StringComparison.Ordinal);
            int iThemeLib = json.IndexOf("\"serviceThemeLib\"", StringComparison.Ordinal);
            int iAnthems = json.IndexOf("\"serviceThemeLibAnthems\"", StringComparison.Ordinal);
            int iFilter = json.IndexOf("\"filter\"", StringComparison.Ordinal);
            int iCameras = json.IndexOf("\"plannedCameras\"", StringComparison.Ordinal);
            int iMacroCount = json.IndexOf("\"macroCount\"", StringComparison.Ordinal);
            int iMacros = json.IndexOf("\"macrosSha256\"", StringComparison.Ordinal);

            Assert.IsTrue(iSettings >= 0 && iSettings < iThemeLib, "plan :381 field order: settings first");
            Assert.IsTrue(iThemeLib < iAnthems, "plan :381 field order: serviceThemeLib before serviceThemeLibAnthems");
            Assert.IsTrue(iAnthems < iFilter, "plan :381 field order: filter third");
            Assert.IsTrue(iFilter < iCameras, "plan :381 field order: plannedCameras fourth");
            Assert.IsTrue(iCameras < iMacroCount, "plan :381 field order: macroCount fifth");
            Assert.IsTrue(iMacroCount < iMacros, "plan :381 field order: macrosSha256 last");

            StringAssert.Contains(json, "we\\\"ird\\\\lib");
            Assert.IsTrue(
                json.IndexOf("\"A\":false", StringComparison.Ordinal) < json.IndexOf("\"B\":true", StringComparison.Ordinal),
                "dict keys must be name-ordered in the canonical form (insertion order must not leak in)");
        }

        #endregion

        #region Diff (last, current) pairs

        [TestMethod]
        public void Diff_IdenticalSnapshots_HasNoChanges()
        {
            OptionsSnapshot a = OptionsSnapshot.Capture(new LSBImportOptions());
            OptionsSnapshot b = OptionsSnapshot.Capture(new LSBImportOptions());
            OptionsDelta delta = OptionsHasher.Diff(a, b);
            Assert.IsFalse(delta.HasChanges);
            Assert.AreEqual(0, delta.Changes.Count);
        }

        [TestMethod]
        public void Diff_SingleSettingFlip_ReportsLastAndCurrentValue()
        {
            var last = new LSBImportOptions();
            var current = new LSBImportOptions();
            current.OnlyKnownCaptions = false;

            OptionsDelta delta = OptionsHasher.Diff(OptionsSnapshot.Capture(last), OptionsSnapshot.Capture(current));

            Assert.AreEqual(1, delta.Changes.Count);
            OptionChange change = delta.Changes[0];
            Assert.AreEqual("OnlyKnownCaptions", change.Name);
            Assert.IsTrue((bool)change.Previous);
            Assert.IsFalse((bool)change.Current);
            Assert.IsFalse(change.AffectsElementCount);
        }

        [TestMethod]
        public void Diff_FilterChange_IsPrefixedAndFlaggedAsCountAffecting()
        {
            var last = new LSBImportOptions();
            var current = new LSBImportOptions();
            current.Filter.Hymn = false;

            OptionsDelta delta = OptionsHasher.Diff(OptionsSnapshot.Capture(last), OptionsSnapshot.Capture(current));

            Assert.AreEqual(1, delta.Changes.Count);
            Assert.AreEqual("Filter.Hymn", delta.Changes[0].Name);
            Assert.IsTrue(delta.Changes[0].AffectsElementCount, "Filter.* selects which element types are emitted (plan §10.3 pre-warn)");
        }

        [TestMethod]
        public void Diff_PlannedCamerasChange_IsPrefixedNotCountAffecting()
        {
            var last = new LSBImportOptions();
            var current = new LSBImportOptions();
            current.PlannedCameras.Organ = true;

            OptionsDelta delta = OptionsHasher.Diff(OptionsSnapshot.Capture(last), OptionsSnapshot.Capture(current));

            Assert.AreEqual(1, delta.Changes.Count);
            Assert.AreEqual("PlannedCameras.Organ", delta.Changes[0].Name);
            Assert.IsFalse(delta.Changes[0].AffectsElementCount);
        }

        [TestMethod]
        public void Diff_MacroValueChangeSameCount_ReportsMacrosNotMacroCount_D6()
        {
            var last = new LSBImportOptions();
            last.Macros["Lib@Key"] = "v1";
            var current = new LSBImportOptions();
            current.Macros["Lib@Key"] = "v2";

            OptionsDelta delta = OptionsHasher.Diff(OptionsSnapshot.Capture(last), OptionsSnapshot.Capture(current));

            Assert.AreEqual(1, delta.Changes.Count);
            Assert.AreEqual("Macros", delta.Changes[0].Name, "D6: a value change at the same count is a 'Macros' change, not a 'MacroCount' change");
        }

        [TestMethod]
        public void Diff_MacroCountChange_ReportsMacroCount()
        {
            var last = new LSBImportOptions();
            var current = new LSBImportOptions();
            current.Macros["Lib@Key"] = "v1";

            OptionsDelta delta = OptionsHasher.Diff(OptionsSnapshot.Capture(last), OptionsSnapshot.Capture(current));

            Assert.AreEqual(1, delta.Changes.Count);
            Assert.AreEqual("MacroCount", delta.Changes[0].Name);
        }

        [TestMethod]
        public void Diff_ASettingAbsentOnOneSide_ReportsNullForThatSide()
        {
            var absent = new OptionsSnapshot { Settings = new Dictionary<string, bool> { ["A"] = true } };
            var present = new OptionsSnapshot { Settings = new Dictionary<string, bool> { ["A"] = true, ["B"] = true } };

            OptionsDelta delta = OptionsHasher.Diff(absent, present);

            Assert.AreEqual(1, delta.Changes.Count);
            Assert.AreEqual("B", delta.Changes[0].Name);
            Assert.IsNull(delta.Changes[0].Previous);
            Assert.IsTrue((bool)delta.Changes[0].Current);
        }

        [TestMethod]
        public void Diff_NullSnapshots_AreTreatedAsEmpty()
        {
            Assert.IsFalse(OptionsHasher.Diff(null, null).HasChanges);
            Assert.IsTrue(OptionsHasher.Diff(null, OptionsSnapshot.Capture(new LSBImportOptions())).HasChanges);
        }

        #endregion
    }
}
