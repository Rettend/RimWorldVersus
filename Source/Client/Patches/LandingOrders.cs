using System.Collections.Generic;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using Verse;

namespace Multiplayer.Client.Patches;

[HarmonyPatch(typeof(WorldComponent_GravshipController), nameof(WorldComponent_GravshipController.WorldComponentOnGUI))]
static class LandingOrders
{
    internal static bool Owned(GravshipLandingMarker marker, Faction actor) =>
        marker?.gravship is { } ship && (!Factions.PlayerRelations.Active ||
            actor != null && (ship.Engine?.Faction ?? ship.Faction) == actor);

    static bool Prefix(WorldComponent_GravshipController __instance) =>
        Multiplayer.Client == null || Owned(__instance.landingMarker, Multiplayer.RealPlayerFaction);

    static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
    {
        var field = AccessTools.Field(typeof(WorldComponent_GravshipController), "landingMarker");
        foreach (var code in instructions)
            yield return code.StoresField(field)
                ? CodeInstruction.Call(typeof(LandingOrders), nameof(ClearAfterConfirmation)).MoveLabelsFrom(code)
                : code;
    }

    static void ClearAfterConfirmation(WorldComponent_GravshipController controller, GravshipLandingMarker value)
    {
        if (Multiplayer.Client == null) controller.landingMarker = value;
    }

    [MpPrefix(typeof(DesignatorManager), nameof(DesignatorManager.Select))]
    static bool Select(Designator des) => Multiplayer.Client == null || des is not Designator_MoveGravship ||
        Owned(Find.GravshipController.landingMarker, Multiplayer.RealPlayerFaction);

    [MpPostfix(typeof(Designator_MoveGravship), nameof(Designator_MoveGravship.Selected))]
    static void Preview(Designator_MoveGravship __instance)
    {
        if (Multiplayer.Client == null) return;
        var marker = Find.GravshipController.landingMarker;
        __instance.marker = PreviewMarker(marker, marker.GravshipRotation);
    }

    static GravshipLandingMarker PreviewMarker(GravshipLandingMarker marker, Rot4 rotation)
    {
        var ship = marker.gravship;
        // Only source geometry is shared. Rotation and rotated placement caches belong to the preview.
        var preview = new GravshipLandingMarker
        {
            thingIDNumber = marker.thingIDNumber,
            gravship = new Gravship
            {
                rotation = rotation, bounds = ship.bounds, foundations = ship.foundations,
                thrusters = ship.thrusters, exteriorDoors = ship.exteriorDoors
            }
        };
        preview.CacheCells();
        return preview;
    }

    internal static bool Placeable(Designator_MoveGravship move, Map map, IntVec3 cell)
    {
        if (map != Find.CurrentMap || move.map != map || !cell.InBounds(map) ||
            move.marker.Spawned && move.marker.Map != map) return false;
        var marker = move.marker;
        try
        {
            move.marker = PreviewMarker(marker, move.deselectedRotation);
            return move.CanDesignateCell(cell);
        }
        finally { move.marker = marker; }
    }

    [MpPrefix(typeof(WorldComponent_GravshipController), nameof(WorldComponent_GravshipController.MoveDesignator))]
    static bool KeepPreview(WorldComponent_GravshipController __instance, ref Designator_MoveGravship __result)
    {
        if (Multiplayer.Client == null || __instance.moveDesignator is not { } current ||
            current != Find.DesignatorManager.SelectedDesignator ||
            current.marker?.thingIDNumber != __instance.landingMarker?.thingIDNumber) return true;
        __result = current;
        return false;
    }

    internal static Designator_MoveGravship ReadPlacement(int id, Rot4 rotation)
    {
        var controller = Find.GravshipController;
        var marker = controller?.landingMarker;
        if (marker == null || marker.thingIDNumber != id || !rotation.IsValid ||
            !Owned(marker, TickPatch.currentExecutingCmdFaction)) return null;
        var map = controller.landingMap ?? marker.Map;
        if (map == null) return null;
        return new Designator_MoveGravship(map, marker) { deselectedRotation = rotation };
    }
}
