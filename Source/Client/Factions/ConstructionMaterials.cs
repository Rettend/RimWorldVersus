using System.Collections.Generic;
using HarmonyLib;
using RimWorld;
using Verse;

namespace Multiplayer.Client.Factions;

internal sealed class ConstructionMaterials
{
    // Allowed areas and lord restrictions can differ even between pawns of the same faction.
    readonly Dictionary<(ThingDef, int, int), (int count, bool complete)> stock = new();

    static bool Available(Map map, ThingDef need, int amount, Pawn pawn, ConstructionMaterials cache)
    {
        var key = (need, pawn.thingIDNumber, pawn.Faction?.loadID ?? -1);
        if (cache != null && cache.stock.TryGetValue(key, out var saved) && (saved.complete || saved.count >= amount))
            return saved.count >= amount;

        var things = map.listerThings.ThingsOfDef(need);
        int count = 0;
        int i = 0;
        while (i < things.Count && count < amount)
        {
            var item = things[i++];
            if (!item.IsForbidden(pawn)) count += item.stackCount;
        }
        if (cache != null) cache.stock[key] = (count, i == things.Count);
        return count >= amount;
    }

    [HarmonyPatch(typeof(ItemAvailability), nameof(ItemAvailability.ThingsAvailableAnywhere))]
    static class Check
    {
        static bool Prefix(Map ___map, ThingDef need, int amount, Pawn pawn, ref bool __result)
        {
            if (!PlayerRelations.Active) return true;
            var cache = Multiplayer.Ticking ? ___map.MpComp()?.constructionMaterials : null;
            __result = Available(___map, need, amount, pawn, cache);
            return false;
        }
    }

    [HarmonyPatch(typeof(ItemAvailability), nameof(ItemAvailability.Tick))]
    static class Clear
    {
        static void Postfix(Map ___map)
        {
            if (PlayerRelations.Active) ___map.MpComp()?.constructionMaterials.stock.Clear();
        }
    }

    // Menus and paused orders must also bypass the outer, tick-based blueprint cache.
    [HarmonyPatch(typeof(GenConstruct), nameof(GenConstruct.CanGetResources_NewTemp))]
    static class Resources
    {
        static bool Prefix(Thing thing, Pawn pawn, bool forced, ref bool __result)
        {
            if (!PlayerRelations.Active || Multiplayer.Ticking || thing is not IConstructible plan ||
                thing is Blueprint_Install || thing.Map == null || thing.Map != pawn.Map) return true;
            var costs = plan.TotalMaterialCost();
            if (costs.NullOrEmpty()) return true;
            __result = false;
            foreach (var cost in costs)
            {
                int amount = GenConstruct.NeededNow_NewTemp(plan, cost.thingDef, pawn, forced);
                if (amount <= 0) continue;
                __result = Available(thing.Map, cost.thingDef, amount, pawn, null);
                if (!__result) break;
            }
            return false;
        }
    }

    // Right-click work searches also touch the delivery giver's separate failure cache.
    [HarmonyPatch(typeof(WorkGiver_ConstructDeliverResources), "NotifyNoReachableResourceFound")]
    static class Remember
    {
        static bool Prefix() => !PlayerRelations.Active || Multiplayer.Ticking;
    }

    [HarmonyPatch(typeof(WorkGiver_ConstructDeliverResources), "NoReachableResourceFailedThisTick")]
    static class Read
    {
        static bool Prefix() => !PlayerRelations.Active || Multiplayer.Ticking;
    }
}
