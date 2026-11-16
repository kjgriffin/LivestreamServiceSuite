using LutheRun.Parsers;

using System;
using System.Collections.Generic;

namespace LutheRun.ReImport
{
    /// <summary>
    /// Immutable capture of <see cref="LSBImportOptions"/> for one pipeline run (plan §D4.2, R10).
    /// The shared mutable <c>LSBImportOptions</c> on the UI is read exactly once, at run start, via
    /// <see cref="Capture"/>; the running pipeline never touches the shared object again, so a
    /// mid-run mutation of the UI's copy cannot change what was captured (R10). Treat the instance
    /// as read-only after capture.
    ///
    /// Shape (plan :381): <c>settings</c>/<c>filter</c>/<c>plannedCameras</c> are the
    /// <c>[BoolSetting]</c> bools (name-keyed) of <see cref="LSBImportOptions"/>,
    /// <c>LSBElementFilter</c> and <c>FlightPlanCameras</c> respectively, plus the two theme-lib
    /// names and <c>Macros</c> as <c>count + sha256</c>. <see cref="Sha256"/> is the canonical-form
    /// fingerprint (plan §D3) computed by <see cref="OptionsHasher.Hash"/>.
    ///
    /// (W2.2 — capture + hash implemented; see <see cref="OptionsHasher"/> for the rules.)
    /// </summary>
    public class OptionsSnapshot
    {
        /// <summary><c>[BoolSetting]</c> bools of <see cref="LSBImportOptions"/>, keyed by property name.</summary>
        public Dictionary<string, bool> Settings { get; set; } = new Dictionary<string, bool>();

        /// <summary><see cref="LSBImportOptions.ServiceThemeLib"/>.</summary>
        public string ServiceThemeLib { get; set; } = "";

        /// <summary><see cref="LSBImportOptions.ServiceThemeLib_Anthems"/>.</summary>
        public string ServiceThemeLibAnthems { get; set; } = "";

        /// <summary><c>[BoolSetting]</c> bools of <c>LSBElementFilter</c>, keyed by property name.</summary>
        public Dictionary<string, bool> Filter { get; set; } = new Dictionary<string, bool>();

        /// <summary><c>[BoolSetting]</c> bools of <c>FlightPlanCameras</c>, keyed by property name.</summary>
        public Dictionary<string, bool> PlannedCameras { get; set; } = new Dictionary<string, bool>();

        /// <summary><see cref="LSBImportOptions.Macros"/> entry count (contributes to the hash).</summary>
        public int MacroCount { get; set; }

        /// <summary>SHA-256 of the canonical macro map (contributes to the hash; decision D6).</summary>
        public string MacrosSha256 { get; set; } = "";

        /// <summary>SHA-256 of the canonical form of this snapshot (plan §D3).</summary>
        public string Sha256 { get; set; } = "";

        /// <summary>
        /// Capture <paramref name="options"/> into an immutable snapshot and compute its
        /// <see cref="Sha256"/>. All values are copied by value (the dictionaries are new
        /// instances), so later mutation of the shared options cannot alter this snapshot (R10).
        /// </summary>
        public static OptionsSnapshot Capture(LSBImportOptions options)
        {
            if (options == null)
            {
                throw new ArgumentNullException(nameof(options));
            }

            var snapshot = new OptionsSnapshot
            {
                Settings = OptionsHasher.CaptureBoolSettings(typeof(LSBImportOptions), options),
                ServiceThemeLib = options.ServiceThemeLib ?? "",
                ServiceThemeLibAnthems = options.ServiceThemeLib_Anthems ?? "",
                Filter = options.Filter == null
                    ? new Dictionary<string, bool>()
                    : OptionsHasher.CaptureBoolSettings(typeof(LSBElementFilter), options.Filter),
                PlannedCameras = options.PlannedCameras == null
                    ? new Dictionary<string, bool>()
                    : OptionsHasher.CaptureBoolSettings(typeof(FlightPlanCameras), options.PlannedCameras),
                MacroCount = options.Macros == null ? 0 : options.Macros.Count,
                MacrosSha256 = OptionsHasher.MacrosFingerprint(options.Macros),
            };

            snapshot.Sha256 = OptionsHasher.Hash(snapshot);
            return snapshot;
        }
    }

    /// <summary>
    /// A single changed setting between two options snapshots (plan §D4.2: "the diff screen shows
    /// the options delta vs. the snapshot").
    /// </summary>
    public class OptionChange
    {
        /// <summary>Setting name (property name, or a composite key such as "Filter.Hymn"/"Macros").</summary>
        public string Name { get; set; } = "";

        /// <summary>Value in the previous (snapshot) options; <c>null</c> when absent there.</summary>
        public object Previous { get; set; }

        /// <summary>Value in the current (this run) options; <c>null</c> when absent there.</summary>
        public object Current { get; set; }

        /// <summary>
        /// True when this setting adds or removes elements — the options review panel must pre-warn
        /// with the setting names before the pipeline launches (plan §10.3). Set for <c>Filter.*</c>
        /// changes; see <see cref="OptionsHasher.Diff"/>.
        /// </summary>
        public bool AffectsElementCount { get; set; }
    }

    /// <summary>The per-setting delta between two options snapshots (plan :381).</summary>
    public class OptionsDelta
    {
        public List<OptionChange> Changes { get; set; } = new List<OptionChange>();

        public int ChangedCount => Changes.Count;

        public bool HasChanges => Changes.Count > 0;
    }
}
