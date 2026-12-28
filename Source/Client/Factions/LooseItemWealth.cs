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
        if (!PlayerRelations.Active) return;
        var actor = Faction.OfPlayer;
        watcher.tmpThings.RemoveAll(item => item.def.category == ThingCategory.Item && Owner(item) != actor);
    }

    internal static Faction Owner(Thing item) => ItemOwnership.Get(item);

    internal static int Storage(IntVec3 cell, FactionMapData[] residents, int preferred = -1)
    {
        int stockpile = -1;
        foreach (var data in residents)
        {
            var storage = data.haulDestinationManager.SlotGroupParentAt(cell);
            if (storage is Thing building && building.Faction != null) return building.Faction.loadID;
            if (storage is Zone zone && zone.zoneManager == data.zoneManager &&
                (stockpile < 0 || data.factionId == preferred || stockpile != preferred && data.factionId < stockpile))
                stockpile = data.factionId;
        }
        return stockpile;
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
