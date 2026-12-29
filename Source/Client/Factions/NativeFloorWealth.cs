using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using Multiplayer.Client.Patches;
using RimWorld;
using Verse;

namespace Multiplayer.Client.Factions;

internal static class NativeFloorWealth
{
    // ResetStaticData runs once per loaded def set. Do not key this optimization
    // on a mod ID: another mod may add a genuinely valuable terrain afterwards.
    internal static bool hasTerrainWealth = true;
    internal static bool retainedOwnership;

    internal static void ResetSession()
    {
        retainedOwnership = false;
        construction = null;
        wealth = default;
    }

    internal static MultiplayerMapComp MapComp(Map map, bool terrainWrite = false)
    {
        if (Multiplayer.Client == null || Multiplayer.game?.gameComp?.multifaction != true || map == null)
            return null;
        var game = Multiplayer.game;
        var comps = game.mapComps;
        // Only remember a slot. Always validate it against the current list, including after rollback.
        if (terrainWrite && game.terrainWriteIndex < comps.Count && comps[game.terrainWriteIndex].map == map)
            return comps[game.terrainWriteIndex];
        for (int i = 0; i < comps.Count; i++)
            if (comps[i].map == map)
            {
                if (terrainWrite) game.terrainWriteIndex = i;
                return comps[i];
            }
        return null;
    }

    internal static void UpdateValues(float[] values)
    {
        hasTerrainWealth = values == null || Array.Exists(values, value => value != 0f);
    }

    [ThreadStatic] private static ConstructionScope construction;

    internal sealed class ConstructionScope : IDisposable
    {
        private readonly ConstructionScope previous;
        private readonly Map map;
        private readonly int cell;
        private readonly TerrainDef terrain;
        private readonly int factionId;
        private bool consumed;
        private bool disposed;

        internal ConstructionScope(Map map, int cell, TerrainDef terrain, int factionId)
        {
            previous = construction;
            this.map = map;
            this.cell = cell;
            this.terrain = terrain;
            this.factionId = factionId;
            construction = this;
        }

        internal int Consume(Map target, int index, TerrainDef value)
        {
            if (consumed || map != target || cell != index || terrain != value)
                return 0;
            consumed = true;
            return factionId;
        }

        public void Dispose()
        {
            if (disposed)
                return;
            disposed = true;
            construction = previous;
        }
    }

    internal static IDisposable Construct(Map map, IntVec3 cell, TerrainDef terrain, Faction faction)
    {
        if (terrain == null || terrain.temporary || faction?.IsPlayer != true ||
            MapComp(map) is not { } comp || !comp.factionData.ContainsKey(faction.loadID))
            return null;

        return new ConstructionScope(map, map.cellIndices.CellToIndex(cell), terrain, faction.loadID);
    }

    // Called at the native array store, before terrain-change notifications can
    // re-enter a setter. No whole-cell snapshots or deferred outer writes can
    // overwrite a nested construction's ownership.
    internal static void Store(object[] array, int index, object value, TerrainGrid grid, bool movingLayer)
    {
        if ((!retainedOwnership && construction == null) || array is not TerrainDef[] terrains ||
            (array != grid.topGrid && array != grid.underGrid && array != grid.foundationGrid) ||
            MapComp(grid.map, terrainWrite: true) is not { } comp || construction == null && comp.terrainOwnership == null)
        {
            array[index] = value;
            return;
        }

        var terrain = (TerrainDef)value;
        var layer = array == grid.topGrid ? TerrainLayer.Top : array == grid.underGrid ? TerrainLayer.Under : TerrainLayer.Foundation;
        var ledger = comp.terrainOwnership;
        int owner = 0;
        if (terrain != null)
        {
            if (movingLayer)
            {
                var source = layer == TerrainLayer.Under ? grid.topGrid : grid.underGrid;
                var sourceLayer = layer == TerrainLayer.Under ? TerrainLayer.Top : TerrainLayer.Under;
                if (layer != TerrainLayer.Foundation && source[index] == terrain)
                    owner = ledger?.Owner(index, sourceLayer, terrain) ?? 0;
            }
            else if (layer != TerrainLayer.Under)
                owner = construction?.Consume(comp.map, index, terrain) ?? 0;
        }

        // Preserve native bounds/type exceptions before changing the ledger.
        terrains[index] = terrain;
        if (owner > 0)
        {
            ledger ??= comp.terrainOwnership = new TerrainOwnership();
            retainedOwnership = true;
        }
        ledger?.Set(index, layer, terrain, owner);
    }

    internal readonly struct WealthContext
    {
        internal readonly bool scoped;
        internal readonly TerrainOwnership ledger;
        internal readonly int factionId;

        internal WealthContext(TerrainOwnership ledger, int factionId)
        {
            scoped = true;
            this.ledger = ledger;
            this.factionId = factionId;
        }
    }

    [ThreadStatic] internal static WealthContext wealth;

    internal static float Value(float nativeValue, TerrainDef[] grid, int cell, bool foundation)
    {
        if (!wealth.scoped || nativeValue == 0f)
            return nativeValue;
        return wealth.factionId > 0 && wealth.ledger?.Owner(cell,
            foundation ? TerrainLayer.Foundation : TerrainLayer.Top, grid[cell]) == wealth.factionId ? nativeValue : 0f;
    }
}

// PlayDataLoader initializes the cache before MultiplayerStatic installs normal
// patches. Register in the mod constructor so the first def load is observed.
[EarlyPatch]
[HarmonyPatch(typeof(WealthWatcher), nameof(WealthWatcher.ResetStaticData))]
internal static class NativeFloorValuesReset
{
    [HarmonyPriority(Priority.Last)]
    internal static void Postfix() => NativeFloorWealth.UpdateValues(WealthWatcher.cachedTerrainMarketValue);
}

[HarmonyPatch(typeof(WealthWatcher), "CalculateWealthFloors")]
internal static class NativeOwnedFloorValues
{
    internal static bool Prefix(WealthWatcher __instance, ref float __result, out NativeFloorWealth.WealthContext __state)
    {
        __state = NativeFloorWealth.wealth;
        NativeFloorWealth.wealth = default;
        var comp = NativeFloorWealth.MapComp(__instance.map);
        if (comp == null)
            return true;
        if (!NativeFloorWealth.hasTerrainWealth || comp.terrainOwnership == null || comp.terrainOwnership.Count == 0)
        {
            // Harmony still runs other mods' postfixes. No native cell scan is
            // needed when all values are zero or there are no attributed floors.
            __result = 0f;
            return false;
        }
        var faction = NativeMapIncidentState.WealthFaction(__instance) ?? Faction.OfPlayerSilentFail;
        NativeFloorWealth.wealth = new(comp.terrainOwnership, faction?.loadID ?? 0);
        return true;
    }

    internal static void Finalizer(NativeFloorWealth.WealthContext __state) => NativeFloorWealth.wealth = __state;

    internal static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
    {
        var list = instructions.ToList();
        var cache = AccessTools.Field(typeof(WealthWatcher), "cachedTerrainMarketValue");
        int matches = 0;
        for (int i = 0; i < list.Count; i++)
        {
            var instruction = list[i];
            yield return instruction;
            if (i < 5 || instruction.opcode != OpCodes.Ldelem_R4 || !list[i - 5].LoadsField(cache))
                continue;
            if (!list[i - 4].IsLdloc() || !list[i - 3].IsLdloc() || list[i - 2].opcode != OpCodes.Ldelem_Ref ||
                !list[i - 1].LoadsField(AccessTools.Field(typeof(Def), nameof(Def.index))))
                throw new InvalidOperationException("Unrecognized native floor wealth value read.");

            yield return new CodeInstruction(list[i - 4].opcode, list[i - 4].operand);
            yield return new CodeInstruction(list[i - 3].opcode, list[i - 3].operand);
            yield return new CodeInstruction(matches++ == 0 ? OpCodes.Ldc_I4_0 : OpCodes.Ldc_I4_1);
            yield return CodeInstruction.Call(typeof(NativeFloorWealth), nameof(NativeFloorWealth.Value));
        }
        if (matches != 2)
            throw new InvalidOperationException($"Expected two native floor wealth value reads, found {matches}.");
    }
}

[HarmonyPatch]
internal static class NativeTerrainStores
{
    internal static IEnumerable<MethodBase> TargetMethods()
    {
        foreach (var name in new[] { nameof(TerrainGrid.SetTerrain), nameof(TerrainGrid.SetUnderTerrain),
                     nameof(TerrainGrid.RemoveTopLayer), nameof(TerrainGrid.SetFoundation),
                     nameof(TerrainGrid.RemoveFoundation), nameof(TerrainGrid.SetTempTerrain),
                     nameof(TerrainGrid.RemoveGravshipTerrainUnsafe) })
            yield return AccessTools.Method(typeof(TerrainGrid), name);
    }

    internal static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions, MethodBase original)
    {
        int stores = 0;
        foreach (var instruction in instructions)
        {
            if (instruction.opcode != OpCodes.Stelem_Ref)
            {
                yield return instruction;
                continue;
            }

            // SetTerrain's under-grid writes preserve the previous top layer;
            // removal/temp-terrain top writes restore the underlying layer.
            bool moving = original.Name == nameof(TerrainGrid.RemoveTopLayer) || original.Name == nameof(TerrainGrid.SetTempTerrain);
            yield return new CodeInstruction(OpCodes.Ldarg_0).MoveLabelsFrom(instruction).MoveBlocksFrom(instruction);
            if (original.Name == nameof(TerrainGrid.RemoveGravshipTerrainUnsafe))
                yield return CodeInstruction.Call(typeof(NativeGravshipFloorRemoval), nameof(NativeGravshipFloorRemoval.Store));
            else if (original.Name == nameof(TerrainGrid.SetTerrain))
            {
                // Array identity selects only its under-grid writes as moves.
                yield return CodeInstruction.Call(typeof(NativeTerrainStores), nameof(StoreSetTerrain));
            }
            else
            {
                yield return new CodeInstruction(moving ? OpCodes.Ldc_I4_1 : OpCodes.Ldc_I4_0);
                yield return CodeInstruction.Call(typeof(NativeFloorWealth), nameof(NativeFloorWealth.Store));
            }
            stores++;
        }
        int expected = original.Name switch
        {
            nameof(TerrainGrid.SetTerrain) => 5,
            nameof(TerrainGrid.SetUnderTerrain) => 1,
            nameof(TerrainGrid.RemoveTopLayer) => 3,
            nameof(TerrainGrid.SetFoundation) => 1,
            nameof(TerrainGrid.RemoveFoundation) => 2,
            nameof(TerrainGrid.SetTempTerrain) => 4,
            nameof(TerrainGrid.RemoveGravshipTerrainUnsafe) => 5,
            _ => 0
        };
        if (stores != expected || expected == 0)
            throw new InvalidOperationException($"Expected {expected} native terrain stores in {original}, found {stores}.");
    }

    internal static void StoreSetTerrain(object[] array, int index, object value, TerrainGrid grid) =>
        NativeFloorWealth.Store(array, index, value, grid, array == grid.underGrid);
}

[HarmonyPatch(typeof(Frame), nameof(Frame.CompleteConstruction))]
internal static class NativeFrameFloorOwner
{
    internal static void Prefix(Frame __instance, out IDisposable __state) =>
        __state = NativeFloorWealth.Construct(__instance.Map, __instance.Position, __instance.def.entityDefToBuild as TerrainDef, __instance.Faction);

    internal static void Finalizer(IDisposable __state) => __state?.Dispose();
}

[HarmonyPatch(typeof(JobDriver_SmoothFloor), "DoEffect")]
internal static class NativeSmoothFloorOwner
{
    internal static void Prefix(JobDriver_SmoothFloor __instance, out IDisposable __state)
    {
        __state = null;
        if (Multiplayer.Client == null)
            return;
        var cell = __instance.TargetLocA;
        __state = NativeFloorWealth.Construct(__instance.Map, cell, cell.GetTerrain(__instance.Map).smoothedTerrain, __instance.pawn.Faction);
    }

    internal static void Finalizer(IDisposable __state) => __state?.Dispose();
}

[HarmonyPatch(typeof(Designator_Build), nameof(Designator_Build.DesignateSingleCell))]
internal static class NativeInstantFloorOwner
{
    internal static void Prefix(Designator_Build __instance, IntVec3 c, out IDisposable __state) =>
        __state = Multiplayer.ExecutingCmds
            ? NativeFloorWealth.Construct(__instance.Map, c, __instance.entDef as TerrainDef, Faction.OfPlayerSilentFail) : null;

    internal static void Finalizer(IDisposable __state) => __state?.Dispose();
}

[HarmonyPatch(typeof(TerrainGrid), nameof(TerrainGrid.ResetGrids))]
internal static class NativeTerrainOwnershipReset
{
    internal static void Postfix(TerrainGrid __instance)
    {
        if (NativeFloorWealth.retainedOwnership && NativeFloorWealth.MapComp(__instance.map) is { } comp)
            comp.terrainOwnership = null;
    }
}
