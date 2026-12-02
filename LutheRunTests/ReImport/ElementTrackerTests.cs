using System;
using System.Collections.Generic;
using System.Linq;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using LutheRun.ReImport;

namespace LutheRunTests.ReImport
{
    /// <summary>
    /// Phase B (element-tracking-v2.plan.md §D3) — <see cref="ElementTracker.Reanchor"/>: the full
    /// table-driven scenario suite. Each test asserts regions, statuses and user-owned runs:
    /// unchanged file; edit inside an element; insertion between elements (user-owned); whole-element
    /// deletion; pure move (relocated); edited move (partial survival / no surviving lines); heavy
    /// rewrite → absent; duplicate identical elements; boundary-insertion attribution rule; baseline
    /// user text after a prior merge (self-perpetuation); zero-line (empty-body) units; auxfile
    /// present/edited/deleted; degraded mapping (§D8).
    /// </summary>
    [TestClass]
    public class ElementTrackerTests
    {
        // --- helpers ---------------------------------------------------------------------

        /// <summary>A main-file unit of the given base range, with its exact slice hash (the snapshot builder's convention).</summary>
        static TrackedUnit Unit(string id, string kind, int startLine, int endLine, string baseText)
        {
            var u = new TrackedUnit
            {
                Id = id,
                Kind = kind,
                File = "", // the main key — matches the Anchor helper's maps
                StartLine = startLine,
                EndLine = endLine,
            };
            u.LineCount = endLine >= startLine ? endLine - startLine + 1 : 0;
            u.Sha256 = OptionsHasher.Sha256Hex(u.LineCount == 0 ? "" : LineGeometry.Slice(baseText, startLine, endLine));
            return u;
        }

        /// <summary>A whole-file aux unit (the snapshot builder's convention: always lines 1..lineCount).</summary>
        static TrackedUnit AuxUnit(string name, string baseAux)
        {
            int lineCount = LineGeometry.CountLines(baseAux);
            return new TrackedUnit
            {
                Id = "aux:" + name,
                Kind = TrackedUnit.KindAuxFile,
                File = name,
                StartLine = 1,
                EndLine = lineCount,
                LineCount = lineCount,
                Sha256 = OptionsHasher.Sha256Hex(baseAux),
            };
        }

        /// <summary>Reanchors over the main key "" with the given base/current texts.</summary>
        static ReanchorResult Anchor(List<TrackedUnit> units, string baseText, string currentText)
        {
            var baseFiles = new Dictionary<string, string>(StringComparer.Ordinal);
            baseFiles.Add("", baseText ?? "");
            var currentFiles = new Dictionary<string, string>(StringComparer.Ordinal);
            currentFiles.Add("", currentText ?? "");
            return ElementTracker.Reanchor("", units, baseFiles, currentFiles);
        }

        static UnitResolution ById(ReanchorResult r, string id)
        {
            foreach (UnitResolution res in r.Units)
            {
                if (res.Id == id)
                {
                    return res;
                }
            }

            throw new InvalidOperationException("no resolution for " + id);
        }

        static void AssertRegion(UnitResolution res, int startLine, int endLine, string body)
        {
            AssertRegion(res, startLine, endLine, body, null);
        }

        static void AssertRegion(UnitResolution res, int startLine, int endLine, string body, string message)
        {
            string m = message ?? "";
            Assert.AreEqual(startLine, res.StartLine, res.Id + " start line" + (m.Length > 0 ? " — " + m : ""));
            Assert.AreEqual(endLine, res.EndLine, res.Id + " end line" + (m.Length > 0 ? " — " + m : ""));
            Assert.AreEqual(body, res.Body, res.Id + " verbatim body slice" + (m.Length > 0 ? " — " + m : ""));
        }

        // --- unchanged / edited ----------------------------------------------------------

        [TestMethod]
        public void UnchangedFile_AllExact_NoOwnedRuns()
        {
            string text = "h1\nh2\nA1\nA2\nB1\nf1";
            var units = new List<TrackedUnit>
            {
                Unit("sys:h", TrackedUnit.KindRegion, 1, 2, text),
                Unit("el-a", TrackedUnit.KindElement, 3, 4, text),
                Unit("el-b", TrackedUnit.KindElement, 5, 5, text),
                Unit("sys:f", TrackedUnit.KindRegion, 6, 6, text),
            };

            ReanchorResult r = Anchor(units, text, text);

            Assert.HasCount(4, r.Units, "one resolution per input unit");
            CollectionAssert.AreEqual(new[] { "sys:h", "el-a", "el-b", "sys:f" }, r.Units.Select(u => u.Id).ToArray(), "input order preserved");

            AssertRegion(ById(r, "sys:h"), 1, 2, "h1\nh2\n");
            Assert.AreEqual(UnitStatus.Exact, ById(r, "sys:h").Status);
            AssertRegion(ById(r, "el-a"), 3, 4, "A1\nA2\n");
            Assert.AreEqual(UnitStatus.Exact, ById(r, "el-a").Status);
            AssertRegion(ById(r, "el-b"), 5, 5, "B1\n");
            Assert.AreEqual(UnitStatus.Exact, ById(r, "el-b").Status);
            AssertRegion(ById(r, "sys:f"), 6, 6, "f1");

            Assert.HasCount(0, r.UserOwnedRuns, "every line is covered by a tracked region");
        }

        [TestMethod]
        public void EditInsideElement_EditedStatus_SameRegion()
        {
            string baseText = "h1\nA1\nA2\nB1\nf1";
            var units = new List<TrackedUnit>
            {
                Unit("sys:h", TrackedUnit.KindRegion, 1, 1, baseText),
                Unit("el-a", TrackedUnit.KindElement, 2, 3, baseText),
                Unit("el-b", TrackedUnit.KindElement, 4, 4, baseText),
                Unit("sys:f", TrackedUnit.KindRegion, 5, 5, baseText),
            };

            ReanchorResult r = Anchor(units, baseText, "h1\nA1\nA2 edited\nB1\nf1");

            AssertRegion(ById(r, "el-a"), 2, 3, "A1\nA2 edited\n", "the changed line stays inside the unit's region");
            Assert.AreEqual(UnitStatus.Edited, ById(r, "el-a").Status);
            Assert.IsFalse(ById(r, "el-a").TrackingDegraded);

            AssertRegion(ById(r, "sys:h"), 1, 1, "h1\n");
            Assert.AreEqual(UnitStatus.Exact, ById(r, "sys:h").Status);
            AssertRegion(ById(r, "el-b"), 4, 4, "B1\n");
            Assert.AreEqual(UnitStatus.Exact, ById(r, "el-b").Status);

            Assert.HasCount(0, r.UserOwnedRuns);
        }

        // --- user-owned runs ---------------------------------------------------------------

        [TestMethod]
        public void InsertionBetweenElements_UserOwnedRun_BoundaryRule()
        {
            string baseText = "A1\nB1";
            var units = new List<TrackedUnit>
            {
                Unit("el-a", TrackedUnit.KindElement, 1, 1, baseText),
                Unit("el-b", TrackedUnit.KindElement, 2, 2, baseText),
            };

            // The note sits between el-a's last mapped line and el-b's first — it belongs to no unit.
            ReanchorResult r = Anchor(units, baseText, "A1\nnote one\nnote two\nB1");

            AssertRegion(ById(r, "el-a"), 1, 1, "A1\n");
            Assert.AreEqual(UnitStatus.Exact, ById(r, "el-a").Status);
            AssertRegion(ById(r, "el-b"), 4, 4, "B1");
            Assert.AreEqual(UnitStatus.Exact, ById(r, "el-b").Status);

            Assert.HasCount(1, r.UserOwnedRuns, "the boundary insertion is user-owned (§D3 step 2)");
            UserOwnedRun run = r.UserOwnedRuns[0];
            Assert.AreEqual(2, run.StartLine);
            Assert.AreEqual(3, run.EndLine);
            Assert.AreEqual("note one\nnote two\n", run.Text);
        }

        [TestMethod]
        public void InsertionInsideElement_AbsorbedIntoRegion_NotOwned()
        {
            string baseText = "A1\nA2\nB1";
            var units = new List<TrackedUnit>
            {
                Unit("el-a", TrackedUnit.KindElement, 1, 2, baseText),
                Unit("el-b", TrackedUnit.KindElement, 3, 3, baseText),
            };

            // The note sits between two of el-a's own mapped lines — min..max absorbs it.
            ReanchorResult r = Anchor(units, baseText, "A1\nNOTE\nA2\nB1");

            AssertRegion(ById(r, "el-a"), 1, 3, "A1\nNOTE\nA2\n", "the internal insertion falls inside the unit's region");
            Assert.AreEqual(UnitStatus.Edited, ById(r, "el-a").Status);
            AssertRegion(ById(r, "el-b"), 4, 4, "B1");

            Assert.HasCount(0, r.UserOwnedRuns, "an internal insertion is part of the element, not user-owned");
        }

        [TestMethod]
        public void BaselineUserTextAfterPriorMerge_SelfPerpetuation()
        {
            // The BASE text already carries user-owned lines between units (the post-merge state):
            // on the next run they align exactly and are recognized as baseline user text.
            string baseText = "A1\nU1\nU2\nB1";
            var units = new List<TrackedUnit>
            {
                Unit("el-a", TrackedUnit.KindElement, 1, 1, baseText),
                Unit("el-b", TrackedUnit.KindElement, 4, 4, baseText),
            };

            ReanchorResult r = Anchor(units, baseText, baseText);

            AssertRegion(ById(r, "el-a"), 1, 1, "A1\n");
            Assert.AreEqual(UnitStatus.Exact, ById(r, "el-a").Status);
            AssertRegion(ById(r, "el-b"), 4, 4, "B1");

            Assert.HasCount(1, r.UserOwnedRuns, "the baseline user text is the complement of tracked ranges");
            UserOwnedRun run = r.UserOwnedRuns[0];
            Assert.AreEqual(2, run.StartLine);
            Assert.AreEqual(3, run.EndLine);
            Assert.AreEqual("U1\nU2\n", run.Text);
        }

        // --- deletion / relocation ---------------------------------------------------------

        [TestMethod]
        public void WholeElementDeletion_Absent_NoRelocation()
        {
            string baseText = "A1\nA2\nB1\nB2";
            var units = new List<TrackedUnit>
            {
                Unit("el-a", TrackedUnit.KindElement, 1, 2, baseText),
                Unit("el-b", TrackedUnit.KindElement, 3, 4, baseText),
            };

            ReanchorResult r = Anchor(units, baseText, "B1\nB2");

            Assert.AreEqual(UnitStatus.Absent, ById(r, "el-a").Status);
            AssertRegion(ById(r, "el-a"), 0, 0, "", "absent → 0/0 region, empty body");

            AssertRegion(ById(r, "el-b"), 1, 2, "B1\nB2", "the survivor shifts up to its new position");
            Assert.AreEqual(UnitStatus.Exact, ById(r, "el-b").Status);

            Assert.HasCount(0, r.UserOwnedRuns);
        }

        [TestMethod]
        public void PureMove_Relocated_OthersExact()
        {
            string baseText = "A1\nA2\nB1\nB2\nC1\nC2";
            var units = new List<TrackedUnit>
            {
                Unit("el-a", TrackedUnit.KindElement, 1, 2, baseText),
                Unit("el-b", TrackedUnit.KindElement, 3, 4, baseText),
                Unit("el-c", TrackedUnit.KindElement, 5, 6, baseText),
            };

            // el-a cut and pasted after el-c (D1 is new user text at the bottom) — no line of it
            // maps at its expected position. The moved block keeps a trailing terminator in both
            // files, so the relocation window matches the BASE body exactly.
            ReanchorResult r = Anchor(units, baseText, "B1\nB2\nC1\nC2\nA1\nA2\nD1");

            AssertRegion(ById(r, "el-a"), 5, 6, "A1\nA2\n", "the relocation fallback finds the moved block");
            Assert.AreEqual(UnitStatus.Relocated, ById(r, "el-a").Status);
            Assert.IsFalse(ById(r, "el-a").TrackingDegraded);

            AssertRegion(ById(r, "el-b"), 1, 2, "B1\nB2\n");
            Assert.AreEqual(UnitStatus.Exact, ById(r, "el-b").Status);
            // el-c was the last element of BASE (no trailing terminator in its slice) but sits mid-file
            // now — the gained terminator makes the slice hash differ → edited.
            AssertRegion(ById(r, "el-c"), 3, 4, "C1\nC2\n");
            Assert.AreEqual(UnitStatus.Edited, ById(r, "el-c").Status);

            // The relocated region covers lines 5..6; the new D1 line is user-owned.
            Assert.HasCount(1, r.UserOwnedRuns);
            UserOwnedRun run = r.UserOwnedRuns[0];
            Assert.AreEqual(7, run.StartLine);
            Assert.AreEqual(7, run.EndLine);
            Assert.AreEqual("D1", run.Text);
        }

        [TestMethod]
        public void EditedMove_PartialSurvival_EditedAtNewPosition_NeighborRelocated()
        {
            // T is a trailing baseline line so el-b's BASE slice keeps its terminator (the relocation
            // window must match the BASE body exactly).
            string baseText = "A1\nA2\nA3\nB1\nB2\nT";
            var units = new List<TrackedUnit>
            {
                Unit("el-a", TrackedUnit.KindElement, 1, 3, baseText),
                Unit("el-b", TrackedUnit.KindElement, 4, 5, baseText),
            };

            // el-a moved after el-b with its middle line edited; el-b moved to the top.
            ReanchorResult r = Anchor(units, baseText, "B1\nB2\nA1\nA2x\nA3");

            // el-a's surviving lines (A1@3, A3@5) map — min..max spans the edited middle line too.
            AssertRegion(ById(r, "el-a"), 3, 5, "A1\nA2x\nA3", "partial survival → edited region over what survived");
            Assert.AreEqual(UnitStatus.Edited, ById(r, "el-a").Status);

            // el-b maps zero lines (the LCS tie-break keeps el-a's survivors) → relocated to the top.
            AssertRegion(ById(r, "el-b"), 1, 2, "B1\nB2\n");
            Assert.AreEqual(UnitStatus.Relocated, ById(r, "el-b").Status);

            Assert.HasCount(0, r.UserOwnedRuns, "both regions cover the whole file");
        }

        [TestMethod]
        public void EditedMove_NoSurvivingLines_Absent()
        {
            string baseText = "A1\nA2\nB1\nB2";
            var units = new List<TrackedUnit>
            {
                Unit("el-a", TrackedUnit.KindElement, 1, 2, baseText),
                Unit("el-b", TrackedUnit.KindElement, 3, 4, baseText),
            };

            // Every line of el-a changed — no anchor survives (the last line "A2" is now "A2 edited").
            ReanchorResult r = Anchor(units, baseText, "B1\nB2\nA1x\nA2 edited");

            Assert.AreEqual(UnitStatus.Absent, ById(r, "el-a").Status, "relocation fails without surviving anchors → absent (T1 worst case)");
            AssertRegion(ById(r, "el-a"), 0, 0, "");

            // el-b was at the end of BASE (no trailing terminator in its slice) but sits mid-file now —
            // the gained terminator makes the slice hash differ → edited.
            AssertRegion(ById(r, "el-b"), 1, 2, "B1\nB2\n");
            Assert.AreEqual(UnitStatus.Edited, ById(r, "el-b").Status);

            // The unrecognizable block is user-owned — the defaults keep it (§D8).
            Assert.HasCount(1, r.UserOwnedRuns);
            UserOwnedRun run = r.UserOwnedRuns[0];
            Assert.AreEqual(3, run.StartLine);
            Assert.AreEqual(4, run.EndLine);
            Assert.AreEqual("A1x\nA2 edited", run.Text);
        }

        [TestMethod]
        public void WholeFileReplaced_SingleMixedBlock_EditedOverWholeRun()
        {
            // No line survives anywhere: one change block with both deletions and insertions, so every
            // base line is Changed over the shared replacement run (the whole new file) — NOT deleted.
            string baseText = "A1\nA2\nA3";
            var units = new List<TrackedUnit>
            {
                Unit("el-a", TrackedUnit.KindElement, 1, 3, baseText),
            };

            ReanchorResult r = Anchor(units, baseText, "Z9\nZ8\nZ7");

            AssertRegion(ById(r, "el-a"), 1, 3, "Z9\nZ8\nZ7", "the shared replacement run spans the whole file");
            Assert.AreEqual(UnitStatus.Edited, ById(r, "el-a").Status);

            // The unit covers every line — nothing is user-owned.
            Assert.HasCount(0, r.UserOwnedRuns);
        }

        [TestMethod]
        public void DeletedBlock_NoSurvivingLines_Absent_InsertionUserOwned()
        {
            // el-a's line falls in a DELETION-ONLY change block (the new Z9 text is separated from the
            // deletion by the surviving K line) and no line of it survives anywhere → relocation fails
            // → absent. The inserted text is user-owned; the survivor regions keep their exact bodies.
            string baseText = "A1\nK\nB1";
            var units = new List<TrackedUnit>
            {
                Unit("el-a", TrackedUnit.KindElement, 1, 1, baseText),
                Unit("sys:k", TrackedUnit.KindRegion, 2, 2, baseText),
                Unit("sys:b", TrackedUnit.KindRegion, 3, 3, baseText),
            };

            ReanchorResult r = Anchor(units, baseText, "K\nZ9\nB1");

            Assert.AreEqual(UnitStatus.Absent, ById(r, "el-a").Status);
            AssertRegion(ById(r, "el-a"), 0, 0, "");

            AssertRegion(ById(r, "sys:k"), 1, 1, "K\n", "the survivor shifts up to its new position");
            Assert.AreEqual(UnitStatus.Exact, ById(r, "sys:k").Status);
            AssertRegion(ById(r, "sys:b"), 3, 3, "B1");
            Assert.AreEqual(UnitStatus.Exact, ById(r, "sys:b").Status);

            // §D8: the unrecognizable insertion is user-owned — the defaults keep it.
            Assert.HasCount(1, r.UserOwnedRuns);
            UserOwnedRun run = r.UserOwnedRuns[0];
            Assert.AreEqual(2, run.StartLine);
            Assert.AreEqual(2, run.EndLine);
            Assert.AreEqual("Z9\n", run.Text);
        }

        [TestMethod]
        public void DuplicateIdenticalElements_FirstDeleted_SecondKept_NoConfusion()
        {
            // el-a and el-d carry identical bodies (T3: identity is fingerprint-based, not text-based).
            // T/D1 are trailing lines so the A blocks keep their terminators in both files.
            string baseText = "A1\nA2\nB1\nB2\nC1\nC2\nA1\nA2\nT";
            var units = new List<TrackedUnit>
            {
                Unit("el-a", TrackedUnit.KindElement, 1, 2, baseText),
                Unit("el-b", TrackedUnit.KindElement, 3, 4, baseText),
                Unit("el-c", TrackedUnit.KindElement, 5, 6, baseText),
                Unit("el-d", TrackedUnit.KindElement, 7, 8, baseText),
            };

            // The user deleted the FIRST A block; the second stays in place (D1 is new user text).
            ReanchorResult r = Anchor(units, baseText, "B1\nB2\nC1\nC2\nA1\nA2\nD1");

            AssertRegion(ById(r, "el-a"), 5, 6, "A1\nA2\n", "the deleted duplicate relocates to the surviving copy");
            Assert.AreEqual(UnitStatus.Relocated, ById(r, "el-a").Status);

            AssertRegion(ById(r, "el-b"), 1, 2, "B1\nB2\n");
            AssertRegion(ById(r, "el-c"), 3, 4, "C1\nC2\n");
            AssertRegion(ById(r, "el-d"), 5, 6, "A1\nA2\n", "the in-place duplicate maps exactly");
            Assert.AreEqual(UnitStatus.Exact, ById(r, "el-d").Status);

            // The new D1 line is user-owned.
            Assert.HasCount(1, r.UserOwnedRuns);
            UserOwnedRun run = r.UserOwnedRuns[0];
            Assert.AreEqual(7, run.StartLine);
            Assert.AreEqual(7, run.EndLine);
            Assert.AreEqual("D1", run.Text);
        }

        // --- zero-line (empty-body) units ---------------------------------------------------

        [TestMethod]
        public void ZeroLineUnit_NoInsertionAtPosition_PresentExactInvertedRange()
        {
            string baseText = "A1\nB1";
            var units = new List<TrackedUnit>
            {
                Unit("el-a", TrackedUnit.KindElement, 1, 1, baseText),
                Unit("el-empty", TrackedUnit.KindElement, 2, 1, baseText), // inverted range — empty body between lines 1 and 2
                Unit("el-b", TrackedUnit.KindElement, 2, 2, baseText),
            };

            ReanchorResult r = Anchor(units, baseText, baseText);

            AssertRegion(ById(r, "el-empty"), 2, 1, "", "present-exact with the inverted current range");
            Assert.AreEqual(UnitStatus.Exact, ById(r, "el-empty").Status);

            AssertRegion(ById(r, "el-a"), 1, 1, "A1\n");
            AssertRegion(ById(r, "el-b"), 2, 2, "B1");
            Assert.HasCount(0, r.UserOwnedRuns);
        }

        [TestMethod]
        public void ZeroLineUnit_InsertionExactlyAtPosition_EditedOverRun()
        {
            string baseText = "A1\nB1";
            var units = new List<TrackedUnit>
            {
                Unit("el-a", TrackedUnit.KindElement, 1, 1, baseText),
                Unit("el-empty", TrackedUnit.KindElement, 2, 1, baseText),
                Unit("el-b", TrackedUnit.KindElement, 2, 2, baseText),
            };

            // The user replaced the empty element's slot with a line — the pure insertion run sits exactly there.
            ReanchorResult r = Anchor(units, baseText, "A1\nX\nB1");

            AssertRegion(ById(r, "el-empty"), 2, 2, "X\n", "the insertion at its position is the unit's new body");
            Assert.AreEqual(UnitStatus.Edited, ById(r, "el-empty").Status);

            AssertRegion(ById(r, "el-a"), 1, 1, "A1\n");
            AssertRegion(ById(r, "el-b"), 3, 3, "B1");
            Assert.HasCount(0, r.UserOwnedRuns, "the run is absorbed by the empty unit — not user-owned");
        }

        // --- auxfile units (§D3 step 4) ------------------------------------------------------

        [TestMethod]
        public void AuxFile_PresentExact()
        {
            string baseAux = "panel A v1\npanel B v1";
            var units = new List<TrackedUnit> { AuxUnit("Panels.xenon", baseAux) };

            var currentFiles = new Dictionary<string, string>(StringComparer.Ordinal);
            currentFiles.Add("", "");
            currentFiles.Add("Panels.xenon", baseAux);
            ReanchorResult r = ElementTracker.Reanchor("", units, new Dictionary<string, string>(StringComparer.Ordinal), currentFiles);

            AssertRegion(ById(r, "aux:Panels.xenon"), 1, 2, baseAux);
            Assert.AreEqual(UnitStatus.Exact, ById(r, "aux:Panels.xenon").Status);
        }

        [TestMethod]
        public void AuxFile_Edited()
        {
            string baseAux = "panel A v1\npanel B v1";
            var units = new List<TrackedUnit> { AuxUnit("Panels.xenon", baseAux) };

            var currentFiles = new Dictionary<string, string>(StringComparer.Ordinal);
            currentFiles.Add("", "");
            currentFiles.Add("Panels.xenon", "panel A v2\npanel B v1");
            ReanchorResult r = ElementTracker.Reanchor("", units, new Dictionary<string, string>(StringComparer.Ordinal), currentFiles);

            AssertRegion(ById(r, "aux:Panels.xenon"), 1, 2, "panel A v2\npanel B v1");
            Assert.AreEqual(UnitStatus.Edited, ById(r, "aux:Panels.xenon").Status);
        }

        [TestMethod]
        public void AuxFile_Deleted_Absent()
        {
            string baseAux = "panel A v1";
            var units = new List<TrackedUnit> { AuxUnit("Panels.xenon", baseAux) };

            // The file is gone from the project's current state — no key at all.
            ReanchorResult r = ElementTracker.Reanchor(
                "",
                units,
                new Dictionary<string, string>(StringComparer.Ordinal),
                new Dictionary<string, string>(StringComparer.Ordinal));

            Assert.AreEqual(UnitStatus.Absent, ById(r, "aux:Panels.xenon").Status);
            AssertRegion(ById(r, "aux:Panels.xenon"), 0, 0, "");
        }

        // --- degradation & empty inputs (§D8) -------------------------------------------------

        [TestMethod]
        public void DegradedMapping_AllUnitsTrackingDegraded_NoOwnedRuns()
        {
            string baseText = string.Join("\n", Enumerable.Range(0, 3000).Select(i => "b" + i)); // 3000 lines
            string currentText = string.Join("\n", Enumerable.Range(0, 2000).Select(i => "c" + i)); // 2000 lines
            var units = new List<TrackedUnit>
            {
                Unit("el-a", TrackedUnit.KindElement, 1, 10, baseText),
                Unit("el-b", TrackedUnit.KindElement, 2000, 2010, baseText),
            };

            ReanchorResult r = Anchor(units, baseText, currentText); // 3000 × 2000 > MaxDpCells → degraded

            UnitResolution a = ById(r, "el-a");
            Assert.IsTrue(a.TrackingDegraded, "every main unit is flagged tracking-degraded (§D8)");
            Assert.AreEqual(UnitStatus.Edited, a.Status);
            // Proportional fates: base line 1 → current 1; base line 10 → floor(9·1999/2999)+1 = 6.
            AssertRegion(a, 1, 6, string.Join("\n", Enumerable.Range(0, 6).Select(i => "c" + i)) + "\n");

            UnitResolution b = ById(r, "el-b");
            Assert.IsTrue(b.TrackingDegraded);
            // Base line 2000 → floor(1999·1999/2999)+1 = 1333; base line 2010 → floor(2009·1999/2999)+1 = 1340.
            Assert.AreEqual(1333, b.StartLine);
            Assert.AreEqual(1340, b.EndLine);

            Assert.HasCount(0, r.UserOwnedRuns, "user-owned detection is suppressed under degradation (§D8)");
        }

        [TestMethod]
        public void NoUnits_WholeCurrentFileIsOneUserOwnedRun()
        {
            ReanchorResult r = Anchor(new List<TrackedUnit>(), "A1\nB1", "X\nY");

            Assert.HasCount(0, r.Units);
            Assert.HasCount(1, r.UserOwnedRuns, "nothing is tracked → the whole file is user-owned (v1 unmarked-text parity)");
            UserOwnedRun run = r.UserOwnedRuns[0];
            Assert.AreEqual(1, run.StartLine);
            Assert.AreEqual(2, run.EndLine);
            Assert.AreEqual("X\nY", run.Text);
        }

        [TestMethod]
        public void EmptyCurrentFile_AllUnitsAbsent_NoOwnedRuns()
        {
            string baseText = "A1\nB1";
            var units = new List<TrackedUnit>
            {
                Unit("el-a", TrackedUnit.KindElement, 1, 1, baseText),
                Unit("el-b", TrackedUnit.KindElement, 2, 2, baseText),
            };

            ReanchorResult r = Anchor(units, baseText, "");

            Assert.AreEqual(UnitStatus.Absent, ById(r, "el-a").Status);
            Assert.AreEqual(UnitStatus.Absent, ById(r, "el-b").Status);
            Assert.HasCount(0, r.UserOwnedRuns, "an empty file has no lines — hence no runs");
        }

        [TestMethod]
        public void NullInputs_DegradeSafely()
        {
            ReanchorResult r = ElementTracker.Reanchor(null, null, null, null);

            Assert.HasCount(0, r.Units);
            Assert.HasCount(0, r.UserOwnedRuns);
        }
    }
}
