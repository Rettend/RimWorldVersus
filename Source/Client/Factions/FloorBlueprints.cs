using System.Linq;
using HarmonyLib;
using RimWorld;
using Verse;

namespace Multiplayer.Client.Factions;

static partial class ColonyProperty
{
    internal static int FloorOwner(Map map, IntVec3 cell, bool foundation)
    {
        if (!cell.InBounds(map) || NativeFloorWealth.MapComp(map)?.terrainOwnership is not { } ledger) return 0;
        int index = map.cellIndices.CellToIndex(cell);
        // With no covering layer RemoveTopLayer delegates to RemoveFoundation.
        foundation |= map.terrainGrid.underGrid[index] == null && map.terrainGrid.foundationGrid[index] != null;
        return foundation ? ledger.Owner(index, TerrainLayer.Foundation, map.terrainGrid.FoundationAt(index)) :
            ledger.Owner(index, TerrainLayer.Top, map.terrainGrid.TopTerrainAt(index));
    }

    internal static bool MayDesignateFloor(Designator tool, Map map, IntVec3 cell)
    {
        if (tool is Designator_PaintFloor { eyedropMode: true } ||
            !FloorProtected(map, cell, tool is Designator_RemoveFoundation)) return true;
        // Remove paint targets the first eligible building before falling back to the floor.
        return tool is Designator_RemovePaint && cell.GetThingList(map).Any(t => tool.CanDesignateThing(t));
    }

    internal static bool FloorProtected(Map map, IntVec3 cell, bool foundation) =>
        PlayerRelations.Active && ProtectedFrom(map, cell, foundation, Faction.OfPlayer);

    internal static bool ProtectedFrom(Map map, IntVec3 cell, bool foundation, Faction actor)
    {
        // Removing a foundation can issue a separate job to strip the floor first.
        return Blocked(FloorOwner(map, cell, false)) || foundation && Blocked(FloorOwner(map, cell, true));

        bool Blocked(int id) => id > 0 && id != actor.loadID && Find.FactionManager.GetById(id) is { } owner &&
            Protected(owner, actor) && !BuildingAccess.Allies(actor, owner);
    }

    internal static bool BlocksFloor(BuildableDef def, IntVec3 cell, Map map) =>
        def is TerrainDef terrain && FloorProtected(map, cell, terrain.isFoundation);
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
