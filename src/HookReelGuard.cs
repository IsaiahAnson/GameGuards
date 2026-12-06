// Game Guards: a grapple whose target is gone no longer throws every tick.
// Copied from CompatShield.cs (HookReelGuard) for the split (CompatShield issue #17). Keep the two copies in step until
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
    public static class HookReelGuard
    {
     const BindingFlags Any=BindingFlags.Public|BindingFlags.NonPublic|BindingFlags.Static|BindingFlags.Instance;
     static Harmony harmony; static Assembly game; static bool tried; static FieldInfo victimField, ownerTransformField, hookStateField, projectileControllerField, controllerOwnerField; static object reelFailValue; internal static int lookupCount;
     public static void Apply(Harmony h,Assembly ror2) { harmony=h; game=ror2; try {
      var ev=ror2.GetType("RoR2.Run")?.GetEvent("onRunStartGlobal",Any); if(ev==null) throw new MissingMemberException("Run.onRunStartGlobal");
      ev.AddEventHandler(null,Delegate.CreateDelegate(ev.EventHandlerType,typeof(HookReelGuard).GetMethod(nameof(Start),Any)));
     } catch(Exception e) { Patcher.Log.LogWarning("Hook reel guard: cant watch run starts, not applied: "+e.Message); } }
     static void Start(object _) { if(tried)return; tried=true; try {
      var t=game.GetType("RoR2.Projectile.HookProjectileImpact"); var reel=t?.GetMethod("Reel",Any|BindingFlags.DeclaredOnly);
      var victim=t?.GetField("victim",Any); var owner=t?.GetField("ownerTransform",Any); var state=t?.GetField("hookState",Any); var pc=t?.GetField("projectileController",Any); var ownerMember=pc?.FieldType.GetField("owner",Any); var failValue=state==null?null:Enum.Parse(state.FieldType,"ReelFail");
      if(reel==null||reel.ReturnType!=typeof(bool)||victim==null||owner==null||state==null||pc==null||ownerMember==null||failValue==null) throw new MissingMemberException("HookProjectileImpact.Reel shape changed");
      victimField=victim; ownerTransformField=owner; hookStateField=state; projectileControllerField=pc; controllerOwnerField=ownerMember; reelFailValue=failValue; lookupCount++; var cctor=t.TypeInitializer; // Do not patch at load: inspect and defer any Unity-touching initializer to run start.
      harmony.Patch(reel,prefix:new HarmonyMethod(typeof(HookReelGuard).GetMethod(nameof(Prefix),Any)));
      Patcher.Log.LogInfo("Game: a hook with a missing owner or victim now fails its reel cleanly");
     } catch(Exception e) { Patcher.Log.LogWarning("Hook reel guard: shape changed or patch failed, not applied: "+e.Message); } }
     static bool Prefix(object __instance,ref bool __result) { try {
      var victim=victimField.GetValue(__instance); var owner=ownerTransformField.GetValue(__instance);
      var pc=projectileControllerField.GetValue(__instance); var ownerObj=pc==null?null:controllerOwnerField.GetValue(pc);
      if(Alive(victim)&&Alive(owner)&&Alive(ownerObj))return true;
      hookStateField.SetValue(__instance,reelFailValue); victimField.SetValue(__instance,null); __result=false; return false;
     } catch(Exception e) { Patcher.WarnOnce("hook-reel-check", "Hook reel guard: couldnt check owner/victim; reel runs unchanged: "+e.Message); return true; } }
     static bool Alive(object x)=>x!=null&&!x.Equals(null);
     public static bool ShouldFail(bool owner,bool victim,bool ownerTransform)=>!owner||!victim||!ownerTransform;
    }
}
