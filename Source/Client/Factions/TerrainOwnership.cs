using System.Collections.Generic;
using Multiplayer.Client.Saving;
using Verse;

namespace Multiplayer.Client.Factions;

internal enum TerrainLayer { Top, Under, Foundation }

// Sparse, map-wide attribution. Home areas and the currently selected faction
// are not ownership. Missing records, including old saves, are unassigned.
internal sealed class TerrainOwnership : IExposable
{
    internal sealed class Entry : IExposable
    {
        internal int factionId;
        internal TerrainDef terrain;

        public void ExposeData()
        {
            Scribe_Values.Look(ref factionId, "factionId");
            Scribe_Defs.Look(ref terrain, "terrain");
        }
    }

    private SortedDictionary<int, Entry> cells = new();

    internal int Count => cells.Count;

    internal int Owner(int cell, TerrainLayer layer, TerrainDef terrain) =>
        terrain != null && cells.TryGetValue(cell * 3 + (int)layer, out var entry) && entry != null && entry.terrain == terrain
            ? entry.factionId : 0;

    internal void Set(int cell, TerrainLayer layer, TerrainDef terrain, int factionId)
    {
        int key = cell * 3 + (int)layer;
        if (terrain == null || factionId <= 0)
            cells.Remove(key);
        else if (cells.TryGetValue(key, out var entry))
        {
            entry.terrain = terrain;
            entry.factionId = factionId;
        }
        else
            cells.Add(key, new Entry { terrain = terrain, factionId = factionId });
    }

    public void ExposeData()
    {
        // Stable cell/layer order and saved faction IDs, never client-local IDs.
        Scribe_Custom.LookValueDeep(ref cells, "cells");
        cells ??= new SortedDictionary<int, Entry>();
        if (Scribe.mode == LoadSaveMode.LoadingVars && cells.Count > 0)
            NativeFloorWealth.retainedOwnership = true;
    }
}
