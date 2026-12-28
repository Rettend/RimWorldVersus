using System.Collections.Generic;
using System.Linq;
using RimWorld;
using RimWorld.Planet;
using Verse;

namespace Multiplayer.Client.Factions;

static class AlliedLoading
{
    internal static bool Committed(Thing item, Faction actor)
    {
        if (item is Pawn || item.MapHeld is not { } map || AlliedStorage.Current(map) is not { allies.Length: > 0 })
            return false;
        foreach (var lord in map.lordManager.lords)
        {
            if (!PlayerRelations.Allied(actor, lord.faction)) continue;
            if (lord.LordJob is LordJob_FormAndSendCaravan caravan && Includes(caravan.transferables, item) ||
                lord.LordJob is LordJob_LoadAndEnterPortal portal && Includes(portal.portal.leftToLoad, item)) return true;
        }
        foreach (var ship in map.listerThings.ThingsInGroup(ThingRequestGroup.Transporter))
            if (PlayerRelations.Allied(actor, ship.Faction) &&
                Includes(ship.TryGetComp<CompTransporter>()?.leftToLoad, item)) return true;
        return false;
    }

    static bool Includes(List<TransferableOneWay> rows, Thing item)
    {
        if (rows == null) return false;
        foreach (var row in rows)
            if (row.CountToTransfer > 0 && row.things.Contains(item)) return true;
        return false;
    }

    internal static void Separate(Map map, Faction actor)
    {
        bool Lost(Thing thing) => thing is not Pawn && thing.SpawnedOrAnyParentSpawned &&
            !SendablePawns.Available(thing, actor);

        bool Insufficient(List<TransferableOneWay> rows)
        {
            if (rows == null) return false;
            foreach (var row in rows)
            {
                if (row.CountToTransfer <= 0 || !row.things.Exists(Lost)) continue;
                if (row.things.Where(t => !Lost(t)).Sum(t => t.stackCount) < row.CountToTransfer) return true;
                row.things.RemoveAll(Lost);
            }
            return false;
        }

        foreach (var lord in map.lordManager.lords.ToList())
        {
            if (lord.faction != actor) continue;
            if (lord.LordJob is LordJob_FormAndSendCaravan caravan && Insufficient(caravan.transferables))
                CaravanFormingUtility.StopFormingCaravan(lord);
            if (lord.LordJob is LordJob_LoadAndEnterPortal portal && Insufficient(portal.portal.leftToLoad))
                portal.portal.CancelLoad();
        }
        foreach (var ship in map.listerThings.ThingsInGroup(ThingRequestGroup.Transporter).ToList())
            if (ship.Faction == actor && ship.TryGetComp<CompTransporter>() is { } transport &&
                Insufficient(transport.leftToLoad)) transport.CancelLoad();
    }
}
