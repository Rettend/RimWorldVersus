using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using RimWorld;
using Verse;
using Verse.AI;

namespace Multiplayer.Client.Factions;

static class BuildingWork
{
    internal static DesignationDef Order(WorkGiver giver) => giver switch
    {
        WorkGiver_Deconstruct => DesignationDefOf.Deconstruct,
        WorkGiver_Uninstall => DesignationDefOf.Uninstall,
        WorkGiver_Flick => DesignationDefOf.Flick,
        WorkGiver_EjectFuel => DesignationDefOf.EjectFuel,
        WorkGiver_PaintBuilding => DesignationDefOf.PaintBuilding,
        WorkGiver_RemovePaintBuilding => DesignationDefOf.RemovePaintBuilding,
        WorkGiver_ConstructRemoveFloor => DesignationDefOf.RemoveFloor,
        WorkGiver_ConstructRemoveFoundation => DesignationDefOf.RemoveFoundation,
        WorkGiver_PaintFloor => DesignationDefOf.PaintFloor,
        WorkGiver_RemovePaintFloor => DesignationDefOf.RemovePaintFloor,
        _ => null
    };

    internal static int FloorOwner(Map map, IntVec3 cell, bool foundation)
    {
        if (!cell.InBounds(map) || map.MpComp()?.terrainOwnership is not { } ledger) return 0;
        int index = map.cellIndices.CellToIndex(cell);
        return foundation ? ledger.Owner(index, TerrainLayer.Foundation, map.terrainGrid.FoundationAt(index)) :
            ledger.Owner(index, TerrainLayer.Top, map.terrainGrid.TopTerrainAt(index));
    }

    internal static bool ProtectedFloor(Map map, IntVec3 cell, bool foundation, Faction actor)
    {
        int id = FloorOwner(map, cell, foundation);
        return id > 0 && !AlliedStorage.InGroup(map, actor, id) &&
            PlayerRelations.Participating(Find.FactionManager.GetById(id));
    }

    internal static bool LocalFloor(FactionMapData data, IntVec3 cell, DesignationDef def)
    {
        int owner = FloorOwner(data.map, cell, def == DesignationDefOf.RemoveFoundation);
        return owner > 0 ? owner == data.factionId :
            data.designationManager.DesignationAt(cell, def)?.designationManager == data.designationManager;
    }

    internal static void Separate(Map map, Faction actor, Faction former)
    {
        foreach (var order in map.designationManager.AllDesignations.ToList())
        {
            if (BuildingOrder(order.def) && order.target.Thing?.GetInnerIfMinified()?.Faction == former ||
                FloorOrder(order.def) && FloorOwner(map, order.target.Cell, order.def == DesignationDefOf.RemoveFoundation) == former.loadID)
                order.Delete();
        }
        foreach (var plan in map.listerThings.ThingsInGroup(ThingRequestGroup.Blueprint)
                     .OfType<Blueprint_Install>().Where(b => b.Faction == actor).OrderBy(b => b.thingIDNumber).ToList())
            if (plan.Spawned && plan.ThingToInstall?.Faction == former)
                plan.Destroy(DestroyMode.Cancel);
    }

    internal static bool Allowed(Map map, Faction actor, Job job)
    {
        var def = job.def;
        if (job.targetC.Thing is Blueprint or Frame && !AlliedJobs.CanUse(actor, job.targetC.Thing.Faction)) return false;
        if (def == JobDefOf.HaulToContainer && job.targetB.Thing is Blueprint_Install install)
            return install.Spawned && AlliedJobs.CanUse(actor, install.ThingToInstall?.Faction);
        if (def == JobDefOf.Repair || def == JobDefOf.FixBrokenDownBuilding || def == JobDefOf.FinishFrame ||
            def == JobDefOf.PlaceNoCostFrame || def == JobDefOf.Deconstruct || def == JobDefOf.DeconstructForBlueprint ||
            def == JobDefOf.Uninstall || def == JobDefOf.RearmTurret || def == JobDefOf.RearmTurretAtomic ||
            def == JobDefOf.Flick || def == JobDefOf.EjectFuel || def == JobDefOf.PaintBuilding ||
            def == JobDefOf.RemovePaintBuilding)
            return AlliedJobs.CanUse(actor, job.targetA.Thing?.Faction) &&
                job.targetQueueA?.Exists(t => !AlliedJobs.CanUse(actor, t.Thing?.Faction)) != true;
        if (def != JobDefOf.RemoveFloor && def != JobDefOf.RemoveFoundation &&
            def != JobDefOf.PaintFloor && def != JobDefOf.RemovePaintFloor) return true;
        bool Lost(LocalTargetInfo spot)
        {
            return spot.IsValid && ProtectedFloor(map, spot.Cell, def == JobDefOf.RemoveFoundation, actor);
        }
        return !Lost(job.targetA) && job.targetQueueA?.Exists(Lost) != true;
    }

    static bool BuildingOrder(DesignationDef def) =>
        def == DesignationDefOf.Deconstruct || def == DesignationDefOf.Uninstall ||
        def == DesignationDefOf.Flick || def == DesignationDefOf.EjectFuel ||
        def == DesignationDefOf.PaintBuilding || def == DesignationDefOf.RemovePaintBuilding;

    internal static bool FloorOrder(DesignationDef def) =>
        def == DesignationDefOf.RemoveFloor || def == DesignationDefOf.RemoveFoundation ||
        def == DesignationDefOf.PaintFloor || def == DesignationDefOf.RemovePaintFloor;

    static readonly System.Type[] things = [typeof(WorkGiver_RemoveBuilding), typeof(WorkGiver_Flick),
        typeof(WorkGiver_EjectFuel), typeof(WorkGiver_PaintBuilding), typeof(WorkGiver_RemovePaintBuilding)];
    static readonly System.Type[] cells = [typeof(WorkGiver_ConstructAffectFloor), typeof(WorkGiver_PaintFloor),
        typeof(WorkGiver_RemovePaintFloor)];

    static FactionMapData[] Allies(Pawn pawn) =>
        AlliedStorage.Current(pawn.Map) is { allies.Length: > 0 } data && pawn.Faction == data.colony &&
        AlliedConstruction.Worker(pawn) ? data.allies : [];

    [HarmonyPatch]
    static class Skip
    {
        static IEnumerable<MethodBase> TargetMethods() =>
            things.Concat(cells).Append(typeof(WorkGiver_Repair)).Select(t => AccessTools.Method(t, "ShouldSkip"));

        static void Postfix(WorkGiver __instance, Pawn pawn, ref bool __result)
        {
            if (!__result) return;
            foreach (var ally in Allies(pawn))
                if (__instance is WorkGiver_Repair
                    ? pawn.Map.listerBuildingsRepairable.RepairableBuildings(ally.colony).Count > 0
                    : Order(__instance) is { } def && ally.designationManager.AnySpawnedDesignationOfDef(def))
                {
                    __result = false;
                    return;
                }
        }
    }

    [HarmonyPatch]
    static class Things
    {
        static IEnumerable<MethodBase> TargetMethods() =>
            things.Append(typeof(WorkGiver_Repair)).Select(t => AccessTools.Method(t, "PotentialWorkThingsGlobal"));

        static void Postfix(WorkGiver __instance, Pawn pawn, ref IEnumerable<Thing> __result)
        {
            foreach (var ally in Allies(pawn))
            {
                if (__instance is WorkGiver_Repair)
                    __result = __result.Concat(pawn.Map.listerBuildingsRepairable.RepairableBuildings(ally.colony));
                else if (Order(__instance) is { } def)
                    __result = __result.Concat(ally.designationManager.SpawnedDesignationsOfDef(def)
                        .Where(d => d.target.Thing is Building).Select(d => d.target.Thing));
            }
        }
    }

    [HarmonyPatch]
    static class Cells
    {
        static IEnumerable<MethodBase> TargetMethods() => cells.Select(t => AccessTools.Method(t, "PotentialWorkCellsGlobal"));

        static void Postfix(WorkGiver __instance, Pawn pawn, ref IEnumerable<IntVec3> __result)
        {
            if (Order(__instance) is not { } def) return;
            foreach (var ally in Allies(pawn))
                __result = __result.Concat(ally.designationManager.SpawnedDesignationsOfDef(def).Select(d => d.target.Cell));
        }
    }

    // Work givers, fail conditions and completion toils all look up the same order.
    [HarmonyPatch(typeof(DesignationManager), nameof(DesignationManager.DesignationOn), typeof(Thing), typeof(DesignationDef))]
    static class OnBuilding
    {
        static void Postfix(DesignationManager __instance, Thing t, DesignationDef def, ref Designation __result)
        {
            if (__result != null || t is not Building || !BuildingOrder(def) ||
                __instance != __instance.map?.designationManager ||
                AlliedStorage.Current(__instance.map) is not { allies.Length: > 0 } data) return;
            if (!AlliedJobs.CanUse(data.colony, t.Faction) || !AlliedConstruction.Shareable(t)) return;
            foreach (var ally in data.allies)
                if (ally.designationManager.DesignationOn(t, def) is { } order)
                {
                    __result = order;
                    return;
                }
        }
    }

    [HarmonyPatch(typeof(DesignationManager), nameof(DesignationManager.DesignationAt))]
    static class OnFloor
    {
        static void Postfix(DesignationManager __instance, IntVec3 c, DesignationDef def, ref Designation __result)
        {
            if (__result != null || !FloorOrder(def) || __instance != __instance.map?.designationManager ||
                AlliedStorage.Current(__instance.map) is not { allies.Length: > 0 } data) return;
            if (ProtectedFloor(__instance.map, c, def == DesignationDefOf.RemoveFoundation, data.colony)) return;
            foreach (var ally in data.allies)
                if (ally.designationManager.DesignationAt(c, def) is { } order)
                {
                    __result = order;
                    return;
                }
        }
    }

    [HarmonyPatch(typeof(DesignationManager), nameof(DesignationManager.RemoveDesignation))]
    static class Complete
    {
        static bool Prefix(DesignationManager __instance, Designation des)
        {
            if (!PlayerRelations.Active || des?.designationManager is not { } owner || owner == __instance ||
                !(BuildingOrder(des.def) || FloorOrder(des.def))) return true;
            if (AlliedStorage.Current(__instance.map) is { } data &&
                data.allies.Any(ally => ally.designationManager == owner)) owner.RemoveDesignation(des);
            return false;
        }
    }

    [HarmonyPatch(typeof(RepairUtility), nameof(RepairUtility.PawnCanRepairNow))]
    static class RepairList
    {
        static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
        {
            var faction = AccessTools.PropertyGetter(typeof(Thing), nameof(Thing.Faction));
            foreach (var code in instructions)
            {
                if (!code.Calls(faction)) yield return code;
                else
                {
                    yield return new CodeInstruction(OpCodes.Pop).MoveLabelsFrom(code);
                    yield return new CodeInstruction(OpCodes.Ldarg_1);
                    yield return code;
                }
            }
        }
    }

    [HarmonyPatch]
    static class RepairArea
    {
        static IEnumerable<MethodBase> TargetMethods()
        {
            yield return AccessTools.Method(typeof(WorkGiver_Repair), "HasJobOnThing");
            yield return AccessTools.Method(typeof(WorkGiver_FixBrokenDownBuilding), "HasJobOnThing");
        }

        static Area_Home Home(AreaManager areas, Thing building) =>
            PlayerRelations.Allied(Faction.OfPlayer, building.Faction) &&
            building.Map.MpComp().factionData.TryGetValue(building.Faction.loadID, out var owner)
                ? owner.areaManager.Home : areas.Home;

        static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
        {
            var home = AccessTools.PropertyGetter(typeof(AreaManager), nameof(AreaManager.Home));
            foreach (var code in instructions)
            {
                if (!code.Calls(home)) yield return code;
                else
                {
                    yield return new CodeInstruction(OpCodes.Ldarg_2).MoveLabelsFrom(code);
                    yield return CodeInstruction.Call(typeof(RepairArea), nameof(Home));
                }
            }
        }
    }
}
