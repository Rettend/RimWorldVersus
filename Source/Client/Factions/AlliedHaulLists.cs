using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using RimWorld;
using Verse;

namespace Multiplayer.Client.Factions;

static class AlliedHaulLists
{
    [HarmonyPatch]
    static class Candidates
    {
        static IEnumerable<MethodBase> TargetMethods()
        {
            yield return AccessTools.Method(typeof(ListerHaulables), nameof(ListerHaulables.ShouldBeHaulable));
            yield return AccessTools.Method(typeof(ListerMergeables), nameof(ListerMergeables.ShouldBeMergeable));
        }

        static void Postfix(Thing t, ref bool __result)
        {
            if (__result && PlayerRelations.Active && AlliedStock.OwnerAlly(Faction.OfPlayer, t) != null)
                __result = false;
        }
    }

    [HarmonyPatch(typeof(Area_Home), nameof(Area_Home.Set))]
    static class Home
    {
        static void Postfix(Area_Home __instance, IntVec3 c) => Refresh(__instance.Map, c);
    }

    [HarmonyPatch]
    static class Storage
    {
        static IEnumerable<MethodBase> TargetMethods()
        {
            yield return AccessTools.Method(typeof(HaulDestinationManager), nameof(HaulDestinationManager.SetCellFor));
            yield return AccessTools.Method(typeof(HaulDestinationManager), nameof(HaulDestinationManager.ClearCellFor));
        }

        static void Postfix(Map ___map, IntVec3 c) => Refresh(___map, c);
    }

    [HarmonyPatch(typeof(HaulDestinationManager), nameof(HaulDestinationManager.RemoveHaulDestination))]
    static class Removed
    {
        static void Postfix(Map ___map, IHaulDestination haulDestination)
        {
            if (PlayerRelations.Active && haulDestination is ISlotGroupParent parent && parent.GetSlotGroup() is { } group)
                foreach (var cell in group.CellsList) Refresh(___map, cell);
        }
    }

    static void Refresh(Map map, IntVec3 cell)
    {
        if (!PlayerRelations.Active || Scribe.mode != LoadSaveMode.Inactive || map?.MpComp() is not { } comp) return;
        var things = map.thingGrid.ThingsListAtFast(cell);
        foreach (var thing in things)
        {
            if (thing.def.category != ThingCategory.Item) continue;
            foreach (int id in comp.factionData.Keys)
            {
                var faction = Find.FactionManager.GetById(id);
                if (!PlayerRelations.Player(faction)) continue;
                using var scope = new FactionMapScope(map, faction);
                map.listerHaulables.Check(thing);
                map.listerMergeables.Check(thing);
            }
        }
    }
}
