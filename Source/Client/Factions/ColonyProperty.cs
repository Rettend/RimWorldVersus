using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using Multiplayer.Client.Persistent;
using Multiplayer.Client.Util;
using RimWorld;
using RimWorld.Planet;
using Verse;

namespace Multiplayer.Client.Factions;

static class ColonyProperty
{
    internal static bool Protected(Faction owner, Faction actor) =>
        PlayerRelations.Pair(owner, actor) && !FactionElimination.IsEliminated(owner);

    internal static bool FloorProtected(Map map, IntVec3 cell, bool foundation)
    {
        if (!PlayerRelations.Active || !cell.InBounds(map) || map.MpComp()?.terrainOwnership is not { } ledger)
            return false;
        int index = map.cellIndices.CellToIndex(cell);
        int id = foundation ? ledger.Owner(index, TerrainLayer.Foundation, map.terrainGrid.FoundationAt(index))
            : ledger.Owner(index, TerrainLayer.Top, map.terrainGrid.TopTerrainAt(index));
        return id > 0 && id != Faction.OfPlayer.loadID && Protected(Find.FactionManager.GetById(id), Faction.OfPlayer);
    }

    internal static bool BlocksLaunch(Building_GravEngine engine) =>
        PlayerRelations.Active && engine?.Map is { } map && !map.listerThings.AnyThingWithDef(ThingDefOf.GravAnchor) &&
        FactionElimination.OtherColonyNeeds(map, TickPatch.currentExecutingCmdFaction ?? engine.Faction);

    internal static bool Reject()
    {
        if (Multiplayer.InInterface || TickPatch.currentExecutingCmdIssuedBySelf)
            Messages.Message("MpVersusSharedMapInUse".Translate(), MessageTypeDefOf.RejectInput, false);
        return false;
    }
}

[HarmonyPatch]
static class ProtectBuildings
{
    static IEnumerable<MethodBase> TargetMethods()
    {
        yield return AccessTools.Method(typeof(Building), nameof(Building.ClaimableBy));
        yield return AccessTools.Method(typeof(Building), nameof(Building.DeconstructibleBy));
    }

    static bool Prefix(Building __instance, Faction __0, ref AcceptanceReport __result)
    {
        if (!ColonyProperty.Protected(__instance.Faction, __0)) return true;
        __result = false;
        return false;
    }
}

[HarmonyPatch]
static class ProtectBuildingOrders
{
    static IEnumerable<MethodBase> TargetMethods()
    {
        yield return AccessTools.Method(typeof(Designator_Claim), nameof(Designator.DesignateThing));
        yield return AccessTools.Method(typeof(Designator_Deconstruct), nameof(Designator.DesignateThing));
    }

    static bool Prefix(Thing t) => !PlayerRelations.Active ||
        t != null && !ColonyProperty.Protected(t.GetInnerIfMinified().Faction, Faction.OfPlayer);
}

[HarmonyPatch]
static class ProtectFloors
{
    static IEnumerable<MethodBase> TargetMethods()
    {
        yield return AccessTools.Method(typeof(Designator_RemoveFloor), nameof(Designator.CanDesignateCell));
        yield return AccessTools.Method(typeof(Designator_RemoveFoundation), nameof(Designator.CanDesignateCell));
    }

    static bool Prefix(Designator __instance, IntVec3 __0, ref AcceptanceReport __result)
    {
        if (!ColonyProperty.FloorProtected(__instance.Map, __0, __instance is Designator_RemoveFoundation)) return true;
        __result = false;
        return false;
    }
}

[HarmonyPatch]
static class ProtectFloorOrders
{
    static IEnumerable<MethodBase> TargetMethods()
    {
        yield return AccessTools.Method(typeof(Designator_RemoveFloor), nameof(Designator.DesignateSingleCell));
        yield return AccessTools.Method(typeof(Designator_RemoveFoundation), nameof(Designator.DesignateSingleCell));
    }

    static bool Prefix(Designator __instance, IntVec3 __0) =>
        !ColonyProperty.FloorProtected(__instance.Map, __0, __instance is Designator_RemoveFoundation);
}

[HarmonyPatch(typeof(SettlementAbandonUtility), nameof(SettlementAbandonUtility.TryAbandonViaInterface))]
static class ProtectSettlement
{
    static bool Prefix(MapParent settlement) =>
        !FactionElimination.OtherColonyNeeds(settlement?.Map, Faction.OfPlayer) || ColonyProperty.Reject();
}

[HarmonyPatch(typeof(Building_GravEngine), nameof(Building_GravEngine.CanLaunch))]
static class SharedLaunchCheck
{
    static void Postfix(Building_GravEngine __instance, ref AcceptanceReport __result)
    {
        if (ColonyProperty.BlocksLaunch(__instance))
            __result = "MpVersusSharedMapInUse".Translate();
    }
}

[HarmonyPatch]
static class SharedLaunchConfirmation
{
    static FieldInfo outer;
    static FieldInfo console;

    static MethodBase TargetMethod()
    {
        var confirm = MpMethodUtil.GetLambda(typeof(CompPilotConsole),
            nameof(CompPilotConsole.StartChoosingDestination_NewTemp), lambdaOrdinal: 5);
        outer = AccessTools.Field(confirm.DeclaringType, "CS$<>8__locals1");
        console = AccessTools.Field(outer.FieldType, "<>4__this");
        return confirm;
    }

    static bool Prefix(object __instance)
    {
        if (!PlayerRelations.Active || !Multiplayer.ExecutingCmds) return true;
        var engine = ((CompPilotConsole)console.GetValue(outer.GetValue(__instance))).engine;
        if (!ColonyProperty.BlocksLaunch(engine)) return true;

        GravshipTravelUtils.CloseSessionAt(engine.Map.Tile);
        Find.World.renderer.wantedMode = WorldRenderMode.None;
        Find.TilePicker.StopTargetingInt();
        return ColonyProperty.Reject();
    }
}

[HarmonyPatch(typeof(WorldComponent_GravshipController), nameof(WorldComponent_GravshipController.InitiateTakeoff))]
static class SharedTakeoffCheck
{
    static bool Prefix(Building_GravEngine engine) => !ColonyProperty.BlocksLaunch(engine) || ColonyProperty.Reject();
}