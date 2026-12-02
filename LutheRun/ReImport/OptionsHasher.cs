using LutheRun.Parsers;

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;

namespace LutheRun.ReImport
{
    /// <summary>
    /// Deterministic options fingerprint + delta for the re-import pipeline
    /// (feature-implementation-plan.md §D3, §6.3, work item W2.2).
    ///
    /// <see cref="OptionsSnapshot"/> is the immutable capture; this class is the logic:
    /// <see cref="Hash"/> (canonical form → SHA-256), <see cref="CaptureBoolSettings"/>
    /// (reflect <c>[BoolSetting]</c> bools, name-ordered), <see cref="MacrosFingerprint"/>
    /// (canonical macro map → SHA-256) and <see cref="Diff"/> (per-setting delta for the UI).
    ///
    /// Canonical form (plan :381) is a hand-built, insertion-ordered JSON object so the hash is
    /// stable across runs and platforms without relying on any serializer's key ordering:
    ///
    ///   {"settings":{...name-ordered...},"serviceThemeLib":"...","serviceThemeLibAnthems":"...",
    ///    "filter":{...name-ordered...},"plannedCameras":{...name-ordered...},
    ///    "macroCount":N,"macrosSha256":"..."}
    ///
    /// Hash inputs (plan :268/:381): the <c>[BoolSetting]</c> bools of <see cref="LSBImportOptions"/>
    /// (name-ordered) + <c>ServiceThemeLib</c> + <c>ServiceThemeLib_Anthems</c> + the <c>[BoolSetting]</c>
    /// bools of <c>LSBElementFilter</c> + the <c>[BoolSetting]</c> bools of <c>FlightPlanCameras</c>
    /// + <c>Macros</c> as <c>count + sha256</c> (values are emitted verbatim into the Xenon text,
    /// <c>XenonGenerator.cs:282</c>, so count alone is insufficient). The <c>Pilot*Map</c>
    /// dictionaries are NOT <c>[BoolSetting]</c> and are never reflected (operational, not
    /// generation-affecting — confirmed).
    /// </summary>
    public static class OptionsHasher
    {
        /// <summary>
        /// Reflect the <c>[BoolSetting]</c> bool properties of <paramref name="type"/> off
        /// <paramref name="instance"/>, returned keyed by property name (ordinal). Non-bool,
        /// non-readable, or unattributed properties are skipped.
        /// </summary>
        public static Dictionary<string, bool> CaptureBoolSettings(Type type, object instance)
        {
            var result = new Dictionary<string, bool>(StringComparer.Ordinal);
            if (type == null || instance == null)
            {
                return result;
            }

            foreach (PropertyInfo prop in type.GetProperties(BindingFlags.Public | BindingFlags.Instance))
            {
                if (prop.PropertyType != typeof(bool) || !prop.CanRead)
                {
                    continue;
                }

                if (prop.GetCustomAttribute<BoolSettingAttribute>() == null)
                {
                    continue;
                }

                result[prop.Name] = (bool)prop.GetValue(instance);
            }

            return result;
        }

        /// <summary>
        /// SHA-256 (hex, lowercase) of the canonical key→value macro map, ordinal-sorted by key.
        /// Null/empty maps hash the canonical empty object <c>{}</c>. Because the map includes
        /// values, a value change with the same count produces a different fingerprint
        /// (decision D6: <c>count + sha256</c>).
        /// </summary>
        public static string MacrosFingerprint(Dictionary<string, string> macros)
        {
            string canonical;
            if (macros == null || macros.Count == 0)
            {
                canonical = "{}";
            }
            else
            {
                var sb = new StringBuilder();
                sb.Append('{');
                bool first = true;
                foreach (KeyValuePair<string, string> kv in macros.OrderBy(k => k.Key, StringComparer.Ordinal))
                {
                    if (!first)
                    {
                        sb.Append(',');
                    }
                    first = false;
                    sb.Append(JsonString(kv.Key)).Append(':').Append(JsonString(kv.Value));
                }
                sb.Append('}');
                canonical = sb.ToString();
            }

            return Sha256Hex(canonical);
        }

        /// <summary>The canonical JSON form of a snapshot (plan :381) — deterministic, insertion-ordered.</summary>
        public static string CanonicalJson(OptionsSnapshot s)
        {
            if (s == null)
            {
                throw new ArgumentNullException(nameof(s));
            }

            var sb = new StringBuilder();
            sb.Append('{');
            sb.Append("\"settings\":").Append(BoolDictJson(s.Settings));
            sb.Append(",\"serviceThemeLib\":").Append(JsonString(s.ServiceThemeLib));
            sb.Append(",\"serviceThemeLibAnthems\":").Append(JsonString(s.ServiceThemeLibAnthems));
            sb.Append(",\"filter\":").Append(BoolDictJson(s.Filter));
            sb.Append(",\"plannedCameras\":").Append(BoolDictJson(s.PlannedCameras));
            sb.Append(",\"macroCount\":").Append(s.MacroCount.ToString(CultureInfo.InvariantCulture));
            sb.Append(",\"macrosSha256\":").Append(JsonString(s.MacrosSha256));
            sb.Append('}');
            return sb.ToString();
        }

        /// <summary>SHA-256 (hex, lowercase) of the snapshot's canonical form (plan §D3).</summary>
        public static string Hash(OptionsSnapshot snapshot)
        {
            return Sha256Hex(CanonicalJson(snapshot));
        }

        /// <summary>
        /// The per-setting delta between two snapshots (plan :381: "per-setting (last, current)
        /// pairs where values differ, precomputed by the engine for the UI"). Names for the
        /// composite settings are prefixed (<c>Filter.</c>, <c>PlannedCameras.</c>); top-level
        /// settings use the property name. <see cref="OptionChange.AffectsElementCount"/> is set
        /// for <c>Filter.*</c> changes (they directly select which element types are emitted) and
        /// left false otherwise (the v1 rule — extend as more count-affecting settings are confirmed).
        /// </summary>
        public static OptionsDelta Diff(OptionsSnapshot last, OptionsSnapshot current)
        {
            var delta = new OptionsDelta();
            OptionsSnapshot l = last ?? new OptionsSnapshot();
            OptionsSnapshot c = current ?? new OptionsSnapshot();

            AddBoolDictChanges(delta, string.Empty, l.Settings, c.Settings, affectsElementCount: false);
            AddChangeIfDifferent(delta, "ServiceThemeLib", l.ServiceThemeLib, c.ServiceThemeLib, affectsElementCount: false);
            AddChangeIfDifferent(delta, "ServiceThemeLibAnthems", l.ServiceThemeLibAnthems, c.ServiceThemeLibAnthems, affectsElementCount: false);
            AddBoolDictChanges(delta, "Filter.", l.Filter, c.Filter, affectsElementCount: true);
            AddBoolDictChanges(delta, "PlannedCameras.", l.PlannedCameras, c.PlannedCameras, affectsElementCount: false);

            // Macros report exactly ONE row: a count change subsumes any value change (both hash
            // inputs move together); the value-only row is the D6 case (same count, different values).
            if (Equals(l.MacroCount, c.MacroCount))
            {
                AddChangeIfDifferent(delta, "Macros", l.MacrosSha256, c.MacrosSha256, affectsElementCount: false);
            }
            else
            {
                AddChangeIfDifferent(delta, "MacroCount", l.MacroCount, c.MacroCount, affectsElementCount: false);
            }
            return delta;
        }

        /// <summary>SHA-256 (hex, lowercase) of a UTF-8 string.</summary>
        public static string Sha256Hex(string utf8)
        {
            byte[] hash;
            using (SHA256 sha = SHA256.Create())
            {
                hash = sha.ComputeHash(Encoding.UTF8.GetBytes(utf8));
            }

            var sb = new StringBuilder(hash.Length * 2);
            for (int i = 0; i < hash.Length; i++)
            {
                sb.Append(hash[i].ToString("x2", CultureInfo.InvariantCulture));
            }
            return sb.ToString();
        }

        private static void AddBoolDictChanges(OptionsDelta delta, string namePrefix,
            Dictionary<string, bool> last, Dictionary<string, bool> current, bool affectsElementCount)
        {
            Dictionary<string, bool> l = last ?? new Dictionary<string, bool>();
            Dictionary<string, bool> c = current ?? new Dictionary<string, bool>();

            var names = new SortedSet<string>(StringComparer.Ordinal);
            foreach (string key in l.Keys)
            {
                names.Add(key);
            }
            foreach (string key in c.Keys)
            {
                names.Add(key);
            }

            foreach (string name in names)
            {
                bool hasLast = l.TryGetValue(name, out bool lastValue);
                bool hasCurrent = c.TryGetValue(name, out bool currentValue);
                if (hasLast && hasCurrent && lastValue == currentValue)
                {
                    continue;
                }

                delta.Changes.Add(new OptionChange
                {
                    Name = namePrefix + name,
                    Previous = hasLast ? (object)lastValue : null,
                    Current = hasCurrent ? (object)currentValue : null,
                    AffectsElementCount = affectsElementCount,
                });
            }
        }

        private static void AddChangeIfDifferent(OptionsDelta delta, string name, object last, object current, bool affectsElementCount)
        {
            if (Equals(last, current))
            {
                return;
            }

            delta.Changes.Add(new OptionChange
            {
                Name = name,
                Previous = last,
                Current = current,
                AffectsElementCount = affectsElementCount,
            });
        }

        private static string BoolDictJson(Dictionary<string, bool> dict)
        {
            if (dict == null || dict.Count == 0)
            {
                return "{}";
            }

            var sb = new StringBuilder();
            sb.Append('{');
            bool first = true;
            foreach (KeyValuePair<string, bool> kv in dict.OrderBy(k => k.Key, StringComparer.Ordinal))
            {
                if (!first)
                {
                    sb.Append(',');
                }
                first = false;
                sb.Append(JsonString(kv.Key)).Append(kv.Value ? ":true" : ":false");
            }
            sb.Append('}');
            return sb.ToString();
        }

        /// <summary>Minimal JSON string escaper (quotes, backslash, control chars) for the canonical form.</summary>
        private static string JsonString(string value)
        {
            value = value ?? string.Empty;
            var sb = new StringBuilder(value.Length + 2);
            sb.Append('"');
            foreach (char ch in value)
            {
                switch (ch)
                {
                    case '"': sb.Append("\\\""); break;
                    case '\\': sb.Append("\\\\"); break;
                    case '\b': sb.Append("\\b"); break;
                    case '\f': sb.Append("\\f"); break;
                    case '\n': sb.Append("\\n"); break;
                    case '\r': sb.Append("\\r"); break;
                    case '\t': sb.Append("\\t"); break;
                    default:
                        if (ch < ' ')
                        {
                            sb.Append("\\u").Append(((int)ch).ToString("x4", CultureInfo.InvariantCulture));
                        }
                        else
                        {
                            sb.Append(ch);
                        }
                        break;
                }
            }
            sb.Append('"');
            return sb.ToString();
        }
    }
}
