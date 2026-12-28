using System.Linq;
using RimWorld;
using Verse;

namespace Multiplayer.Client.Factions;

internal static class ColonyExostrider
{
    const int Clear = 6;
    const int BuildingDistance = 25;

    // The wreck leads to a colony's first mechlink, and the map is only generated with one.
    internal static void Place(Map map)
    {
        if (!ModsConfig.BiotechActive) return;
        var def = DefDatabase<GenStepDef>.GetNamedSilentFail("AncientExostriderRemains");
        if (def?.genStep is not GenStep_ScatterLayout step ||
            Find.Scenario.AllParts.Any(p => p is ScenPart_DisableMapGen && p.def.genStep == def)) return;

        // The step keeps this flag from whichever map this PC generated last.
        bool fallback = step.useFallback;
        try
        {
            step.useFallback = false;
            if (!TryFind(out var cell))
            {
                step.useFallback = true;
                if (!TryFind(out cell)) return;
            }
            step.ScatterAt(cell, map, default);
        }
        finally { step.useFallback = fallback; }

        bool TryFind(out IntVec3 cell) =>
            CellFinderLoose.TryFindRandomNotEdgeCellWith(5, c => step.CanScatterAt(c, map) && Unused(c, map), map, out cell);
    }

    static bool Unused(IntVec3 center, Map map)
    {
        foreach (var building in map.listerBuildings.allBuildingsColonist)
            if (center.InHorDistOf(building.Position, BuildingDistance)) return false;

        foreach (var cell in CellRect.CenteredOn(center, Clear))
        {
            if (!cell.InBounds(map)) return false;
            foreach (var thing in cell.GetThingList(map))
                if (thing.def.category is ThingCategory.Item or ThingCategory.Pawn or ThingCategory.Building) return false;
            foreach (var colony in map.MpComp().factionData.Values)
                if (colony.zoneManager.ZoneAt(cell) != null || colony.areaManager.Home[cell]) return false;
        }
        return map.reachability.CanReachFactionBase(center, map.ParentFaction);
    }
}
