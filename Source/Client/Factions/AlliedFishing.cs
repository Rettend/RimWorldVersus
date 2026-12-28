using HarmonyLib;
using RimWorld;
using Verse;

namespace Multiplayer.Client.Factions;

static class AlliedFishing
{
    internal static bool CountsCarrier(Faction owner, Faction carrier) =>
        owner == carrier || PlayerRelations.Allied(owner, carrier);

    internal static void Tick(ZoneManager zones)
    {
        foreach (var zone in zones.AllZones)
            if (zone is Zone_Fishing fishing) fishing.RecheckPausedDueToResourceCount();
    }

    [HarmonyPatch(typeof(Zone_Fishing), nameof(Zone_Fishing.RecheckPausedDueToResourceCount))]
    static class Recheck
    {
        static bool Prefix() => !Multiplayer.InInterface;
    }

    [HarmonyPatch(typeof(Zone_Fishing), nameof(Zone_Fishing.PausedDueToResourceCount), MethodType.Getter)]
    static class Pause
    {
        static bool Prefix(bool ___pausedDueToResourceCount, ref bool __result)
        {
            if (Multiplayer.Client == null) return true;
            __result = ___pausedDueToResourceCount;
            return false;
        }
    }

    [HarmonyPatch(typeof(Zone_Fishing), nameof(Zone_Fishing.AllFishableCellsFrozen), MethodType.Getter)]
    static class Frozen
    {
        static bool Prefix(Zone_Fishing __instance, ref bool __result)
        {
            if (!Multiplayer.InInterface) return true;
            __result = __instance.AllFishableCellsFrozenNow;
            return false;
        }
    }

    [HarmonyPatch(typeof(Zone_Fishing), nameof(Zone_Fishing.OwnedFishCount), MethodType.Getter)]
    static class Stock
    {
        static bool Prefix(Zone_Fishing __instance, ref int __result)
        {
            if (!PlayerRelations.Active || AlliedStorage.Owner(__instance) is not { } owner) return true;
            var map = __instance.Map;
            using var scope = new FactionMapScope(map, owner);
            int count = 0;
            foreach (var fish in map.listerThings.ThingsInGroup(ThingRequestGroup.Fish))
                if (ColonyStock.Available(fish) && !fish.IsForbidden(owner)) count += fish.stackCount;
            foreach (var data in map.MpComp().Residents)
            {
                if (!CountsCarrier(owner, data.colony)) continue;
                foreach (var pawn in map.mapPawns.FreeHumanlikesSpawnedOfFaction(data.colony))
                    if (pawn.carryTracker?.CarriedThing is { Spawned: false } item &&
                        ThingRequestGroup.Fish.Includes(item.def) && ItemOwnership.Stock(item, owner)) count += item.stackCount;
            }
            __result = count;
            return false;
        }
    }
}
