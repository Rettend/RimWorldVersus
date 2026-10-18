using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using RimWorld;
using Verse;

namespace Multiplayer.Client.Factions;

[HarmonyPatch]
internal static class NativeDestroyedFloorOwner
{
    internal readonly struct Context
    {
        internal readonly Map map;
        internal readonly TerrainDef terrain;
        internal readonly IntVec3 cell;
        internal readonly int owner;

        internal Context(Map map, IntVec3 cell, TerrainDef terrain, int owner)
        {
            this.map = map;
            this.cell = cell;
            this.terrain = terrain;
            this.owner = owner;
        }
    }

    [ThreadStatic] internal static Context current;

    internal static IEnumerable<MethodBase> TargetMethods()
    {
        yield return AccessTools.Method(typeof(TerrainGrid), nameof(TerrainGrid.Notify_TerrainDestroyed));
        yield return AccessTools.Method(typeof(TerrainGrid), nameof(TerrainGrid.Notify_FoundationDestroyed));
    }

    internal static void Prefix(TerrainGrid __instance, IntVec3 c, MethodBase __originalMethod, out Context __state)
    {
        __state = current;
        current = default;
        if (!NativeFloorWealth.hasTerrainWealth || !NativeFloorWealth.retainedOwnership ||
            NativeFloorWealth.MapComp(__instance.map)?.terrainOwnership is not { } ledger)
            return;

        int index = __instance.map.cellIndices.CellToIndex(c);
        bool foundation = __originalMethod.Name == nameof(TerrainGrid.Notify_FoundationDestroyed);
        var terrain = foundation ? __instance.foundationGrid[index] : __instance.TerrainAt(index);
        var layer = foundation ? TerrainLayer.Foundation : TerrainLayer.Top;
        int owner = terrain?.temporary == true ? 0 : ledger.Owner(index, layer, terrain);
        current = new(__instance.map, c, terrain, owner);
    }

    internal static void Finalizer(Context __state) => current = __state;
}

[HarmonyPatch(typeof(ThingUtility), nameof(ThingUtility.CheckAutoRebuildTerrainOnDestroyed))]
internal static class NativeFloorAutoRebuild
{
    internal static bool Prefix(TerrainDef terrainDef, IntVec3 pos, Map map, out IDisposable __state)
    {
        __state = null;
        var source = NativeDestroyedFloorOwner.current;
        if (!NativeFloorWealth.hasTerrainWealth || source.owner <= 0 || source.map != map ||
            source.cell != pos || source.terrain != terrainDef || NativeFloorWealth.MapComp(map) is not { } comp)
            return true;

        var faction = Find.FactionManager.GetById(source.owner);
        if (faction?.IsPlayer != true || !comp.factionData.ContainsKey(faction.loadID))
            return false;
        __state = new RebuildScope(map, faction);
        return true;
    }

    internal static void Finalizer(IDisposable __state) => __state?.Dispose();

    private sealed class RebuildScope : IDisposable
    {
        private readonly IDisposable managers;
        private bool disposed;

        internal RebuildScope(Map map, Faction faction)
        {
            FactionExtensions.PushFaction(null, faction, force: true);
            try { managers = NativeMapIncidentState.EnterMapManagers(map, faction); }
            catch
            {
                FactionExtensions.PopFaction();
                throw;
            }
        }

        public void Dispose()
        {
            if (disposed)
                return;
            disposed = true;
            try { managers?.Dispose(); }
            finally { FactionExtensions.PopFaction(); }
        }
    }
}

[HarmonyPatch(typeof(TerrainGrid), nameof(TerrainGrid.RemoveGravshipTerrainUnsafe))]
internal static class NativeGravshipFloorRemoval
{
    internal readonly struct Context
    {
        internal readonly TerrainGrid grid;
        internal readonly int index;
        internal readonly TerrainDef terrain;
        internal readonly int owner;

        internal Context(TerrainGrid grid, int index, TerrainDef terrain, int owner)
        {
            this.grid = grid;
            this.index = index;
            this.terrain = terrain;
            this.owner = owner;
        }
    }

    [ThreadStatic] private static Context current;

    internal static void Prefix(TerrainGrid __instance, int index, out Context __state)
    {
        __state = current;
        current = default;
        if (!NativeFloorWealth.retainedOwnership ||
            NativeFloorWealth.MapComp(__instance.map)?.terrainOwnership is not { } ledger)
            return;

        bool under = __instance.underGrid[index] != null;
        var terrain = under ? __instance.underGrid[index] : __instance.topGrid[index];
        current = new(__instance, index, terrain, ledger.Owner(index, under ? TerrainLayer.Under : TerrainLayer.Top, terrain));
    }

    internal static void Finalizer(Context __state) => current = __state;

    internal static void Store(object[] array, int index, object value, TerrainGrid grid)
    {
        // Native clears underGrid before restoring its saved terrain into topGrid.
        // Keep that source ownership; departing layers themselves are removed.
        if (array == grid.topGrid && current.grid == grid && current.index == index && current.terrain == value)
        {
            array[index] = value;
            NativeFloorWealth.MapComp(grid.map)?.terrainOwnership?.Set(index, TerrainLayer.Top, (TerrainDef)value, current.owner);
        }
        else
            NativeFloorWealth.Store(array, index, value, grid, movingLayer: false);
    }
}
