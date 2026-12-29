using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using Verse;

namespace Multiplayer.Client.Factions;

[HarmonyPatch]
static class TravelTrade
{
    static IEnumerable<MethodBase> TargetMethods()
    {
        yield return AccessTools.Method(typeof(Settlement_TraderTracker), nameof(Settlement_TraderTracker.ColonyThingsWillingToBuy));
        yield return AccessTools.Method(typeof(Caravan_TraderTracker), nameof(Caravan_TraderTracker.ColonyThingsWillingToBuy));
    }

    static void Postfix(Pawn playerNegotiator, ref IEnumerable<Thing> __result)
    {
        var caravan = playerNegotiator.GetCaravan();
        if (TravelGroups.Of(caravan) is not { } group) return;
        var goods = __result.ToList();
        foreach (var member in group.Members)
            if (member != caravan) goods.AddRange(CaravanInventoryUtility.AllInventoryItems(member));
        __result = goods;
    }

    internal static PersistentDialog Meeting(Caravan caravan)
    {
        if (TravelGroups.Of(caravan) is not { } group) return null;
        return Multiplayer.WorldComp.worldDialogs.FirstOrDefault(d => d.Meeting && d.Valid && group.Members.Contains(d.caravan));
    }

    internal static void Trade(Caravan caravan, Caravan host)
    {
        if (caravan?.Spawned != true || caravan.Faction != TickPatch.currentExecutingCmdFaction ||
            Meeting(caravan) is not { Trading: false } meeting || meeting.caravan != host || caravan == host) return;
        var trader = meeting.MeetingTrader;
        if (!trader.CanTradeNow || trader.Faction.HostileTo(caravan.Faction)) return;
        var pawn = BestCaravanPawnUtility.FindBestNegotiator(caravan, trader.Faction, trader.TraderKind);
        if (pawn == null || !pawn.CanTradeWith(trader.Faction, trader.TraderKind)) return;
        var session = MpTradeSession.TryCreate(trader, pawn, false);
        if (!TickPatch.currentExecutingCmdIssuedBySelf) return;
        if (session == null) MpTradeSession.ShowBusy();
        else session.OpenWindow();
    }

    internal static void Refresh(Caravan caravan)
    {
        if (TravelGroups.Of(caravan) is { } group)
            foreach (var member in group.Members) member.RecacheInventory();
        else caravan?.RecacheInventory();
    }
}

[HarmonyPatch(typeof(CaravanVisitUtility), nameof(CaravanVisitUtility.SettlementVisitedNow))]
static class TravelVisit
{
    static void Postfix(Caravan caravan, ref Settlement __result)
    {
        if (__result != null && TravelGroups.Of(caravan)?.Leader.pather.Moving == true) __result = null;
    }
}
