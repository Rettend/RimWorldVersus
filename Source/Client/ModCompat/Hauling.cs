using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using HarmonyLib;
using Verse;

namespace Multiplayer.Client.ModCompat;

internal static class Hauling
{
    internal static ModPatches Resolve(Assembly assembly)
    {
        var plan = new ModPatches(assembly, typeof(Hauling));
        const string comp = "PickUpAndHaul.CompHauledToInventory";
        plan.Add(comp, "RegisterHauledItem", "Void(Thing)", postfix: nameof(Register));
        plan.Add(comp, "PostExposeData", "Void()", postfix: nameof(Reload));
        plan.Native(typeof(Thing), nameof(Thing.Destroy), postfix: nameof(Destroyed));
        plan.Add("PickUpAndHaul.HarmonyPatches", "JobDriver_HaulToCell_PostFix",
            "static Void(JobDriver_HaulToCell)", prefix: nameof(AllowUnload));
        plan.Add("PickUpAndHaul.JobDriver_UnloadYourHauledInventory", "FirstUnloadableThing",
            "static ThingCount(Pawn,HashSet`1)", change: il =>
                ModPatches.Replace(il, OpCodes.Call, "System.Linq.Enumerable.ThenBy", 1,
                    AccessTools.Method(typeof(Hauling), nameof(ByName))));
        return plan;
    }

    private static readonly ConditionalWeakTable<Thing, List<System.WeakReference<HashSet<Thing>>>> tracking = new();

    private static void Register(Thing __0, HashSet<Thing> ___takenToInventory)
    {
        if (__0 == null || ___takenToInventory == null) return;
        if (__0.Destroyed)
        {
            if (Multiplayer.Client != null) ___takenToInventory.Remove(__0);
            return;
        }
        var sets = tracking.GetOrCreateValue(__0);
        foreach (var weak in sets)
            if (weak.TryGetTarget(out var existing) && existing == ___takenToInventory) return;
        sets.Add(new(___takenToInventory));
    }

    private static void Reload(HashSet<Thing> ___takenToInventory)
    {
        if (Scribe.mode != LoadSaveMode.PostLoadInit || ___takenToInventory == null) return;
        if (Multiplayer.Client != null) ___takenToInventory.RemoveWhere(t => t == null || t.Destroyed);
        foreach (var thing in ___takenToInventory) Register(thing, ___takenToInventory);
    }

    private static void Destroyed(Thing __instance)
    {
        if (!__instance.Destroyed || !tracking.TryGetValue(__instance, out var sets)) return;
        tracking.Remove(__instance);
        if (Multiplayer.Client == null) return;
        foreach (var weak in sets)
            if (weak.TryGetTarget(out var set)) set.Remove(__instance);
    }

    private static bool AllowUnload() => Multiplayer.Client == null || Scribe.mode != LoadSaveMode.PostLoadInit;

    private static IOrderedEnumerable<Thing> ByName(IOrderedEnumerable<Thing> things, Func<Thing, string> key) =>
        Multiplayer.Client == null ? things.ThenBy(key) :
            things.ThenBy(key, StringComparer.Ordinal).ThenBy(t => t.thingIDNumber);
}