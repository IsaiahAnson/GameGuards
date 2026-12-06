// Shared by the pieces of the CompatShield split: compiled into each piece as source, so no piece needs another mod.
// See docs/split/PLAN.md ("Shared code", "No double patching"). AI disclosure: written with Claude (Anthropic) under the
// author's direction.
using System;
using System.Linq;
using System.Reflection;

namespace Mentalize.Shared
{
    /// <summary>
    /// Whether CompatShield, the all-in-one patcher the pieces come from, is loaded, and what its settings say. A piece leaves
    /// an entry to CompatShield while CompatShield's own copy of that entry is on, so no method gets patched twice.
    /// CompatShield reads its settings in its Finish, and BepInEx runs every patcher's Finish before any plugin loads, so read
    /// this at a plugin's assembly load or later.
    /// </summary>
    internal sealed class CompatShieldCheck
    {
        public const string AssemblyName = "CompatShield";
        const string PatcherType = "CompatShield.CompatShieldPatcher";
        const BindingFlags Static = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static;

        readonly Assembly assembly;
        readonly Type patcher;

        CompatShieldCheck(Assembly asm)
        {
            assembly = asm;
            try { patcher = asm?.GetType(PatcherType, false); }
            catch { patcher = null; }
        }

        public static CompatShieldCheck Read() =>
            From(AppDomain.CurrentDomain.GetAssemblies().FirstOrDefault(a => PluginLoad.NameOf(a) == AssemblyName));

        public static CompatShieldCheck From(Assembly asm) => new CompatShieldCheck(asm);

        public bool Present => assembly != null;

        /// <summary>
        /// Whether CompatShield's copy of an entry is on. False when CompatShield isn't loaded, or when its build has no class of
        /// that name (a later CompatShield that already dropped the entry). True when the class is there but the setting can't be
        /// read: patching twice is the worse mistake.
        /// </summary>
        public bool EntryOn(string className, Func<CompatShieldCheck, bool> settingOn)
        {
            if (assembly == null) return false;
            Type entry;
            try { entry = assembly.GetType("CompatShield." + className, false); }
            catch { entry = null; }
            return entry != null && settingOn(this);
        }

        /// <summary>A bool setting field of CompatShield's patcher; true when it can't be read.</summary>
        public bool Bool(string field) => Value(field) is bool b ? b : true;

        /// <summary>A number setting field of CompatShield's patcher; 1 when it can't be read (so "above 0" counts as on).</summary>
        public double Number(string field)
        {
            var v = Value(field);
            return v is int i ? i : v is float f ? f : v is double d ? d : 1;
        }

        object Value(string field)
        {
            try { return patcher?.GetField(field, Static)?.GetValue(null); }
            catch { return null; }
        }
    }
}
