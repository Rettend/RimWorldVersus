using System.Linq;
using System.Reflection;
using HarmonyLib;
using Multiplayer.Client.Util;
using RimWorld;
using Verse;

namespace Multiplayer.Client.Factions;

[HarmonyPatch(typeof(HumanEmbryo), nameof(HumanEmbryo.BestAvailableGrowthVat))]
static class ColonyGrowthVats
{
    static bool Prefix(HumanEmbryo __instance, ref Building_GrowthVat __result)
    {
        if (!PlayerRelations.Active) return true;
        var origin = __instance.PositionHeld;
        __result = __instance.MapHeld?.listerBuildings.AllBuildingsColonistOfDef(ThingDefOf.GrowthVat)
            .OfType<Building_GrowthVat>()
            .Where(v => v.Faction == Faction.OfPlayer && !v.Working && v.selectedEmbryo == null && v.SelectedPawn == null)
            .OrderByDescending(v => v.PowerOn).ThenBy(v => (origin - v.Position).LengthHorizontalSquared)
            .ThenBy(v => v.thingIDNumber).FirstOrDefault();
        return false;
    }
}

[HarmonyPatch(typeof(WorkGiver_HaulToGeneBank), nameof(WorkGiver_HaulToGeneBank.FindGeneBank))]
static class AssignedGeneBank
{
    static bool Prefix(Pawn pawn, Thing genepackThing) => !PlayerRelations.Active ||
        genepackThing is not Genepack { targetContainer: { } bank } || bank.Faction == pawn.Faction || PlayerRelations.Allied(pawn.Faction, bank.Faction);
}

[HarmonyPatch]
static class AutomaticGeneBank
{
    static MethodBase TargetMethod() => MpMethodUtil.GetLambda(typeof(WorkGiver_HaulToGeneBank),
        nameof(WorkGiver_HaulToGeneBank.FindGeneBank), lambdaOrdinal: 0);

    static bool Prefix(Pawn ___pawn, Thing x) => !PlayerRelations.Active || x.Faction == ___pawn.Faction || PlayerRelations.Allied(___pawn.Faction, x.Faction);
}
