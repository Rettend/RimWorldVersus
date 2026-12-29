using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using Multiplayer.Client.Util;
using RimWorld;
using Verse;
using Verse.AI;

namespace Multiplayer.Client.Factions;

[HarmonyPatch]
static class AlliedZones
{
    static IEnumerable<MethodBase> TargetMethods()
    {
        yield return AccessTools.EnumeratorMoveNext(AccessTools.Method(typeof(WorkGiver_Grower), "PotentialWorkCellsGlobal"));
        yield return AccessTools.Method(typeof(WorkGiver_GrowerSow), "JobOnCell");
        yield return AccessTools.Method(typeof(WorkGiver_GrowerHarvest), "HasJobOnCell");
        yield return AccessTools.Method(typeof(HaulAIUtility), "HaulablePlaceValidator");
        yield return AccessTools.Method(typeof(WorkGiver_Fish), "NonScanJob");
        yield return MpMethodUtil.GetLambda(typeof(JobDriver_Fish), "MakeNewToils");
        yield return MpMethodUtil.GetLambda(typeof(JobDriver_Fish), "CompleteFishingToil");
    }

    static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions, MethodBase __originalMethod)
    {
        bool fish = __originalMethod.DeclaringType == typeof(WorkGiver_Fish) ||
            __originalMethod.DeclaringType == typeof(JobDriver_Fish) ||
            __originalMethod.DeclaringType?.DeclaringType == typeof(JobDriver_Fish);
        foreach (var instruction in instructions)
        {
            if (instruction.Calls(AccessTools.PropertyGetter(typeof(ZoneManager), nameof(ZoneManager.AllZones))))
            {
                instruction.opcode = OpCodes.Call;
                instruction.operand = AccessTools.Method(typeof(AlliedZones), nameof(Zones));
            }
            if (instruction.Calls(AccessTools.Method(typeof(GridsUtility), nameof(GridsUtility.GetZone))))
                instruction.operand = AccessTools.Method(typeof(AlliedZones), fish ? nameof(Fishing) : nameof(Growing));
            if (instruction.Calls(AccessTools.Method(typeof(ZoneManager), nameof(ZoneManager.ZoneAt))))
            {
                instruction.opcode = OpCodes.Call;
                instruction.operand = AccessTools.Method(typeof(AlliedZones), nameof(ClearOf));
            }
            if (instruction.Calls(AccessTools.Method(typeof(GridsUtility), nameof(GridsUtility.GetPlantToGrowSettable))))
                instruction.operand = AccessTools.Method(typeof(AlliedZones), nameof(Planter));
            yield return instruction;
        }
    }

    static List<Zone> Zones(ZoneManager manager)
    {
        if (AlliedStorage.Current(manager.map) is not { allies.Length: > 0 } data) return manager.AllZones;
        var list = new List<Zone>(manager.AllZones);
        foreach (var other in data.allies)
            foreach (var zone in other.zoneManager.AllZones)
                if (zone is Zone_Growing or Zone_Fishing) list.Add(zone);
        return list;
    }

    static Zone ClearOf(ZoneManager manager, IntVec3 c) => Growing(c, manager.map);
    static IPlantToGrowSettable Planter(IntVec3 c, Map map) =>
        c.GetPlantToGrowSettable(map) ?? Growing(c, map) as IPlantToGrowSettable;

    static Zone Growing(IntVec3 c, Map map) => Find<Zone_Growing>(c, map);
    static Zone Fishing(IntVec3 c, Map map) => Find<Zone_Fishing>(c, map);

    static Zone Find<T>(IntVec3 c, Map map) where T : Zone
    {
        var zone = map.zoneManager.ZoneAt(c);
        if (zone is T || AlliedStorage.Current(map) is not { } data) return zone;
        foreach (var ally in data.allies)
            if (ally.zoneManager.ZoneAt(c) is T other) return other;
        return zone;
    }

    [HarmonyPatch(typeof(WorkGiver_Grower), nameof(WorkGiver_Grower.CalculateWantedPlantDef))]
    static class Crop
    {
        static void Postfix(IntVec3 c, Map map, ref ThingDef __result)
        {
            if (__result == null && PlayerRelations.Active && Growing(c, map) is Zone_Growing zone)
                __result = zone.GetPlantDefToGrow();
        }
    }

    [HarmonyPatch(typeof(WorkGiver_GrowerSow), nameof(WorkGiver_GrowerSow.JobOnCell))]
    static class Sow
    {
        static bool Prefix(Pawn pawn, IntVec3 c)
        {
            if (AlliedStorage.Current(pawn.Map) is not { allies.Length: > 0 }) return true;
            foreach (var thing in c.GetThingList(pawn.Map))
                if (thing is Blueprint or Frame && PlayerRelations.Allied(pawn.Faction, thing.Faction)) return false;
            return true;
        }
    }
}
