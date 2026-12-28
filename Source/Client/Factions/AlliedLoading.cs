using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using Verse;

namespace Multiplayer.Client.Factions;

static class AlliedLoading
{
    [HarmonyPatch]
    static class Refresh
    {
        internal sealed class Stock
        {
            internal Map map;
            internal Faction actor;
            internal HashSet<Thing> committed;
        }

        [System.ThreadStatic] internal static Stock current;

        static IEnumerable<MethodBase> TargetMethods()
        {
            foreach (var dialog in new[] { typeof(Dialog_FormCaravan), typeof(Dialog_LoadTransporters),
                         typeof(Dialog_EnterPortal), typeof(Dialog_SplitCaravan) })
                yield return AccessTools.Method(dialog, "CalculateAndRecacheTransferables");
            yield return AccessTools.Method(typeof(TradeDeal), "AddAllTradeables");
            yield return AccessTools.Method(typeof(TradeUtility), nameof(TradeUtility.LaunchThingsOfType));
            yield return AccessTools.Method(typeof(TradeUtility), nameof(TradeUtility.ColonyHasEnoughSilver));
            yield return AccessTools.Method(typeof(TradeUtility), nameof(TradeUtility.PlayerHomeMapWithMostLaunchableSilver));
            yield return AccessTools.Method(typeof(FactionDialogMaker), "AmountSendableSilver");
            yield return AccessTools.Method(typeof(CaravanFormingSession), "RefreshStock");
            yield return AccessTools.Method(typeof(SendablePawns), nameof(SendablePawns.Validate));
        }

        static void Prefix(out Stock __state)
        {
            __state = current;
            current = PlayerRelations.Active ? new Stock() : null;
        }

        static void Finalizer(Stock __state) => current = __state;
    }

    internal static bool Committed(Thing item, Faction actor)
    {
        if (item is Pawn || item.MapHeld is not { } map) return false;
        var stock = Refresh.current;
        if (stock == null) return false;
        if (stock.map != map || stock.actor != actor)
        {
            stock.map = map;
            stock.actor = actor;
            stock.committed = Collect(map, actor);
        }
        return stock.committed?.Contains(item) == true;
    }

    static HashSet<Thing> Collect(Map map, Faction actor)
    {
        if (map.MpComp() is not { } comp || !comp.factionData.TryGetValue(actor.loadID, out var data) ||
            data.allies.Length == 0) return null;
        HashSet<Thing> committed = null;
        void Include(List<TransferableOneWay> rows)
        {
            if (rows == null) return;
            foreach (var row in rows)
                if (row.CountToTransfer > 0) (committed ??= new()).UnionWith(row.things);
        }

        foreach (var lord in map.lordManager.lords)
        {
            if (!PlayerRelations.Allied(actor, lord.faction)) continue;
            if (lord.LordJob is LordJob_FormAndSendCaravan caravan) Include(caravan.transferables);
            if (lord.LordJob is LordJob_LoadAndEnterPortal portal) Include(portal.portal.leftToLoad);
        }
        foreach (var ship in map.listerThings.ThingsInGroup(ThingRequestGroup.Transporter))
            if (PlayerRelations.Allied(actor, ship.Faction))
                Include(ship.TryGetComp<CompTransporter>()?.leftToLoad);
        return committed;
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
