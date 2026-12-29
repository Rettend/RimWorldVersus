using HarmonyLib;
using RimWorld;
using Verse;

namespace Multiplayer.Client.Factions;

static partial class ColonyProperty
{
    internal static int FloorOwner(Map map, IntVec3 cell, bool foundation)
    {
        if (!cell.InBounds(map) || map.MpComp()?.terrainOwnership is not { } ledger) return 0;
        int index = map.cellIndices.CellToIndex(cell);
        return foundation ? ledger.Owner(index, TerrainLayer.Foundation, map.terrainGrid.FoundationAt(index)) :
            ledger.Owner(index, TerrainLayer.Top, map.terrainGrid.TopTerrainAt(index));
    }

    internal static bool FloorProtected(Map map, IntVec3 cell, bool foundation)
    {
        if (!PlayerRelations.Active) return false;
        int id = FloorOwner(map, cell, foundation);
        return id > 0 && id != Faction.OfPlayer.loadID &&
            Find.FactionManager.GetById(id) is { } owner && Protected(owner, Faction.OfPlayer) &&
            !BuildingAccess.Allies(Faction.OfPlayer, owner);
    }

    internal static bool BlocksFloor(BuildableDef def, IntVec3 cell, Map map) =>
        def is TerrainDef terrain && (FloorProtected(map, cell, false) ||
            terrain.isFoundation && FloorProtected(map, cell, true));
}

[HarmonyPatch(typeof(GenConstruct), nameof(GenConstruct.CanPlaceBlueprintAt_NewTemp))]
static class FloorBlueprints
{
    internal static bool Prefix(BuildableDef entDef, IntVec3 center, Map map, ref AcceptanceReport __result)
    {
        if (!ColonyProperty.BlocksFloor(entDef, center, map)) return true;
        __result = false;
        return false;
    }
}

[HarmonyPatch(typeof(Designator_Build), nameof(Designator_Build.DesignateSingleCell))]
static class FloorBuildOrder
{
    static bool Prefix(Designator_Build __instance, IntVec3 c) => __instance.eyedropMode ||
        !ColonyProperty.BlocksFloor(__instance.entDef, c, __instance.Map);
}
