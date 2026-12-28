using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using RimWorld;
using Verse;

namespace Multiplayer.Client.Factions;

[HarmonyPatch(typeof(WealthWatcher), nameof(WealthWatcher.CalculateWealthItems))]
internal static class LooseItemWealth
{
    static void Filter(WealthWatcher watcher)
    {
        var map = watcher.map;
        if (!SharedMapIncidentContext.IsSharedResident(map, map.ParentFaction))
            return;

        var residents = new List<FactionMapData>();
        foreach (var data in map.MpComp().factionData.Values)
            if (SharedMapIncidentContext.IsSharedResident(map, Find.FactionManager.GetById(data.factionId)))
                residents.Add(data);

        var included = residents.ToArray();
        int factionId = Faction.OfPlayer.loadID;
        watcher.tmpThings.RemoveAll(item => item.Spawned && Owner(item.Position, included) != factionId);
    }

    internal static int Owner(IntVec3 cell, FactionMapData[] residents, int seller = -1)
    {
        bool Prefer(int candidate, int current) =>
            current < 0 || candidate == seller || current != seller && candidate < current;

        int stockpile = -1;
        int home = -1;
        foreach (var data in residents)
        {
            var storage = data.haulDestinationManager.SlotGroupParentAt(cell);
            if (storage is Thing building && building.Faction != null)
                return building.Faction.loadID;
            if (storage is Zone zone && zone.zoneManager == data.zoneManager && Prefer(data.factionId, stockpile))
                stockpile = data.factionId;
            if (data.areaManager.Home[cell] && Prefer(data.factionId, home))
                home = data.factionId;
        }
        return stockpile >= 0 ? stockpile : home;
    }

    static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
    {
        foreach (var instruction in instructions)
        {
            yield return instruction;
            if (instruction.operand is MethodInfo method && method.DeclaringType == typeof(ThingOwnerUtility) &&
                method.Name == nameof(ThingOwnerUtility.GetAllThingsRecursively))
            {
                yield return new CodeInstruction(OpCodes.Ldarg_0);
                yield return CodeInstruction.Call(typeof(LooseItemWealth), nameof(Filter));
            }
        }
    }
}
