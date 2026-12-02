using System;
using System.Collections.Generic;

namespace LutheRun.ReImport
{
    /// <summary>The re-anchor status of one tracked unit (element-tracking-v2.plan.md §D3).</summary>
    public enum UnitStatus
    {
        /// <summary>The current slice's hash equals the stored sha256 — byte-identical to BASE.</summary>
        Exact,

        /// <summary>The unit is present at/near its expected position but its content differs from BASE.</summary>
        Edited,

        /// <summary>
        /// The unit was not found at its expected position; the relocation fallback located it
        /// elsewhere (flagged — §D4/§D8: never auto-adopted on the guess alone).
        /// </summary>
        Relocated,

        /// <summary>The unit has no counterpart in CURRENT (0/0 region, empty body) — deleted-chunk rules apply (§D4).</summary>
        Absent,
    }

    /// <summary>
    /// The re-anchor resolution of one tracked unit against the live project files (the per-unit
    /// output of element-tracking-v2.plan.md §D3): its current region + verbatim body slice, its
    /// status, and the tracking-degraded flag. Explicit fields — no reference back to the
    /// <see cref="TrackedUnit"/> it was resolved from.
    /// </summary>
    public class UnitResolution
    {
        /// <summary>The unit id (the input unit's <see cref="TrackedUnit.Id"/>).</summary>
        public string Id { get; set; } = "";

        /// <summary>The file the region is in (the input unit's <see cref="TrackedUnit.File"/>).</summary>
        public string File { get; set; } = "";

        public UnitStatus Status { get; set; }

        /// <summary>1-based inclusive current start line; 0 when absent.</summary>
        public int StartLine { get; set; }

        /// <summary>
        /// 1-based inclusive current end line; 0 when absent. An empty-body exact unit keeps its
        /// inverted range (EndLine = StartLine − 1).
        /// </summary>
        public int EndLine { get; set; }

        /// <summary>The verbatim slice of the current file covering [StartLine..EndLine]; "" when absent.</summary>
        public string Body { get; set; } = "";

        /// <summary>True when this unit's mapping ran in degraded (positional-alignment) mode (§D8).</summary>
        public bool TrackingDegraded { get; set; }
    }

    /// <summary>A user-owned run of the main file — current lines covered by no tracked unit's region, document order.</summary>
    public class UserOwnedRun
    {
        /// <summary>1-based inclusive start line in the current main file.</summary>
        public int StartLine { get; set; }

        /// <summary>1-based inclusive end line in the current main file.</summary>
        public int EndLine { get; set; }

        /// <summary>The verbatim slice of the current file covering [StartLine..EndLine].</summary>
        public string Text { get; set; } = "";
    }

    /// <summary>
    /// The output of <see cref="ElementTracker.Reanchor"/> (element-tracking-v2.plan.md §D3): one
    /// resolution per input unit (input order) plus the main file's user-owned runs. This is the
    /// OURS-side input to the differ (§D4) and the merge's keep-body source (§D5).
    /// </summary>
    public class ReanchorResult
    {
        /// <summary>One resolution per input unit, in input order.</summary>
        public List<UnitResolution> Units { get; set; } = new List<UnitResolution>();

        /// <summary>
        /// The main file's user-owned runs (lines covered by no tracked region), document order.
        /// Empty when the mapping degraded (§D8) or the current file is empty.
        /// </summary>
        public List<UserOwnedRun> UserOwnedRuns { get; set; } = new List<UserOwnedRun>();
    }

    /// <summary>
    /// The re-anchor engine (element-tracking-v2.plan.md §D3) — resolves every tracked unit of an
    /// import snapshot against the live project files:
    /// <list type="bullet">
    /// <item>Main-file element/region units by line correspondence (<see cref="LineMapping"/>): the
    /// current region is min..max over the mapped CURRENT lines of the unit's base fates (hole-free
    /// by contiguity + monotone mapping); status exact/edited by slice hash against the stored
    /// sha256; zero mapped lines → relocation fallback.</item>
    /// <item>User-owned runs: the complement of tracked regions over the main file — new user text
    /// (pure insertion runs absorbed into no unit) and baseline user text (lines whose aligned base
    /// line falls outside every tracked range), which is what makes tracking self-perpetuating.
    /// Suppressed entirely when the mapping degraded (§D8).</item>
    /// <item>Moved elements: a relocation fallback anchored on the BASE body's first/last non-blank
    /// lines — capped scan (first 50 hits), candidate windows where the last anchor occurs within ≤3×
    /// the base line count lines later, Dice bigram similarity ≥ 0.9 against the BASE body; best =
    /// highest similarity, then nearest to the expected BASE position, then earliest. Degenerate
    /// anchors (single-line / no non-blank bodies) fall back to a contiguous exact-body search.</item>
    /// <item>Auxfile units: no alignment — present iff the file exists in the current state;
    /// exact/edited by whole-file hash against the companion BASE text.</item>
    /// </list>
    /// Pure: no I/O, no UI. Never throws; null/empty inputs degrade to absent resolutions and (for an
    /// empty main file) no user-owned runs.
    /// </summary>
    public static class ElementTracker
    {
        /// <summary>The relocation scan's hit cap (§D3 step 3: "capped scan — e.g. first 50 hits").</summary>
        const int RelocationHitCap = 50;

        /// <summary>
        /// The relocation similarity threshold (Dice bigrams, §D3 step 3) — deliberately stricter than
        /// the aligner's 0.7 identity threshold, because relocation is a stronger claim.
        /// </summary>
        const double RelocationSimilarity = 0.9;

        /// <summary>
        /// Resolves every tracked unit against the live project files (element-tracking-v2.plan.md §D3).
        /// <paramref name="mainFile"/> is the main target's file key in the maps — the snapshot's
        /// <see cref="ImportSnapshot.TargetFile"/> (may be ""); aux names are non-empty, so there is no
        /// collision. The maps are keyed by file name: the main key → the main text, each aux name →
        /// that file's text; a missing key means "no such file" for aux presence and "" for main-text
        /// lookups. Never throws.
        /// </summary>
        public static ReanchorResult Reanchor(
            string mainFile,
            List<TrackedUnit> units,
            Dictionary<string, string> baseFiles,
            Dictionary<string, string> currentFiles)
        {
            var result = new ReanchorResult();

            Dictionary<string, string> baseMap = baseFiles ?? new Dictionary<string, string>(StringComparer.Ordinal);
            Dictionary<string, string> curMap = currentFiles ?? new Dictionary<string, string>(StringComparer.Ordinal);
            string mainKey = mainFile ?? "";

            if (units == null || units.Count == 0)
            {
                // No tracked units: nothing is covered — the whole main file is user-owned
                // (v1 unmarked-text parity).
                AddOwnedRuns(result, mainKey, curMap);
                return result;
            }

            var corrByFile = new Dictionary<string, LineCorrespondence>(StringComparer.Ordinal);
            foreach (TrackedUnit unit in units)
            {
                if (unit == null)
                {
                    continue; // defensive — a null entry resolves to nothing
                }

                if (unit.Kind == TrackedUnit.KindAuxFile)
                {
                    result.Units.Add(ResolveAuxUnit(unit, curMap));
                    continue;
                }

                string file = unit.File ?? "";
                LineCorrespondence corr;
                if (!corrByFile.TryGetValue(file, out corr))
                {
                    corr = LineMapping.Map(Lookup(baseMap, file), Lookup(curMap, file));
                    corrByFile[file] = corr;
                }

                result.Units.Add(ResolveMainUnit(unit, Lookup(baseMap, file), Lookup(curMap, file), corr));
            }

            // User-owned runs (§D3 step 2): the complement of tracked regions over the main file —
            // suppressed entirely when the main file's mapping degraded (§D8: no user-owned detection
            // under degradation).
            LineCorrespondence mainCorr;
            bool degraded = corrByFile.TryGetValue(mainKey, out mainCorr) && mainCorr.Degraded;
            if (!degraded)
            {
                AddOwnedRuns(result, mainKey, curMap);
            }

            return result;
        }

        /// <summary>
        /// One main-file unit (§D3 step 1): the current region is min..max over the mapped CURRENT
        /// lines of its base fates [s..e] — hole-free by contiguity + monotone mapping, so any pure
        /// insertion run strictly between two of the unit's own mapped lines falls inside the range.
        /// Status exact/edited by slice hash against the stored sha256; zero mapped lines → the
        /// relocation fallback (§D3 step 3). A zero-line (empty-body) unit at expected position s is a
        /// pure insertion run sitting exactly there (AfterBaseLine == s−1 && BeforeBaseLine == s) —
        /// edited over that run — or present-exact with its inverted current range.
        /// </summary>
        static UnitResolution ResolveMainUnit(TrackedUnit unit, string baseText, string currentText, LineCorrespondence corr)
        {
            var res = new UnitResolution
            {
                Id = unit.Id ?? "",
                File = unit.File ?? "",
                TrackingDegraded = corr.Degraded,
            };

            int s = unit.StartLine;
            int e = unit.EndLine;

            if (unit.LineCount <= 0 || s < 1)
            {
                InsertionRun at;
                if (FindInsertionAt(corr, s, out at))
                {
                    res.StartLine = at.StartLine;
                    res.EndLine = at.EndLine;
                    res.Body = LineGeometry.Slice(currentText, at.StartLine, at.EndLine);
                    res.Status = OptionsHasher.Sha256Hex(res.Body) == (unit.Sha256 ?? "") ? UnitStatus.Exact : UnitStatus.Edited;
                }
                else
                {
                    // Present-exact with the inverted current range — an empty body at its expected slot.
                    res.StartLine = s;
                    res.EndLine = s - 1;
                    res.Body = "";
                    res.Status = UnitStatus.Exact;
                }

                return res;
            }

            int min = 0, max = 0;
            for (int i = s - 1; i <= e - 1 && i < corr.Fates.Count; i++)
            {
                BaseLineFate fate = corr.Fates[i];
                if (fate.Fate == LineFate.Deleted || fate.CurrentStart <= 0)
                {
                    continue;
                }

                int a = fate.CurrentStart;
                int b = fate.CurrentEnd;
                if (min == 0 || a < min)
                {
                    min = a;
                }

                if (b > max)
                {
                    max = b;
                }
            }

            if (min == 0)
            {
                // Zero mapped lines → absent at its expected position → relocation fallback (§D3 step 3).
                return Relocate(unit, baseText, currentText, res);
            }

            res.StartLine = min;
            res.EndLine = max;
            res.Body = LineGeometry.Slice(currentText, min, max);
            res.Status = OptionsHasher.Sha256Hex(res.Body) == (unit.Sha256 ?? "") ? UnitStatus.Exact : UnitStatus.Edited;
            return res;
        }

        /// <summary>
        /// The relocation fallback (§D3 step 3): anchors F/L from the BASE body's first/last non-blank
        /// lines; scan CURRENT for F (capped at <see cref="RelocationHitCap"/> hits); a candidate window
        /// is an occurrence where L also occurs within ≤3× the base line count lines later and whose
        /// Dice bigram similarity to the BASE body is ≥ <see cref="RelocationSimilarity"/>. Best =
        /// highest similarity, then nearest to the expected BASE position (<see cref="TrackedUnit.StartLine"/>),
        /// then earliest. Degenerate anchors (single-line bodies / no non-blank lines) fall back to a
        /// contiguous exact-body search — line-by-line Ordinal equality over exactly LineCount lines.
        /// Found → status Relocated; not found → Absent. Empty/zero-line base body → absent immediately.
        /// </summary>
        static UnitResolution Relocate(TrackedUnit unit, string baseText, string currentText, UnitResolution res)
        {
            string baseBody = LineGeometry.Slice(baseText, unit.StartLine, unit.EndLine);
            if (baseBody.Length == 0)
            {
                return Absent(res); // empty/zero-line base body → absent immediately (§D3 step 3)
            }

            List<LineSpan> curLines = LineGeometry.SplitLines(currentText ?? "");
            int M = curLines.Count;
            if (M == 0)
            {
                return Absent(res);
            }

            List<LineSpan> baseBodyLines = LineGeometry.SplitLines(baseBody);
            string F = null, L = null;
            for (int i = 0; i < baseBodyLines.Count; i++)
            {
                if (baseBodyLines[i].Text.Trim().Length > 0)
                {
                    if (F == null)
                    {
                        F = baseBodyLines[i].Text;
                    }

                    L = baseBodyLines[i].Text;
                }
            }

            int lineCount = unit.LineCount;
            double bestSim = 0.0;
            int bestDist = 0, bestP = 0, bestQ = 0;

            if (lineCount == 1 || F == null)
            {
                // Degenerate anchors: contiguous exact-body search — line-by-line Ordinal equality over
                // exactly LineCount lines (§D3 step 3). Nearest to the expected BASE position wins, then
                // earliest; capped scan like the anchor path.
                int hits = 0;
                for (int p = 1; p <= M && hits < RelocationHitCap; p++)
                {
                    if (!MatchesBodyAt(curLines, p, baseBodyLines))
                    {
                        continue;
                    }

                    hits++;
                    int dist = Math.Abs(p - unit.StartLine);
                    if (bestP == 0 || dist < bestDist || (dist == bestDist && p < bestP))
                    {
                        bestDist = dist;
                        bestP = p;
                        bestQ = p + lineCount - 1;
                    }
                }
            }
            else
            {
                // Anchor scan: occurrences of F (capped), candidate windows where L occurs within ≤3× the
                // base line count lines later, similarity ≥ threshold against the BASE body (§D3 step 3).
                var hits = new List<int>();
                for (int p = 1; p <= M && hits.Count < RelocationHitCap; p++)
                {
                    if (string.Equals(curLines[p - 1].Text, F, StringComparison.Ordinal))
                    {
                        hits.Add(p);
                    }
                }

                int maxSpan = 3 * lineCount;
                foreach (int p in hits)
                {
                    for (int q = p; q <= Math.Min(M, p + maxSpan); q++)
                    {
                        if (!string.Equals(curLines[q - 1].Text, L, StringComparison.Ordinal))
                        {
                            continue;
                        }

                        double sim = ChunkAligner.TextSimilarity(LineGeometry.Slice(currentText, p, q), baseBody);
                        if (sim < RelocationSimilarity)
                        {
                            continue;
                        }

                        int dist = Math.Abs(p - unit.StartLine);
                        bool better = bestP == 0
                            || sim > bestSim
                            || (sim == bestSim && (dist < bestDist || (dist == bestDist && p < bestP)));
                        if (!better)
                        {
                            continue;
                        }

                        bestSim = sim;
                        bestDist = dist;
                        bestP = p;
                        bestQ = q;
                    }
                }
            }

            if (bestP == 0)
            {
                return Absent(res); // not found → absent (§D3 step 3)
            }

            res.StartLine = bestP;
            res.EndLine = bestQ;
            res.Body = LineGeometry.Slice(currentText, bestP, bestQ);
            res.Status = UnitStatus.Relocated; // flagged — §D4/§D8 (never auto-adopted on the guess alone)
            return res;
        }

        /// <summary>True when CURRENT lines [p..p+baseBodyLines.Count−1] equal the BASE body line-by-line (Ordinal).</summary>
        static bool MatchesBodyAt(List<LineSpan> curLines, int p, List<LineSpan> baseBodyLines)
        {
            if (p + baseBodyLines.Count - 1 > curLines.Count)
            {
                return false;
            }

            for (int i = 0; i < baseBodyLines.Count; i++)
            {
                if (!string.Equals(curLines[p - 1 + i].Text, baseBodyLines[i].Text, StringComparison.Ordinal))
                {
                    return false;
                }
            }

            return true;
        }

        /// <summary>
        /// One auxfile unit (§D3 step 4): no alignment — present iff the file exists in the current
        /// state (a missing key is absent, a null value is present-but-empty); exact/edited by whole-file
        /// hash against the stored sha256; region 1..lineCount (inverted when empty).
        /// </summary>
        static UnitResolution ResolveAuxUnit(TrackedUnit unit, Dictionary<string, string> current)
        {
            var res = new UnitResolution
            {
                Id = unit.Id ?? "",
                File = unit.File ?? "",
            };

            string name = unit.File ?? "";
            if (!current.ContainsKey(name))
            {
                return Absent(res);
            }

            string text = current[name] ?? "";
            res.StartLine = 1;
            res.EndLine = LineGeometry.CountLines(text);
            res.Body = text;
            res.Status = OptionsHasher.Sha256Hex(text) == (unit.Sha256 ?? "") ? UnitStatus.Exact : UnitStatus.Edited;
            return res;
        }

        /// <summary>
        /// The user-owned runs of the main file (§D3 step 2): contiguous current lines covered by no
        /// tracked unit's region — new user text (insertion runs absorbed into no unit) and baseline
        /// user text (lines whose aligned base line falls outside every tracked range). Equivalent to
        /// §D3's two owned sources plus the boundary rule: a run between one unit's last mapped line
        /// and the next unit's first mapped line is covered by neither. Empty file → no runs.
        /// </summary>
        static void AddOwnedRuns(ReanchorResult result, string mainKey, Dictionary<string, string> current)
        {
            string text = Lookup(current, mainKey);
            if (string.IsNullOrEmpty(text))
            {
                return; // empty file → no runs
            }

            int total = LineGeometry.CountLines(text);
            bool[] covered = new bool[total + 1]; // index = 1-based line number
            foreach (UnitResolution res in result.Units)
            {
                if (res == null || res.Status == UnitStatus.Absent || res.File != mainKey)
                {
                    continue;
                }

                int s = Math.Max(1, res.StartLine);
                int e = Math.Min(total, res.EndLine);
                for (int l = s; l <= e; l++)
                {
                    covered[l] = true;
                }
            }

            int runStart = 0;
            for (int l = 1; l <= total; l++)
            {
                if (!covered[l])
                {
                    if (runStart == 0)
                    {
                        runStart = l;
                    }

                    continue;
                }

                if (runStart > 0)
                {
                    result.UserOwnedRuns.Add(MakeRun(text, runStart, l - 1));
                    runStart = 0;
                }
            }

            if (runStart > 0)
            {
                result.UserOwnedRuns.Add(MakeRun(text, runStart, total));
            }
        }

        static UserOwnedRun MakeRun(string text, int s, int e)
        {
            return new UserOwnedRun
            {
                StartLine = s,
                EndLine = e,
                Text = LineGeometry.Slice(text, s, e),
            };
        }

        /// <summary>The side's text for one file name — "" when the key is missing or null (never throws).</summary>
        static string Lookup(Dictionary<string, string> files, string name)
        {
            return files.TryGetValue(name ?? "", out string v) ? v ?? "" : "";
        }

        /// <summary>Marks a resolution absent: 0/0 region, empty body (§D3 output shape).</summary>
        static UnitResolution Absent(UnitResolution res)
        {
            res.Status = UnitStatus.Absent;
            res.StartLine = 0;
            res.EndLine = 0;
            res.Body = "";
            return res;
        }

        /// <summary>The pure insertion run sitting exactly at expected position s (AfterBaseLine == s−1 && BeforeBaseLine == s), if any.</summary>
        static bool FindInsertionAt(LineCorrespondence corr, int s, out InsertionRun run)
        {
            foreach (InsertionRun r in corr.InsertionRuns)
            {
                if (r.AfterBaseLine == s - 1 && r.BeforeBaseLine == s)
                {
                    run = r;
                    return true;
                }
            }

            run = default(InsertionRun);
            return false;
        }
    }
}
