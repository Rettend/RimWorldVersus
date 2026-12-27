using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using Verse;

namespace Multiplayer.Client.ModCompat;

internal static class Hauling
{
    internal static ModPatches Resolve(Assembly assembly)
    {
        var plan = new ModPatches(assembly, typeof(Hauling));
        plan.Add("PickUpAndHaul.HarmonyPatches", "JobDriver_HaulToCell_PostFix",
            "static Void(JobDriver_HaulToCell)", prefix: nameof(AllowUnload));
        plan.Add("PickUpAndHaul.JobDriver_UnloadYourHauledInventory", "FirstUnloadableThing",
            "static ThingCount(Pawn,HashSet`1)", change: il =>
                ModPatches.Replace(il, OpCodes.Call, "System.Linq.Enumerable.ThenBy", 1,
                    AccessTools.Method(typeof(Hauling), nameof(ByName))));
        return plan;
    }

    private static bool AllowUnload() => Multiplayer.Client == null || Scribe.mode != LoadSaveMode.PostLoadInit;

    private static IOrderedEnumerable<Thing> ByName(IOrderedEnumerable<Thing> things, Func<Thing, string> key) =>
        Multiplayer.Client == null ? things.ThenBy(key) :
            things.ThenBy(key, StringComparer.Ordinal).ThenBy(t => t.thingIDNumber);
}