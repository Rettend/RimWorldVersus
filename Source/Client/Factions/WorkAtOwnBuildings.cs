using System;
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
static class WorkAtOwnBuildings
{
    static IEnumerable<MethodBase> TargetMethods()
    {
        foreach (var name in new[] { "Validator", "ProcessCell" })
            yield return MpMethodUtil.GetLocalFunc(typeof(JobGiver_Work), nameof(JobGiver_Work.TryIssueJobPackage), localFunc: name);
    }

    static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
    {
        var thing = AccessTools.Method(typeof(WorkGiver_Scanner), nameof(WorkGiver_Scanner.HasJobOnThing));
        var cell = AccessTools.Method(typeof(WorkGiver_Scanner), nameof(WorkGiver_Scanner.HasJobOnCell));
        int found = 0;
        foreach (var instruction in instructions)
        {
            if (instruction.Calls(thing) || instruction.Calls(cell))
            {
                instruction.operand = AccessTools.Method(typeof(WorkAtOwnBuildings),
                    instruction.Calls(thing) ? nameof(OnThing) : nameof(OnCell));
                instruction.opcode = OpCodes.Call;
                found++;
            }
            yield return instruction;
        }
        if (found == 0) throw new InvalidOperationException("Missing automatic work check.");
    }

    static bool Supported(WorkGiver scanner) =>
        scanner is WorkGiver_ConstructDeliverResources or WorkGiver_ConstructFinishFrames or WorkGiver_DeconstructForBlueprint
            or WorkGiver_Repair or WorkGiver_FixBrokenDownBuilding or WorkGiver_Refuel || BuildingWork.Order(scanner) != null;

    static bool OnThing(WorkGiver_Scanner scanner, Pawn pawn, Thing t, bool forced)
    {
        if (t is not (Building or Blueprint) || !PlayerRelations.Pair(t.Faction, pawn.Faction))
            return scanner.HasJobOnThing(pawn, t, forced);
        if (!Supported(scanner))
        {
            if (t is Building && pawn.Map.designationManager.DesignationOn(t) == null &&
                !(t is Building_WorkTable or Building_ResearchBench && PlayerRelations.Allied(pawn.Faction, t.Faction)))
                return false;
            return scanner.HasJobOnThing(pawn, t, forced);
        }
        return AlliedConstruction.Shared(pawn, t) && scanner.HasJobOnThing(pawn, t, forced) &&
            (forced || !Search.Local(pawn, scanner));
    }

    static bool OnCell(WorkGiver_Scanner scanner, Pawn pawn, IntVec3 cell, bool forced)
    {
        if (!scanner.HasJobOnCell(pawn, cell, forced)) return false;
        if (forced || BuildingWork.Order(scanner) is not { } def ||
            AlliedStorage.Current(pawn.Map) is not { allies.Length: > 0 } data ||
            BuildingWork.LocalFloor(data, cell, def)) return true;
        return AlliedConstruction.Worker(pawn) && !Search.Local(pawn, scanner);
    }

    [HarmonyPatch(typeof(JobGiver_Work), nameof(JobGiver_Work.TryIssueJobPackage))]
    static class Search
    {
        [ThreadStatic] static (JobGiver_Work giver, WorkTypeDef type, bool? local) current;

        static void Prefix(JobGiver_Work __instance, out (JobGiver_Work, WorkTypeDef, bool?) __state)
        {
            __state = current;
            current = (__instance, null, null);
        }

        static void Finalizer((JobGiver_Work, WorkTypeDef, bool?) __state) => current = __state;

        // Only search after a valid allied target, once per work type in this job search.
        internal static bool Local(Pawn pawn, WorkGiver scanner)
        {
            var type = scanner.def.workType;
            if (current.type == type && current.local.HasValue) return current.local.Value;
            if (current.giver == null || AlliedStorage.Current(pawn.Map) is not { } data) return false;
            var givers = current.giver.emergency ? pawn.workSettings.WorkGiversInOrderEmergency :
                pawn.workSettings.WorkGiversInOrderNormal;
            bool found = false;
            foreach (var giver in givers)
            {
                if (giver.def.workType != type || giver is not WorkGiver_Scanner other || !Supported(other) ||
                    !current.giver.PawnCanUseWorkGiver(pawn, other)) continue;
                if (Available(pawn, other, data))
                {
                    found = true;
                    break;
                }
            }
            current.type = type;
            current.local = found;
            return found;
        }

        static bool Available(Pawn pawn, WorkGiver_Scanner scanner, FactionMapData data)
        {
            if (scanner.def.scanThings)
            {
                var things = scanner.PotentialWorkThingsGlobal(pawn) ??
                    pawn.Map.listerThings.ThingsMatching(scanner.PotentialWorkThingRequest);
                foreach (var target in things)
                    if (target.Faction == pawn.Faction && !target.IsForbidden(pawn) &&
                        scanner.HasJobOnThing(pawn, target) &&
                        pawn.CanReach(target, scanner.PathEndMode, scanner.MaxPathDanger(pawn))) return true;
            }
            if (scanner.def.scanCells && BuildingWork.Order(scanner) is { } def)
                foreach (var cell in scanner.PotentialWorkCellsGlobal(pawn))
                    if (BuildingWork.LocalFloor(data, cell, def) && !cell.IsForbidden(pawn) &&
                        scanner.HasJobOnCell(pawn, cell) &&
                        pawn.CanReach(cell, scanner.PathEndMode, scanner.MaxPathDanger(pawn))) return true;
            return false;
        }
    }
}
