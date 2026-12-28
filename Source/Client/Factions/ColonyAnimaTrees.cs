using System;
using HarmonyLib;
using RimWorld;
using Verse;

namespace Multiplayer.Client.Factions;

[HarmonyPatch(typeof(GenStep_AnimaTrees), nameof(GenStep_AnimaTrees.DesiredTreeCountForMap))]
internal static class ColonyAnimaTrees
{
    const int Spacing = 40;

    static void Postfix(Map map, ref int __result)
    {
        if (!PlayerRelations.Active || SharedFinds.Active) return;
        int colonies = 0;
        foreach (var id in Multiplayer.WorldComp.factionData.Keys)
            if (Find.FactionManager.GetById(id) is { } faction && PlayerRelations.Participating(faction) &&
                (map.ParentFaction == faction || SharedMapIncidentContext.IsSharedResident(map, faction)))
                colonies++;
        __result = Math.Max(__result, colonies);
    }

    internal static void Sprout(Map map)
    {
        if (!ModsConfig.RoyaltyActive || SharedFinds.Active || map.Biome.isExtremeBiome) return;
        var incident = DefDatabase<IncidentDef>.GetNamedSilentFail("AnimaTreeSpawn");
        if (incident?.treeGenStepDef?.genStep is not GenStep_AnimaTrees trees ||
            map.listerThings.ThingsOfDef(incident.treeDef).Count >= trees.DesiredTreeCountForMap(map)) return;
        if (CellFinderLoose.TryFindRandomNotEdgeCellWith(25,
                c => trees.CanSpawnAt(c, map, minProximityToSameTree: Spacing), map, out var cell))
            trees.TrySpawnAt(cell, map, trees.GetGrowth(), out _);
    }
}
