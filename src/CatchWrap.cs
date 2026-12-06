// Game Guards: wraps a range of a method's IL in try/catch, for the guards that keep a loop going.
// Copied from CompatShield.cs (CatchWrap) for the split (CompatShield issue #17). Keep the two copies in step until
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
    /// Transpiler helper for the guards below: wrap a method's code from <c>start</c> to its end in
    /// try { ... } catch (T) { handler(exception, key) }. Only that one exception type is ever caught; anything else
    /// (and anything thrown before <c>start</c>) is never touched, so it keeps its own stack trace and no CompatShield code
    /// runs while it unwinds. Harmony finalizers can't do that: one that may swallow an exception has to return it
    /// otherwise, and Harmony then rethrows it with "throw ex", which restarts its stack trace at the guarded method
    /// (that hid where a stack overflow really came from).
    /// </summary>
    static class CatchWrap
    {
        // Labels are handled as boxed objects: the netstandard2.1 build can't name Harmony's Label type (CS7069).
        static readonly FieldInfo labelsField = typeof(CodeInstruction).GetField("labels");
        static System.Collections.IList LabelsOf(CodeInstruction ci) => (System.Collections.IList)labelsField.GetValue(ci);

        static IEnumerable<object> Targets(CodeInstruction ci)
        {
            var t = ci.operand?.GetType();
            if (t == null) yield break;
            if (t.FullName == "System.Reflection.Emit.Label") yield return ci.operand;
            else if (t.IsArray && t.GetElementType()?.FullName == "System.Reflection.Emit.Label")
                foreach (var o in (Array)ci.operand) yield return o;
        }

        /// <summary>Wraps code[start..] in place. Returns null on success, else why it left the code alone.</summary>
        public static string Wrap(List<CodeInstruction> code, int start, ILGenerator generator, MethodBase method,
            Type catchType, string key, MethodInfo handler)
        {
            if (method is MethodInfo mi && mi.ReturnType != typeof(void)) return "a non-void method";
            if (start < 0 || start >= code.Count || code.Skip(start).All(ci => ci.opcode == OpCodes.Nop || ci.opcode == OpCodes.Ret))
                return "no code to guard";
            // Nothing may jump into the region from before it or back out of it. Exception handling already inside it (a
            // foreach's try/finally) is fine: it nests inside the new try, and its leaves stay inside the region.
            var before = new HashSet<object>(code.Take(start).SelectMany(ci => LabelsOf(ci).Cast<object>()));
            var inside = new HashSet<object>(code.Skip(start).SelectMany(ci => LabelsOf(ci).Cast<object>()));
            for (int i = 0; i < code.Count; i++)
            {
                foreach (var t in Targets(code[i]))
                {
                    if (i >= start && before.Contains(t)) return "a jump back out of the guarded code";
                    if (i < start && inside.Contains(t)) return "a jump into the guarded code";
                }
            }
            object end = generator.DefineLabel();
            for (int i = start; i < code.Count; i++)
                if (code[i].opcode == OpCodes.Ret) { code[i].opcode = OpCodes.Leave; code[i].operand = end; }   // labels stay
            var last = code[code.Count - 1].opcode;
            if (last != OpCodes.Leave && last != OpCodes.Throw && last != OpCodes.Br && last != OpCodes.Br_S)
                code.Add(new CodeInstruction(OpCodes.Leave, end));
            // The try opens on a fresh nop, so a jump to the first guarded instruction lands inside the try.
            var open = new CodeInstruction(OpCodes.Nop);
            open.blocks.Add(new ExceptionBlock(ExceptionBlockType.BeginExceptionBlock));
            code.Insert(start, open);
            var ldKey = new CodeInstruction(OpCodes.Ldstr, key);            // catch: (exception) -> (exception, key)
            ldKey.blocks.Add(new ExceptionBlock(ExceptionBlockType.BeginCatchBlock, catchType));
            var call = new CodeInstruction(OpCodes.Call, handler);
            call.blocks.Add(new ExceptionBlock(ExceptionBlockType.EndExceptionBlock));
            var ret = new CodeInstruction(OpCodes.Ret);
            LabelsOf(ret).Add(end);
            code.Add(ldKey);
            code.Add(call);
            code.Add(ret);
            return null;
        }

        /// <summary>Wraps code[start..end] (inclusive) in place as try { ... } catch (T) { load...; handler(exception, loaded...) } and carries on with the next
        /// instruction, so it can guard a stretch in the middle of a loop. The stretch must be straight-line code that starts and ends with an empty stack.
        /// Returns null on success, else why it left the code alone.</summary>
        public static string WrapRange(List<CodeInstruction> code, int start, int end, ILGenerator generator, Type catchType, IEnumerable<CodeInstruction> load, MethodInfo handler)
        {
            if (start < 0 || end < start || end + 1 >= code.Count) return "no code to guard";
            for (int i = start; i <= end; i++)
            {
                if (LabelsOf(code[i]).Count > 0) return "a jump into the guarded code";
                if (code[i].blocks.Count > 0) return "exception handling inside the guarded code";
                if (Targets(code[i]).Any() || code[i].opcode == OpCodes.Ret) return "a jump out of the guarded code";
            }
            object after = generator.DefineLabel();
            LabelsOf(code[end + 1]).Add(after);
            var catchCode = load.ToList();
            catchCode.Add(new CodeInstruction(OpCodes.Call, handler));
            catchCode[0].blocks.Add(new ExceptionBlock(ExceptionBlockType.BeginCatchBlock, catchType));
            catchCode[catchCode.Count - 1].blocks.Add(new ExceptionBlock(ExceptionBlockType.EndExceptionBlock));
            catchCode.Insert(0, new CodeInstruction(OpCodes.Leave, after));
            code.InsertRange(end + 1, catchCode);
            var open = new CodeInstruction(OpCodes.Nop);
            open.blocks.Add(new ExceptionBlock(ExceptionBlockType.BeginExceptionBlock));
            code.Insert(start, open);
            return null;
        }
    }
}
