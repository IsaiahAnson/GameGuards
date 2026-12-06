// Shared by the pieces of the CompatShield split (compiled in as source). AI disclosure: written with Claude (Anthropic)
// under the author's direction.
using System.Collections.Generic;

namespace Mentalize.Shared
{
    /// <summary>Remembers which log keys were already written, so a problem that repeats every frame is logged once.</summary>
    internal sealed class LogOnce
    {
        readonly HashSet<string> seen = new HashSet<string>();

        /// <summary>True the first time a key is passed, false after. Safe to call from any thread.</summary>
        public bool First(string key)
        {
            lock (seen) return seen.Add(key ?? "");
        }

        public void Clear()
        {
            lock (seen) seen.Clear();
        }
    }
}
