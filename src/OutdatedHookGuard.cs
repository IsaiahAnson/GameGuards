// Game Guards: a hook an update broke is skipped so the rest of that mod keeps loading.
// Copied from CompatShield.cs (HookShield) for the split (CompatShield issue #17). Keep the two copies in step until
// CompatShield drops this entry. AI disclosure: written with Claude (Anthropic) under the author's direction.

using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using MonoMod.RuntimeDetour.HookGen;
using UnityEngine;

namespace GameGuards
{
    /// <summary>
    /// When a game update changes a method's signature, MonoMod rejects old On.* hooks with
    /// "Parameter ... of hook for X doesn't match". That exception escapes into the mod's startup or
    /// run setup and aborts everything after it. Skip just that hook instead, and ignore the
    /// "Stack empty" the mod later hits when it removes the hook that was never added.
    /// Game Guards change: a hook whose mod has an unofficial patch that skips its own outdated hooks is left to that patch
    /// (see <see cref="LeftToOwnPatch"/>), because the patch acts on the skip (the TinkersSatchel patch switches on Unstable
    /// Bomb's replacement hook when it sees one).
    /// </summary>
    static class HookShield
    {
        static readonly HashSet<string> reported = new HashSet<string>();

        /// <summary>Mods whose unofficial patch skips that mod's outdated hooks itself: mod assembly, patch assembly, the
        /// patch's guard type and its on/off field.</summary>
        internal static readonly string[][] OwnPatches =
        {
            new[] { "TinkersSatchel", "TinkersSatchelUnofficialPatch", "TinkersSatchelUnofficialPatch.OutdatedHookGuard", "skip" },
        };

        /// <summary>
        /// True when the hook's mod has an unofficial patch loaded whose own outdated-hook skip is on: the error is passed
        /// through unchanged so that patch's catch sees it. A patch that is off, or whose switch can't be read, leaves the hook
        /// to this guard, since a mod that stops loading is the worse outcome. The harness swaps this out.
        /// </summary>
        internal static Func<string, bool> LeftToOwnPatch = DefaultLeftToOwnPatch;

        static bool DefaultLeftToOwnPatch(string owner)
        {
            foreach (var row in OwnPatches)
            {
                if (row[0] != owner) continue;
                try
                {
                    var patch = AppDomain.CurrentDomain.GetAssemblies().FirstOrDefault(a => !a.IsDynamic && a.GetName().Name == row[1]);
                    var field = patch?.GetType(row[2], false)?.GetField(row[3], BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static);
                    if (!(field != null && field.GetValue(null) is bool on && on)) return false;
                    // The flag alone isn't enough: if the patch's prefixes failed to go in, it unpatches them and nothing would
                    // catch the error. Its prefix on HookEndpointManager.Add must be there too.
                    var add = typeof(HookEndpointManager).GetMethods(BindingFlags.Public | BindingFlags.Static)
                        .FirstOrDefault(m => m.Name == "Add" && !m.IsGenericMethodDefinition && m.GetParameters().Length == 2);
                    var info = add == null ? null : Harmony.GetPatchInfo(add);
                    return info != null && info.Prefixes.Any(p => p.PatchMethod?.DeclaringType?.Assembly == patch);
                }
                catch { return false; }
            }
            return false;
        }

        public static void Apply(Harmony h)
        {
            harmonyRef = h;
            Patch(h, "Add", nameof(AddFinalizer));
            Patch(h, "Modify", nameof(AddFinalizer));
            Patch(h, "Remove", nameof(RemoveFinalizer));
            Patch(h, "Unmodify", nameof(RemoveFinalizer));
        }

        static void Patch(Harmony h, string name, string finalizer)
        {
            var target = typeof(HookEndpointManager).GetMethods(BindingFlags.Public | BindingFlags.Static)
                .First(m => m.Name == name && !m.IsGenericMethodDefinition && m.GetParameters().Length == 2);
            var fin = typeof(HookShield).GetMethod(finalizer, BindingFlags.NonPublic | BindingFlags.Static);
            h.Patch(target, finalizer: new HarmonyMethod(fin));
        }

        internal static Harmony harmonyRef;

        static Exception AddFinalizer(Exception __exception, object[] __args)
        {
            if (__exception == null || LeftToOwnPatch(OwnerOf(__args))) return __exception;
            if (__exception is InvalidOperationException && __exception.Message.Contains("of hook for")
                && __exception.Message.Contains("doesn't match"))
            {
                Report("Skipped an outdated hook so the mod can keep loading", __args, __exception.Message);
                return null;
            }
            // The mod was compiled against a hook type (On.*.orig_X / hook_X) that the game update renamed away.
            // Look through invocation wrappers: errors raised in OnAdd handlers arrive as TargetInvocationException.
            var inner = Innermost(__exception);
            if (inner is TypeLoadException && (inner.Message.Contains("expected class 'orig_")
                || inner.Message.Contains("expected class 'hook_")))
            {
                Report("Skipped a hook whose hook type no longer exists after the game update", __args, inner.Message);
                return null;
            }
            return __exception;
        }

        static Exception RemoveFinalizer(Exception __exception, object[] __args)
        {
            if (__exception == null || LeftToOwnPatch(OwnerOf(__args))) return __exception;
            if (__exception is InvalidOperationException && __exception.Message.StartsWith("Stack empty"))
            {
                Report("Ignored removing a hook that was never added", __args, null);
                return null;
            }
            return __exception;
        }

        static Exception Innermost(Exception e)
        {
            while (e is TargetInvocationException tie && tie.InnerException != null)
                e = tie.InnerException;
            return e;
        }

        static string OwnerOf(object[] args)
        {
            var hook = args.Length > 1 ? args[1] as Delegate : null;
            try { return hook?.Method?.DeclaringType?.Assembly.GetName().Name ?? "?"; }
            catch { return "?"; }
        }

        static void Report(string what, object[] args, string detail)
        {
            var method = args.Length > 0 ? args[0] as MethodBase : null;
            string owner = OwnerOf(args);
            string target = method == null ? "?" : $"{method.DeclaringType?.FullName}.{method.Name}";
            if (reported.Add($"{what}|{owner}|{target}"))
                Patcher.Log.LogWarning($"{what}: {owner} -> {target}" + (detail != null ? $" ({detail})" : ""));
        }
    }
}
