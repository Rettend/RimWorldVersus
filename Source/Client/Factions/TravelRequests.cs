using System;
using System.Collections.Generic;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using Verse;

namespace Multiplayer.Client.Factions;

[HarmonyPatch(typeof(CaravanInventoryUtility), nameof(CaravanInventoryUtility.HasThings))]
static class TravelRequestStock
{
    static void Postfix(Caravan caravan, ThingDef thingDef, int count, Func<Thing, bool> validator, ref bool __result)
    {
        if (validator?.Target is not TradeRequestComp request || !PlayerRelations.Active) return;
        if (!TravelRequests.OwnsRequest(request, caravan.Faction))
        {
            __result = false;
            return;
        }
        if (__result || TravelGroups.Of(caravan) is not { } group) return;
        foreach (var member in group.Members)
        {
            foreach (var item in CaravanInventoryUtility.AllInventoryItems(member))
                if (item.def == thingDef && validator(item)) count -= item.stackCount;
            if (count > 0) continue;
            __result = true;
            return;
        }
    }
}

[HarmonyPatch(typeof(TradeRequestComp), nameof(TradeRequestComp.Fulfill))]
static class TravelRequests
{
    internal static bool OwnsRequest(TradeRequestComp request, Faction faction)
    {
        foreach (var quest in Find.QuestManager.QuestsListForReading)
        {
            if (quest.State != QuestState.Ongoing || !quest.TryGetPlayerFaction(out var owner)) continue;
            foreach (var part in quest.PartsListForReading)
                if (part is QuestPart_InitiateTradeRequest trade && trade.settlement == request.parent &&
                    trade.requestedThingDef == request.requestThingDef && trade.requestedCount == request.requestCount)
                    return owner == faction;
        }
        return true;
    }

    static bool Prefix(TradeRequestComp __instance, Caravan caravan) =>
        !PlayerRelations.Active || Multiplayer.InInterface ||
        caravan != null && caravan.Faction == TickPatch.currentExecutingCmdFaction && __instance.ActiveRequest &&
        CaravanVisitUtility.SettlementVisitedNow(caravan) == __instance.parent &&
        CaravanInventoryUtility.HasThings(caravan, __instance.requestThingDef, __instance.requestCount, __instance.PlayerCanGive);

    static List<Thing> Take(Caravan caravan, Func<Thing, int> quantity)
    {
        var items = CaravanInventoryUtility.TakeThings(caravan, quantity);
        if (TravelGroups.Of(caravan) is not { } group) return items;
        foreach (var member in group.Members)
            if (member != caravan) items.AddRange(CaravanInventoryUtility.TakeThings(member, quantity));
        TravelTrade.Refresh(caravan);
        return items;
    }

    static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions) =>
        instructions.MethodReplacer(AccessTools.Method(typeof(CaravanInventoryUtility), nameof(CaravanInventoryUtility.TakeThings)),
            AccessTools.Method(typeof(TravelRequests), nameof(Take)));
}
