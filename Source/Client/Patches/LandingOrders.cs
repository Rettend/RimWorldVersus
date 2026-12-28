using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using Multiplayer.Common;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;

namespace Multiplayer.Client.Patches;

[HarmonyPatch(typeof(WorldComponent_GravshipController), nameof(WorldComponent_GravshipController.WorldComponentOnGUI))]
static class LandingOrders
{
    internal static bool Owned(GravshipLandingMarker marker, Faction actor) =>
        marker?.gravship != null && (!Factions.PlayerRelations.Active ||
            actor != null && Owner(marker) == actor);

    static bool Prefix(WorldComponent_GravshipController __instance)
    {
        if (Multiplayer.Client == null || Owned(__instance.landingMarker, Multiplayer.RealPlayerFaction)) return true;

        var marker = __instance.landingMarker;
        var map = __instance.landingMap;
        if (Multiplayer.LocalServer == null || map == null || !CanRecover(marker) ||
            Find.ScreenshotModeHandler.Active || !WorldRendererUtility.DrawingMap) return false;

        var rect = new Rect(UI.screenWidth / 2f - 110f, UI.screenHeight - 220f, 220f, 70f);
        Widgets.DrawWindowBackground(rect);
        var button = rect.ContractedBy(10f);
        if (Widgets.ButtonText(button, "AbortLandGravship".Translate()))
            Find.WindowStack.Add(Dialog_MessageBox.CreateConfirmation("AbortLandConfirmation".Translate(),
                () => RequestAbort(__instance, marker, map)));
        TooltipHandler.TipRegion(button, "AbortLandGravshipDesc".Translate());
        return false;
    }

    static Faction Owner(GravshipLandingMarker marker) => marker?.gravship is { } ship ? ship.Engine?.Faction ?? ship.Faction : null;

    static bool CanRecover(GravshipLandingMarker marker)
    {
        var owner = Owner(marker);
        return Factions.PlayerRelations.Active && Factions.PlayerRelations.Player(owner) &&
            !Multiplayer.session.players.Any(p => !p.IsArbiter && p.factionId == owner.loadID);
    }

    static void RequestAbort(WorldComponent_GravshipController controller, GravshipLandingMarker marker, Map map)
    {
        var server = Multiplayer.LocalServer;
        if (server == null || !Multiplayer.ShouldSync || Multiplayer.GhostMode || controller != Find.GravshipController ||
            controller.landingMarker != marker || controller.landingMap != map || !CanRecover(marker)) return;

        int factionId = Owner(marker).loadID;
        int mapId = map.uniqueID;
        var data = AbortCommand(controller);
        // Only the server can issue the normal abort on behalf of an absent colony.
        server.Enqueue(() => server.commands.AbortLandingIfVacant(factionId, mapId, data));
    }

    static byte[] AbortCommand(WorldComponent_GravshipController controller)
    {
        var abort = Sync.handlers.OfType<SyncMethod>().Single(h => h.method.DeclaringType == typeof(WorldComponent_GravshipController)
            && h.method.Name == nameof(WorldComponent_GravshipController.AbortLanding));
        var writer = new ByteWriter();
        writer.WriteInt32(abort.syncId);
        SyncSerialization.WriteSync(writer, controller);
        return writer.ToArray();
    }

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
