using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using Verse;

namespace Multiplayer.Client.Factions;

internal sealed class GravshipFloors : IExposable
{
    static readonly ConditionalWeakTable<Gravship, GravshipFloors> ships = new();
    List<Layer> layers = new();

    sealed class Layer : IExposable
    {
        internal IntVec3 local;
        internal TerrainDef terrain;
        internal int owner;

        public void ExposeData()
        {
            Scribe_Values.Look(ref local, "local");
            Scribe_Defs.Look(ref terrain, "terrain");
            Scribe_Values.Look(ref owner, "owner");
        }
    }

    public void ExposeData() => Scribe_Collections.Look(ref layers, "layers", LookMode.Deep);

    [HarmonyPatch(typeof(Gravship), "CopyCellContents")]
    internal static class Takeoff
    {
        internal static void Postfix(Gravship __instance, Map oldMap, IntVec3 origin, HashSet<IntVec3> engineFloors)
        {
            if (NativeFloorWealth.MapComp(oldMap)?.terrainOwnership is not { Count: > 0 } ledger) return;
            var grid = oldMap.terrainGrid;
            foreach (var cell in engineFloors.OrderBy(c => oldMap.cellIndices.CellToIndex(c)))
            {
                int index = oldMap.cellIndices.CellToIndex(cell);
                Save(grid.FoundationAt(index), TerrainLayer.Foundation);
                if (grid.TerrainAt(index) is { isFoundation: false, temporary: false } top)
                    Save(top, TerrainLayer.Top);

                void Save(TerrainDef terrain, TerrainLayer layer)
                {
                    int owner = ledger.Owner(index, layer, terrain);
                    if (owner > 0)
                        ships.GetOrCreateValue(__instance).layers.Add(new Layer { local = cell - origin, terrain = terrain, owner = owner });
                }
            }
        }
    }

    [HarmonyPatch(typeof(Gravship), nameof(Gravship.ExposeData))]
    internal static class Persist
    {
        internal static void Postfix(Gravship __instance)
        {
            if (!ships.TryGetValue(__instance, out var data) && Scribe.mode == LoadSaveMode.Saving) return;
            Scribe_Deep.Look(ref data, "mpFloorOwners");
            if (Scribe.mode == LoadSaveMode.LoadingVars && data?.layers?.Count > 0) ships.Add(__instance, data);
        }
    }

    [HarmonyPatch(typeof(GravshipPlacementUtility), "SpawnTerrain", typeof(Gravship), typeof(Map), typeof(IntVec3))]
    internal static class Landing
    {
        internal static void Postfix(Gravship gravship, Map map, IntVec3 root)
        {
            if (!ships.TryGetValue(gravship, out var data) || NativeFloorWealth.MapComp(map) is not { } comp) return;
            foreach (var entry in data.layers)
            {
                var cell = root + PrefabUtility.GetAdjustedLocalPosition(entry.local, gravship.Rotation);
                if (entry.terrain == null || !cell.InBounds(map)) continue;
                int index = map.cellIndices.CellToIndex(cell);
                bool foundation = entry.terrain.isFoundation;
                var grid = foundation ? map.terrainGrid.foundationGrid : map.terrainGrid.topGrid;
                if (grid[index] != entry.terrain) continue;
                comp.terrainOwnership ??= new TerrainOwnership();
                comp.terrainOwnership.Set(index, foundation ? TerrainLayer.Foundation : TerrainLayer.Top, entry.terrain, entry.owner);
                NativeFloorWealth.retainedOwnership = true;
            }
        }
    }
}
