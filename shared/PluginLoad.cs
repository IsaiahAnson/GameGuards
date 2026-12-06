// Shared by the pieces of the CompatShield split (compiled in as source). AI disclosure: written with Claude (Anthropic)
// under the author's direction.
using System;
using System.Linq;
using System.Reflection;
using BepInEx;

namespace Mentalize.Shared
{
    /// <summary>The assembly-load questions every preloader piece asks: what loaded, is it a plugin, is the game loaded.</summary>
    internal static class PluginLoad
    {
        public static string NameOf(Assembly asm)
        {
            try { return asm?.GetName().Name; }
            catch { return null; }
        }

        /// <summary>
        /// Plugins load once the game's own assemblies are up, so patching game code at a plugin's load is as safe as a plugin
        /// doing it. A dynamic assembly has no location and is never a plugin.
        /// </summary>
        public static bool IsPlugin(Assembly asm)
        {
            try { return !asm.IsDynamic && asm.Location.StartsWith(Paths.PluginPath, StringComparison.OrdinalIgnoreCase); }
            catch { return false; }
        }

        /// <summary>The game's RoR2 assembly, or null before Unity has loaded it.</summary>
        public static Assembly Game() => AppDomain.CurrentDomain.GetAssemblies().FirstOrDefault(a => NameOf(a) == "RoR2");
    }
}
