using System.Collections.Generic;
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

[HarmonyPatch(typeof(Zone_Growing), nameof(Zone_Growing.PlantDefToGrow), MethodType.Getter)]
static class PreviewCrop
{
    static bool Prefix(Zone_Growing __instance, ref ThingDef __result)
    {
        if (!Multiplayer.InInterface || __instance.plantDefToGrow != null) return true;
        __result = Default(__instance);
        return false;
    }

    internal static ThingDef Default(Zone_Growing zone) =>
        PollutionUtility.SettableEntirelyPolluted(zone) ? ThingDefOf.Plant_Toxipotato : ThingDefOf.Plant_Potato;
}

[HarmonyPatch(typeof(Zone_Growing), nameof(Zone_Growing.GetInspectString))]
static class InspectCrop
{
    static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
    {
        var crop = AccessTools.Field(typeof(Zone_Growing), nameof(Zone_Growing.plantDefToGrow));
        foreach (var code in instructions)
            yield return code.LoadsField(crop)
                ? CodeInstruction.Call(typeof(InspectCrop), nameof(Read)).MoveLabelsFrom(code)
                : code;
    }

    internal static ThingDef Read(Zone_Growing zone) =>
        Multiplayer.Client != null && zone.plantDefToGrow == null ? PreviewCrop.Default(zone) : zone.plantDefToGrow;
}
