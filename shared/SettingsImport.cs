// Shared by the pieces of the CompatShield split (compiled in as source). AI disclosure: written with Claude (Anthropic)
// under the author's direction.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace Mentalize.Shared
{
    /// <summary>
    /// A piece's first launch copies its settings from CompatShield's file, so a player who tuned CompatShield keeps the same
    /// values (docs/split/PLAN.md, "Settings"). Only the piece's own keys are read; the old file is never changed.
    /// </summary>
    internal static class SettingsImport
    {
        public const string OldFileName = "local.compatshield.cfg";

        /// <summary>
        /// Reads "Key = Value" lines for the wanted keys from a BepInEx config file, in any section. Returns the raw values
        /// (an empty map when the file is missing or unreadable). A key listed twice keeps its last value, as BepInEx does.
        /// </summary>
        public static Dictionary<string, string> Read(string path, IEnumerable<string> keys) => Read(path, keys, out _);

        /// <summary>
        /// The same, and says whether the file exists but couldn't be read (locked or no permission), so the caller can try
        /// again on a later launch instead of treating it as a file without the keys.
        /// </summary>
        public static Dictionary<string, string> Read(string path, IEnumerable<string> keys, out bool unreadable)
        {
            unreadable = false;
            var wanted = new HashSet<string>(keys);
            var found = new Dictionary<string, string>();
            string[] lines;
            try
            {
                if (!File.Exists(path)) return found;
                lines = File.ReadAllLines(path);
            }
            catch (Exception)
            {
                unreadable = true;
                return found;
            }
            foreach (var raw in lines)
            {
                var line = raw.Trim();
                if (line.Length == 0 || line[0] == '#' || line[0] == '[') continue;
                int eq = line.IndexOf('=');
                if (eq <= 0) continue;
                var key = line.Substring(0, eq).Trim();
                if (wanted.Contains(key)) found[key] = line.Substring(eq + 1).Trim();
            }
            return found;
        }

        /// <summary>"Key = Value, Key = Value" in the order the keys were asked for, for the one log line.</summary>
        public static string Describe(Dictionary<string, string> values, IEnumerable<string> order) =>
            string.Join(", ", order.Where(values.ContainsKey).Select(k => k + " = " + values[k]));
    }
}
