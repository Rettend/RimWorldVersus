using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using HarmonyLib;
using RimWorld;
using Verse;

namespace Multiplayer.Client.Factions;

// Optional, reflection-only compatibility with Visible Wealth 1.1.3. Replacing
// its cache input leaves its readonly quantity/value and raid-point factor native.
[HarmonyPatch]
internal static class VisibleWealthOwnedFloors
{
    private static MethodInfo target;
    private static FieldInfo terrainCache;

    private static readonly AccessTools.FieldRef<TerrainOwnership, SortedDictionary<int, TerrainOwnership.Entry>> Cells =
        AccessTools.FieldRefAccess<TerrainOwnership, SortedDictionary<int, TerrainOwnership.Entry>>("cells");

    private sealed class CacheOwner
    {
        internal int factionId;
        internal TerrainOwnership ledger;
        internal float[] values;
    }

    private static readonly ConditionalWeakTable<List<TerrainDef>, CacheOwner> Owners = new();

    private static bool Prepare()
    {
        var floor = AccessTools.TypeByName("VisibleWealth.WealthNode_Floor");
        var node = AccessTools.TypeByName("VisibleWealth.WealthNode");
        if (floor == null || node == null || floor.BaseType != node ||
            floor.Assembly.GetName().Name != "VisibleWealth" ||
            floor.Assembly.GetName().Version != new Version(1, 0, 0, 0))
            return false;

        target = AccessTools.DeclaredMethod(floor, "GetTerrainCache", new[] { typeof(Map) });
        terrainCache = AccessTools.DeclaredField(floor, "TerrainCache");
        var constructor = AccessTools.Constructor(floor, new[] { node, typeof(Map), typeof(int), typeof(TerrainDef) });
        var quantity = AccessTools.DeclaredField(floor, "quantity");
        var value = AccessTools.DeclaredField(floor, "value");
        if (target == null || !target.IsStatic || target.ReturnType != typeof(List<TerrainDef>) ||
            terrainCache == null || !terrainCache.IsStatic || terrainCache.FieldType != typeof(Dictionary<Map, List<TerrainDef>>) ||
            constructor == null || quantity?.FieldType != typeof(int) || !quantity.IsInitOnly ||
            value?.FieldType != typeof(float) || !value.IsInitOnly)
            return false;

        // Do not silently patch a different floor-node implementation which no
        // longer derives both readonly totals from this cache and native prices.
        var instructions = PatchProcessor.GetOriginalInstructions(constructor);
        return instructions.Any(i => i.Calls(target)) && instructions.Any(i => i.StoresField(quantity)) &&
            instructions.Any(i => i.StoresField(value)) && instructions.Any(i => i.LoadsConstant("cachedTerrainMarketValue"));
    }

    private static MethodBase TargetMethod() => target;

    private static bool Prefix(Map map, ref List<TerrainDef> __result)
    {
        var comp = NativeFloorWealth.MapComp(map);
        if (comp == null)
            return true;

        int factionId = Multiplayer.RealPlayerFaction?.loadID ?? 0;
        var ledger = comp.terrainOwnership;
        var values = WealthWatcher.cachedTerrainMarketValue;
        var cache = (Dictionary<Map, List<TerrainDef>>)terrainCache.GetValue(null);
        if (cache.TryGetValue(map, out var cached) && cached != null && Owners.TryGetValue(cached, out var owner) &&
            owner.factionId == factionId && owner.ledger == ledger && owner.values == values)
        {
            __result = cached;
            return false;
        }

        // Visible Wealth clears TerrainCache whenever it rebuilds the chart.
        // Associate attribution with that list, not a long-lived map-only cache,
        // so refreshes and viewer changes cannot reuse another faction's floors.
        __result = OwnedTerrains(map, ledger, factionId, values);
        cache[map] = __result;
        Owners.Add(__result, new CacheOwner { factionId = factionId, ledger = ledger, values = values });
        return false;
    }

    private static List<TerrainDef> OwnedTerrains(Map map, TerrainOwnership ledger, int factionId, float[] values)
    {
        var result = new List<TerrainDef>();
        if (!NativeFloorWealth.hasTerrainWealth) return result;
        var fog = map.fogGrid.FogGrid_Unsafe;
        if (ledger == null || factionId <= 0 || values == null || !fog.IsCreated)
            return result;

        // Walk only attributed entries, once per chart/map/viewer. Match native
        // wealth: visible top plus all foundations, never under or GetTerrain's
        // composed result. Matching the actual layer also ignores stale records.
        foreach (var pair in Cells(ledger))
        {
            var entry = pair.Value;
            if (entry?.terrain == null || entry.factionId != factionId || values[entry.terrain.index] == 0f)
                continue;

            var layer = (TerrainLayer)(pair.Key % 3);
            var grid = layer == TerrainLayer.Top ? map.terrainGrid.topGrid :
                layer == TerrainLayer.Foundation ? map.terrainGrid.foundationGrid : null;
            int cell = pair.Key / 3;
            if (grid == null || cell < 0 || cell >= grid.Length || grid[cell] != entry.terrain ||
                (layer == TerrainLayer.Top && fog.IsSet(cell)))
                continue;

            result.Add(entry.terrain);
        }
        return result;
    }
}
