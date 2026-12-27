using System;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using Multiplayer.Client.Factions;
using RimWorld;
using RimWorld.Planet;

namespace Multiplayer.Client.ModCompat;

internal static class AlmostThere
{
    private static MethodInfo forced, active, release;

    internal static ModPatches Resolve(Assembly assembly)
    {
        const string comp = "CaravanDontRest.CompNightRestControl";
        const string utility = "CaravanDontRest.RestThresholdUtility";
        var plan = new ModPatches(assembly, typeof(AlmostThere));
        if (assembly.GetType(comp, true).BaseType?.FullName != typeof(WorldObjectComp).FullName)
            throw new InvalidOperationException(comp + " must be a WorldObjectComp");
        forced = plan.Method(comp, "get_ThresholdForceResting", "Boolean()");
        active = plan.Method(utility, "get_ThresholdsActive", "static Boolean()");
        release = plan.Method(utility, "Release", "static Void(Caravan,CompNightRestControl)");

        plan.Add(comp, "<GetGizmos>b__9_1", "Void()", prefix: nameof(Owned));
        plan.sync = plan.targets[^1].method;
        plan.Add(utility, "Update", "static Void(Caravan)", prefix: nameof(BeforeUpdate), change: il =>
        {
            int i = il.FindIndex(c => c.opcode == OpCodes.Cgt);
            if (i < 2 || il[i - 1].opcode != OpCodes.Ldloc_3 || il[i - 2].opcode != OpCodes.Ldloc_1)
                throw new InvalidOperationException("Missing minimum rest vs resume threshold comparison");
            ModPatches.Replace(il, OpCodes.Cgt, null, 1, AccessTools.Method(typeof(AlmostThere), nameof(AtResume)));
        });
        plan.Add("CaravanDontRest.Caravan_NightResting_Patch", "Postfix", "static Void(Caravan,Boolean&)",
            change: il => ModPatches.Replace(il, OpCodes.Call,
                "RimWorld.Planet.CaravanArrivalTimeEstimator.EstimatedTicksToArrive", 1,
                AccessTools.Method(typeof(AlmostThere), nameof(Arrival))));
        return plan;
    }

    private static bool Owned(WorldObjectComp __instance)
    {
        if (Multiplayer.Client == null) return true;
        var actor = Multiplayer.InInterface ? Faction.OfPlayer : TickPatch.currentExecutingCmdFaction;
        return __instance.parent is Caravan { Spawned: true } caravan && PlayerRelations.Player(actor) &&
               caravan.Faction == actor && caravan.GetComponent(__instance.GetType()) == __instance;
    }

    private static bool BeforeUpdate(Caravan __0)
    {
        if (Multiplayer.Client == null || __0?.pather.Moving != true || !__0.pather.Paused) return true;
        var comp = __0.GetComponent(forced.DeclaringType);
        if (comp == null || !(bool)forced.Invoke(comp, null)) return false;
        if ((bool)active.Invoke(null, null)) return true;
        release.Invoke(null, [__0, comp]);
        return false;
    }

    private static bool AtResume(float current, float resume) =>
        Multiplayer.Client == null ? current > resume : current >= resume;

    // Inspecting a caravan populates the native 100-tick ETA cache.
    private static int Arrival(Caravan caravan, bool cache) =>
        CaravanArrivalTimeEstimator.EstimatedTicksToArrive(caravan, cache && Multiplayer.Client == null);
}