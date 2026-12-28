using System.Collections.Generic;
using HarmonyLib;
using RimWorld;
using Verse;

namespace Multiplayer.Client.Factions;

[HarmonyPatch(typeof(Designator_ZoneAdd), nameof(Designator_ZoneAdd.CanDesignateCell))]
static class ForeignZonePlacement
{
    internal static bool Occupied(Map map, IntVec3 cell)
    {
        if (map.MpComp() is not { } comp) return false;
        var factions = Find.FactionManager.AllFactionsListForReading;
        for (int i = 0; i < factions.Count; i++)
        {
            var owner = factions[i];
            if (owner == Faction.OfPlayer || !comp.factionData.TryGetValue(owner.loadID, out var data)) continue;
            // Hidden is a local display preference and can differ during command replay.
            if (data.zoneManager.ZoneAt(cell) != null && ColonyMapView.Access(Faction.OfPlayer, owner) != ColonyView.Hidden)
                return true;
        }
        return false;
    }

    static void Postfix(Designator_ZoneAdd __instance, IntVec3 c, ref AcceptanceReport __result)
    {
        if (__result.Accepted && PlayerRelations.Active && Occupied(__instance.Map, c)) __result = false;
    }
}

[HarmonyPatch(typeof(Designator_ZoneAdd), nameof(Designator_ZoneAdd.SelectedUpdate))]
static class DeselectForeignZone
{
    static void Prefix()
    {
        if (ForeignZones.Foreign(Find.Selector.SelectedZone)) Find.Selector.ClearSelection();
    }
}

// Recheck queued drags against the command faction after earlier commands have run.
[HarmonyPatch(typeof(Designator_ZoneAdd), nameof(Designator_ZoneAdd.DesignateMultiCell))]
static class RecheckZonePlacement
{
    static bool Prefix(Designator_ZoneAdd __instance, ref IEnumerable<IntVec3> cells)
    {
        if (!PlayerRelations.Active || Multiplayer.InInterface) return true;
        if (ForeignZones.Foreign(Find.Selector.SelectedZone)) return false;
        var free = new List<IntVec3>();
        foreach (var cell in cells)
            if (cell.InBounds(__instance.Map) && !ForeignZonePlacement.Occupied(__instance.Map, cell))
                free.Add(cell);
        cells = free;
        return free.Count != 0;
    }
}
