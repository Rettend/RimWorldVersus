using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using RimWorld;
using Verse;
using Verse.AI;

namespace Multiplayer.Client.Factions;

static class AlliedConstruction
{
    internal static bool Worker(Pawn pawn) => pawn.RaceProps.Humanlike &&
        pawn.HostFaction == null && !pawn.IsSlave && !pawn.IsPrisoner && !pawn.IsSubhuman &&
        (pawn.DevelopmentalStage & (DevelopmentalStage.Newborn | DevelopmentalStage.Baby)) == 0;

    internal static bool Shared(Pawn pawn, Thing t) =>
        AlliedJobs.LivingAllies(pawn.Faction, t.Faction) && Worker(pawn) && Shareable(t);

    internal static bool Shareable(Thing t)
    {
        if (t is Blueprint or Frame) return true;
        if (t is IThingHolderWithDrawnPawn || t is not Building building || building is Building_GravEngine or Building_ShipComputerCore or
            Building_ShipReactor or Building_PodLauncher or Building_PassengerShuttle or Building_Throne or
            Building_MechGestator or Building_MechCharger or Building_MechRelay or Building_Enterable or
            Building_CryptosleepCasket or MapPortal or Building_Casket { ContainedThing: Pawn }) return false;
        foreach (var comp in building.AllComps)
            if (comp is CompTransporter or CompShuttle or CompLaunchable or CompPilotConsole or CompShipPart or
                CompBandNode or CompMechRelay or CompBiosculpterPod or CompAssignableToPawn_DeathrestCasket or
                IThingHolderWithDrawnPawn) return false;
        return true;
    }

    // Neutral colonies can place incompatible plans over each other before joining.
    static bool Superseded(Blueprint plan)
    {
        if (!plan.Spawned || AlliedStorage.Current(plan.Map) is not { allies.Length: > 0 }) return false;
        foreach (var cell in plan.OccupiedRect())
        foreach (var other in cell.GetThingList(plan.Map))
            if (Overrides(other, plan)) return true;
        return false;
    }

    static bool Overrides(Thing first, Blueprint second)
    {
        if (first is not (Blueprint or Frame) || first == second ||
            !SharedWorkRules.TakesPrecedence(first is Frame, first.thingIDNumber, false, second.thingIDNumber) ||
            !AlliedJobs.LivingAllies(first.Faction, second.Faction)) return false;

        var solid = first is Blueprint_Install install ? install.ThingToInstall.def :
            first.def.entityDefToBuild.frameDef ?? first.def;
        var proposed = second.EntityToBuild();
        return proposed == (first is Blueprint b ? b.EntityToBuild() : first.def.entityDefToBuild) ||
            GenSpawn.SpawningWipes(solid, second.def) || !GenConstruct.CanPlaceBlueprintOver(proposed, solid);
    }

    [HarmonyPatch(typeof(GenConstruct), nameof(GenConstruct.BlocksConstruction))]
    static class Overlap
    {
        static void Postfix(Thing constructible, Thing t, ref bool __result)
        {
            if (__result && t is Blueprint plan && Overrides(constructible, plan)) __result = false;
        }
    }

    // A vanished blueprint may have been wiped by a different colony's identical frame.
    [HarmonyPatch(typeof(JobDriver_HaulToContainer), "TryReplaceWithFrame")]
    static class Redirect
    {
        static bool Prefix(JobDriver_HaulToContainer __instance, TargetIndex index)
        {
            if (!PlayerRelations.Active || __instance.job.GetTarget(index).Thing is not Blueprint_Build plan) return true;
            var pawn = __instance.pawn;
            return plan.Position.GetEdifice(pawn.Map) is not Frame frame || !PlayerRelations.Player(pawn.Faction) ||
                plan.Faction == frame.Faction && Eligible(frame, pawn);
        }
    }

    [HarmonyPatch(typeof(WorkGiver_ConstructDeliverResources), "IsNewValidNearbyNeeder")]
    static class Delivery
    {
        static bool Prefix(Thing t, IConstructible constructible, Pawn pawn) =>
            !PlayerRelations.Active || constructible is not Thing primary || primary.Faction != pawn.Faction ||
            t.Faction == pawn.Faction;
    }

    static bool Eligible(Thing t, Pawn pawn)
    {
        if (t.Faction != pawn.Faction && !Shared(pawn, t)) return false;
        if (t is Blueprint_Install install && install.ThingToInstall is Building source &&
            PlayerRelations.Pair(pawn.Faction, source.Faction) && !Shared(pawn, source)) return false;
        if (t is Blueprint or Frame && t.def?.entityDefToBuild is TerrainDef terrain && t.Spawned &&
            BuildingWork.ProtectedFloor(t.Map, t.Position, terrain.isFoundation, pawn.Faction)) return false;
        return t is not Blueprint plan || !Superseded(plan);
    }

    [HarmonyPatch]
    static class WorkFaction
    {
        static IEnumerable<MethodBase> TargetMethods()
        {
            foreach (var type in new[] { typeof(WorkGiver_ConstructDeliverResourcesToBlueprints),
                         typeof(WorkGiver_ConstructDeliverResourcesToFrames) })
            {
                yield return AccessTools.Method(type, "HasJobOnThing");
                yield return AccessTools.Method(type, "JobOnThing");
            }
            yield return AccessTools.Method(typeof(WorkGiver_ConstructFinishFrames), "JobOnThing");
            yield return AccessTools.Method(typeof(WorkGiver_ConstructDeliverResources), "IsNewValidNearbyNeeder");
            yield return AccessTools.Method(typeof(WorkGiver_FixBrokenDownBuilding), "HasJobOnThing");
            yield return AccessTools.Method(typeof(WorkGiver_Uninstall), "HasJobOnThing");
            yield return AccessTools.Method(typeof(RepairUtility), "PawnCanRepairEver");
            yield return AccessTools.Method(typeof(RefuelWorkGiverUtility), "CanRefuel");
        }

        static Faction Owner(Thing t, Pawn pawn) =>
            !PlayerRelations.Active || !PlayerRelations.Player(pawn.Faction) ? t.Faction :
            Eligible(t, pawn) ? pawn.Faction : null;

        static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions, MethodBase original)
        {
            int pawn = original.GetParameters().Single(p => p.ParameterType == typeof(Pawn)).Position +
                (original.IsStatic ? 0 : 1);
            var faction = AccessTools.PropertyGetter(typeof(Thing), nameof(Thing.Faction));
            bool found = false;
            foreach (var code in instructions)
            {
                if (!found && code.Calls(faction))
                {
                    found = true;
                    yield return CodeInstruction.LoadArgument(pawn).MoveLabelsFrom(code);
                    yield return CodeInstruction.Call(typeof(WorkFaction), nameof(Owner));
                }
                else yield return code;
            }
            if (!found) throw new InvalidOperationException($"Missing target faction in {original}");
        }
    }

    [HarmonyPatch(typeof(WorkGiver_DeconstructForBlueprint), "BuildableBlueprintsAt")]
    static class Replacement
    {
        static void Postfix(Pawn pawn, IntVec3 cell, ref IEnumerable<Blueprint> __result)
        {
            if (AlliedStorage.Current(pawn.Map) is not { allies.Length: > 0 }) return;
            var plans = pawn.Map.blueprintGrid[cell];
            __result = plans == null ? [] : plans.Where(b => Eligible(b, pawn));
        }
    }

    [HarmonyPatch(typeof(Blueprint), nameof(Blueprint.TryReplaceWithSolidThing))]
    static class Build
    {
        static bool Prefix(Blueprint __instance, Pawn workerPawn, ref bool jobEnded)
        {
            if (!PlayerRelations.Active || !PlayerRelations.Player(workerPawn.Faction) ||
                !PlayerRelations.Player(__instance.Faction) || Eligible(__instance, workerPawn)) return true;
            workerPawn.jobs.EndCurrentJob(JobCondition.Incompletable);
            jobEnded = true;
            return false;
        }

        static void SetOwner(Thing result, Faction worker, Blueprint plan)
        {
            var owner = PlayerRelations.Allied(worker, plan.Faction) ? plan.Faction : worker;
            if (plan is Blueprint_Install && PlayerRelations.Allied(owner, result.Faction)) owner = result.Faction;
            result.SetFactionDirect(owner);
        }

        static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
        {
            var set = AccessTools.Method(typeof(Thing), nameof(Thing.SetFactionDirect));
            foreach (var code in instructions)
            {
                if (!code.Calls(set)) yield return code;
                else
                {
                    yield return new CodeInstruction(OpCodes.Ldarg_0).MoveLabelsFrom(code);
                    yield return CodeInstruction.Call(typeof(Build), nameof(SetOwner));
                }
            }
        }
    }

    [HarmonyPatch(typeof(GenConstruct), nameof(GenConstruct.HandleBlockingThingJob))]
    static class Clearing
    {
        static void Postfix(Thing constructible, Pawn worker, ref Job __result)
        {
            if (__result == null || !PlayerRelations.Active) return;
            if (NeutralItems.Owner(__result.targetA.Thing, worker.Faction) != null ||
                __result.targetA.Thing is Frame frame && PlayerRelations.Allied(constructible.Faction, frame.Faction))
                __result = null;
            else if (PlayerRelations.Allied(worker.Faction, constructible.Faction))
                __result.targetC = constructible;
        }
    }

    [HarmonyPatch(typeof(WorkGiver_ConstructDeliverResources), "RemoveExistingFloorJob")]
    static class ClearFloor
    {
        static void Postfix(Pawn pawn, Blueprint blue, Job __result)
        {
            if (__result != null && PlayerRelations.Allied(pawn.Faction, blue.Faction))
                __result.targetC = blue;
        }
    }

    [HarmonyPatch(typeof(WorkGiver_DeconstructForBlueprint), "JobOnThing")]
    static class ClearBuilding
    {
        static void Postfix(Pawn pawn, Thing t, Job __result)
        {
            if (__result == null || AlliedStorage.Current(pawn.Map) is not { allies.Length: > 0 }) return;
            foreach (var plan in WorkGiver_DeconstructForBlueprint.BuildableBlueprintsAt(pawn, t.Position))
                if (GenConstruct.CanReplace(plan.EntityToBuild(), t.def, plan.Stuff, t.Stuff))
                {
                    if (plan.Faction != pawn.Faction) __result.targetC = plan;
                    return;
                }
        }
    }
}
