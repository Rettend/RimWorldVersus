using System.Collections.Generic;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using Verse;

namespace Multiplayer.Client.Factions;

[HarmonyPatch(typeof(CaravanInventoryUtility), nameof(CaravanInventoryUtility.TryGetBestFood))]
static class TravelFood
{
    static void Postfix(Caravan caravan, Pawn forPawn, ref Thing food, ref Pawn owner, ref bool __result)
    {
        if (__result || TravelGroups.Of(caravan) is not { } group || !caravan.ContainsPawn(forPawn)) return;
        foreach (var member in group.Members)
        {
            if (member == caravan || !CaravanInventoryUtility.TryGetBestFood(member, forPawn, out food, out owner)) continue;
            __result = true;
            member.RecacheInventory();
            return;
        }
    }
}

[HarmonyPatch(typeof(CaravanInventoryUtility), nameof(CaravanInventoryUtility.TryGetBestMedicine))]
static class TravelMedicine
{
    static void Postfix(Caravan caravan, Pawn patient, ref Medicine medicine, ref Pawn owner, ref bool __result)
    {
        if (__result || TravelGroups.Of(caravan) is not { } group || !caravan.ContainsPawn(patient)) return;
        foreach (var member in group.Members)
        {
            if (member == caravan || !CaravanInventoryUtility.TryGetBestMedicine(member, patient, out medicine, out owner)) continue;
            __result = true;
            member.RecacheInventory();
            return;
        }
    }
}

[HarmonyPatch(typeof(Caravan_NeedsTracker), nameof(Caravan_NeedsTracker.AnyPawnOutOfFood))]
static class TravelFoodWarning
{
    static List<Thing> Supplies(Caravan caravan)
    {
        if (TravelGroups.Of(caravan) is not { } group) return CaravanInventoryUtility.AllInventoryItems(caravan);
        var supplies = new List<Thing>();
        foreach (var member in group.Members)
            supplies.AddRange(CaravanInventoryUtility.AllInventoryItems(member));
        return supplies;
    }

    static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions) =>
        instructions.MethodReplacer(AccessTools.Method(typeof(CaravanInventoryUtility), nameof(CaravanInventoryUtility.AllInventoryItems)),
            AccessTools.Method(typeof(TravelFoodWarning), nameof(Supplies)));
}
