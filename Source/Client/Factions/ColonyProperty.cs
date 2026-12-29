using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using Multiplayer.Client.Persistent;
using Multiplayer.Client.Util;
using RimWorld;
using RimWorld.Planet;
using Verse;

namespace Multiplayer.Client.Factions;

static partial class ColonyProperty
{
    internal static bool Protected(Faction owner, Faction actor) =>
        PlayerRelations.Pair(owner, actor) && BuildingAccess.Living(owner);

    internal static bool BuildingProtected(Thing thing, Faction actor, bool claim = false)
    {
        if (!PlayerRelations.Active) return false;
        var inner = thing.GetInnerIfMinified();
        return Protected(inner is Building_GravEngine engine ? ColonyGravEngine.Owner(engine) : inner?.Faction, actor)
            && (claim || !BuildingAccess.Shared(inner, actor));
    }

    internal static string LaunchBlock(Building_GravEngine engine)
    {
        if (!PlayerRelations.Active || engine?.Map is not { } map) return null;
        if (!map.listerThings.AnyThingWithDef(ThingDefOf.GravAnchor) &&
            FactionElimination.OtherColonyNeeds(map, TickPatch.currentExecutingCmdFaction ?? engine.Faction))
            return "MpVersusSharedMapInUse";
        return OtherShipTravelling(map) ? "MpVersusGravshipTravelling" : null;
    }

    // The game tracks a single travelling ship, so a second one would replace it.
    static bool OtherShipTravelling(Map map) =>
        WorldComponent_GravshipController.CutsceneInProgress ||
        Find.GravshipController?.landingMarker != null ||
        Find.WorldObjects.AllWorldObjects.Any(o => o is Gravship) ||
        Multiplayer.game.mapComps.Any(comp => comp.map != map && comp.sessionManager.AllSessions.Any(s => s is GravshipTravelSession));

    internal static bool Reject(string reason = "MpVersusSharedMapInUse")
    {
        if (Multiplayer.InInterface || TickPatch.currentExecutingCmdIssuedBySelf)
            Messages.Message(reason.Translate(), MessageTypeDefOf.RejectInput, false);
        return false;
    }
}

[HarmonyPatch(typeof(Building), nameof(Building.DeconstructibleBy))]
static class ProtectBuildings
{
    static bool Prefix(Building __instance, ref Faction __0, ref AcceptanceReport __result)
    {
        if (BuildingAccess.Shared(__instance, __0)) __0 = __instance.Faction;
        if (!ColonyProperty.BuildingProtected(__instance, __0)) return true;
        __result = false;
        return false;
    }
}

[HarmonyPatch(typeof(Building), nameof(Building.ClaimableBy))]
static class ProtectClaims
{
    static bool Prefix(Building __instance, Faction __0, ref AcceptanceReport __result)
    {
        if (!ColonyProperty.BuildingProtected(__instance, __0, claim: true)) return true;
        __result = false;
        return false;
    }
}

[HarmonyPatch(typeof(Designator_Claim), nameof(Designator.DesignateThing))]
static class ProtectClaimOrders
{
    static bool Prefix(Thing t) => !PlayerRelations.Active || t != null &&
        !ColonyProperty.BuildingProtected(t, TickPatch.currentExecutingCmdFaction ?? Faction.OfPlayer, claim: true);
}

[HarmonyPatch]
static class ProtectBuildingOrders
{
    static IEnumerable<MethodBase> TargetMethods()
    {
        yield return AccessTools.Method(typeof(Designator_Deconstruct), nameof(Designator.DesignateThing));
        yield return AccessTools.Method(typeof(Designator_Uninstall), nameof(Designator.CanDesignateThing));
        yield return AccessTools.Method(typeof(Designator_Uninstall), nameof(Designator.DesignateThing));
    }

    static bool Prefix(Thing t) => !PlayerRelations.Active ||
        t != null && !ColonyProperty.BuildingProtected(t, TickPatch.currentExecutingCmdFaction ?? Faction.OfPlayer);
}

[HarmonyPatch]
static class ProtectFloors
{
    static IEnumerable<MethodBase> TargetMethods()
    {
        yield return AccessTools.Method(typeof(Designator_RemoveFloor), nameof(Designator.CanDesignateCell));
        yield return AccessTools.Method(typeof(Designator_RemoveFoundation), nameof(Designator.CanDesignateCell));
        yield return AccessTools.Method(typeof(Designator_PaintFloor), nameof(Designator.CanDesignateCell));
        yield return AccessTools.Method(typeof(Designator_RemovePaint), nameof(Designator.CanDesignateCell));
        yield return AccessTools.Method(typeof(Designator_RemoveFloorPaint), nameof(Designator.CanDesignateCell));
    }

    static bool Prefix(Designator __instance, IntVec3 __0, ref AcceptanceReport __result)
    {
        if (ColonyProperty.MayDesignateFloor(__instance, __instance.Map, __0)) return true;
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
        yield return AccessTools.Method(typeof(Designator_PaintFloor), nameof(Designator.DesignateSingleCell));
        yield return AccessTools.Method(typeof(Designator_RemovePaint), nameof(Designator.DesignateSingleCell));
        yield return AccessTools.Method(typeof(Designator_RemoveFloorPaint), nameof(Designator.DesignateSingleCell));
    }

    static bool Prefix(Designator __instance, IntVec3 __0) =>
        ColonyProperty.MayDesignateFloor(__instance, __instance.Map, __0);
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
        if (ColonyProperty.LaunchBlock(__instance) is { } reason)
            __result = reason.Translate();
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
        if (ColonyProperty.LaunchBlock(engine) is not { } reason) return true;

        GravshipTravelUtils.CloseSessionAt(engine.Map.Tile);
        Find.World.renderer.wantedMode = WorldRenderMode.None;
        Find.TilePicker.StopTargetingInt();
        return ColonyProperty.Reject(reason);
    }
}

[HarmonyPatch(typeof(WorldComponent_GravshipController), nameof(WorldComponent_GravshipController.InitiateTakeoff))]
static class SharedTakeoffCheck
{
    static bool Prefix(Building_GravEngine engine) =>
        ColonyProperty.LaunchBlock(engine) is not { } reason || ColonyProperty.Reject(reason);
}

[HarmonyPatch(typeof(RitualOutcomeEffectWorker_GravshipLaunch), nameof(RitualOutcomeEffectWorker_GravshipLaunch.Apply))]
static class SharedLaunchRitualCheck
{
    static bool Prefix(float progress, LordJob_Ritual jobRitual)
    {
        if (progress < 1f || jobRitual.selectedTarget.Thing?.TryGetComp<CompPilotConsole>()?.engine is not { } engine ||
            ColonyProperty.LaunchBlock(engine) is not { } reason) return true;
        if (engine.Faction == Multiplayer.RealPlayerFaction)
            Messages.Message(reason.Translate(), MessageTypeDefOf.RejectInput, false);
        return false;
    }
}