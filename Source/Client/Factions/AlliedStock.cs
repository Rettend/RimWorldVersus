using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using Multiplayer.Client.Util;
using RimWorld;
using Verse;
using Verse.AI;

namespace Multiplayer.Client.Factions;

static class AlliedStock
{
    internal static Faction OwnerAlly(Faction faction, Thing item)
    {
        if (!PlayerRelations.Active || !PlayerRelations.Player(faction) ||
            item?.def.category != ThingCategory.Item || item.SpawnedParentOrMe is not { } parent) return null;
        if (parent is Building { Faction: { } owner })
            return PlayerRelations.Allied(faction, owner) ? owner : null;
        if (parent != item && parent is not Building) return null;
        int id = LooseItemWealth.Owner(parent.Position, parent.Map.MpComp().factionData.Values);
        if (id < 0 || id == faction.loadID) return null;
        foreach (var relation in faction.relations)
            if (relation.other.loadID == id && relation.kind == FactionRelationKind.Ally &&
                PlayerRelations.Pair(faction, relation.other)) return relation.other;
        return null;
    }

    internal static bool Protected(Pawn pawn, Thing item) => OwnerAlly(pawn.Faction, item) != null;

    [HarmonyPatch(typeof(BookUtility), nameof(BookUtility.IsValidBook))]
    static class AutomaticReading
    {
        static bool Prefix(Pawn pawn, Thing thing) => !Protected(pawn, thing);
    }

    [HarmonyPatch]
    static class GenePacks
    {
        static IEnumerable<MethodBase> TargetMethods()
        {
            yield return AccessTools.Method(typeof(WorkGiver_HaulToGeneBank), nameof(WorkGiver_HaulToGeneBank.HasJobOnThing));
            yield return AccessTools.Method(typeof(WorkGiver_HaulToGeneBank), nameof(WorkGiver_HaulToGeneBank.JobOnThing));
        }

        static bool Prefix(Pawn pawn, Thing t, bool forced) => forced || !Protected(pawn, t);
    }

    // Construction also uses this method, with checkReachability disabled.
    [HarmonyPatch(typeof(HaulAIUtility), nameof(HaulAIUtility.PawnCanAutomaticallyHaulFast_NewTemp))]
    static class AutomaticHaul
    {
        static bool Prefix(Pawn p, Thing t, bool forced, bool checkReachability) =>
            forced || !checkReachability || !Protected(p, t);
    }

    [HarmonyPatch]
    static class Equipment
    {
        static IEnumerable<MethodBase> TargetMethods()
        {
            yield return AccessTools.Method(typeof(JobGiver_PickupDroppedWeapon), "TryGiveJob");
            yield return AccessTools.Method(typeof(JobGiver_PickUpOpportunisticWeapon), "TryGiveJob");
            yield return AccessTools.Method(typeof(JobGiver_OptimizeApparel), "TryGiveJob");
        }

        static void Postfix(Pawn pawn, ref Job __result)
        {
            if (__result != null && (__result.def == JobDefOf.Wear || __result.def == JobDefOf.Equip) &&
                Protected(pawn, __result.targetA.Thing)) __result = null;
        }
    }

    [HarmonyPatch]
    static class Candidates
    {
        static IEnumerable<MethodBase> TargetMethods()
        {
            yield return AccessTools.Method(typeof(JobGiver_OptimizeApparel), "TryGiveJob");
            yield return MpMethodUtil.GetLocalFunc(typeof(Toils_Haul), nameof(Toils_Haul.CheckForGetOpportunityDuplicate),
                localFunc: "DupeValidator");
        }

        static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions, MethodBase __originalMethod)
        {
            bool apparel = __originalMethod.DeclaringType == typeof(JobGiver_OptimizeApparel);
            var forbidden = AccessTools.Method(typeof(ForbidUtility), nameof(ForbidUtility.IsForbidden), [typeof(Thing), typeof(Pawn)]);
            foreach (var instruction in instructions)
            {
                if (instruction.Calls(forbidden))
                    instruction.operand = AccessTools.Method(typeof(Candidates), apparel ? nameof(Wear) : nameof(Extra));
                yield return instruction;
            }
        }

        static bool Wear(Thing t, Pawn pawn) => t.IsForbidden(pawn) || t is Apparel && Protected(pawn, t);
        static bool Extra(Thing t, Pawn pawn) => t.IsForbidden(pawn) ||
            pawn.CurJob?.def == JobDefOf.HaulToCell && Protected(pawn, t);
    }
}
