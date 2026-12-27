using HarmonyLib;
using RimWorld;
using Verse;

namespace Multiplayer.Client.Patches;

[HarmonyPatch(typeof(GameComponent_Bossgroup), nameof(GameComponent_Bossgroup.NumTimesCalledBossgroup))]
static class PreviewBossWave
{
    static bool Prefix(GameComponent_Bossgroup __instance, BossgroupDef bossgroupDef, ref int __result)
    {
        if (!Multiplayer.InInterface) return true;
        __instance.timesCalledBossgroups.TryGetValue(bossgroupDef, out __result);
        return false;
    }
}

[HarmonyPatch(typeof(Pawn_RelationsTracker), nameof(Pawn_RelationsTracker.GetPregnancyApproachForPartner))]
static class PreviewPregnancyApproach
{
    static bool Prefix(Pawn_RelationsTracker __instance, Pawn partner, ref PregnancyApproach __result)
    {
        if (!Multiplayer.InInterface) return true;
        if (!__instance.pregnancyApproaches.TryGetValue(partner, out __result) &&
            !partner.relations.pregnancyApproaches.TryGetValue(__instance.pawn, out __result))
            __result = PregnancyApproach.Normal;
        return false;
    }
}

[HarmonyPatch(typeof(Pawn_FoodRestrictionTracker), nameof(Pawn_FoodRestrictionTracker.BabyFoodAllowed))]
static class PreviewBabyFood
{
    static bool Prefix(Pawn_FoodRestrictionTracker __instance, ThingDef food, ref bool __result)
    {
        if (!Multiplayer.InInterface) return true;
        __result = ITab_Pawn_Feeding.BabyConsumableFoods.Contains(food) &&
            (__instance.allowedBabyFoodTypes == null || !__instance.allowedBabyFoodTypes.TryGetValue(food, out var allowed) || allowed);
        return false;
    }
}

[HarmonyPatch(typeof(Pawn_InventoryStockTracker), nameof(Pawn_InventoryStockTracker.GetCurrentEntryFor))]
static class PreviewInventoryStock
{
    static bool Prefix(Pawn_InventoryStockTracker __instance, InventoryStockGroupDef group, ref InventoryStockEntry __result)
    {
        if (!Multiplayer.InInterface) return true;
        if (!__instance.stockEntries.TryGetValue(group, out __result))
            __result = __instance.CreateDefaultEntryFor(group);
        return false;
    }
}