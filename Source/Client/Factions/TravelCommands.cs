using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;

namespace Multiplayer.Client.Factions;

[HarmonyPatch(typeof(FloatMenuMakerWorld), nameof(FloatMenuMakerWorld.ChoicesAtFor), [typeof(Vector2), typeof(Caravan)])]
static class TravelMenu
{
    static void Postfix(Vector2 mousePos, Caravan caravan, List<FloatMenuOption> __result)
    {
        if (!PlayerRelations.Active || !caravan.IsPlayerControlled) return;
        foreach (var target in GenWorldUI.WorldObjectsUnderMouse(mousePos).OfType<Caravan>())
            if (TravelGroups.CanFollow(caravan, target))
                __result.Add(new FloatMenuOption("MpVersusTravelWith".Translate(target.Label),
                    () => TravelGroups.Follow(caravan, target)));
    }
}

[HarmonyPatch(typeof(Caravan), nameof(Caravan.GetGizmos))]
static class TravelCommands
{
    static void Postfix(Caravan __instance, ref IEnumerable<Gizmo> __result)
    {
        if (PlayerRelations.Active && __instance.IsPlayerControlled && Find.WorldSelector.SingleSelectedObject == __instance)
            __result = __result.Concat(Commands(__instance));
    }

    static IEnumerable<Gizmo> Commands(Caravan caravan)
    {
        if (TravelGroups.Of(caravan) != null || caravan.pather.ArrivalAction is JoinCaravan)
            yield return new Command_Action
            {
                defaultLabel = "MpVersusTravelAlone".Translate(),
                defaultDesc = "MpVersusTravelAloneDesc".Translate(),
                icon = Caravan.SplitCommand,
                action = () => TravelGroups.Alone(caravan)
            };
        foreach (var target in Find.WorldObjects.Caravans)
        {
            if (target.Tile != caravan.Tile || !TravelGroups.CanFollow(caravan, target)) continue;
            yield return new Command_Action
            {
                defaultLabel = "MpVersusTravelWith".Translate(target.Label),
                defaultDesc = "MpVersusTravelWithDesc".Translate(target.Label),
                icon = CaravanMergeUtility.MergeCommandTex,
                groupable = false,
                action = () => TravelGroups.Follow(caravan, target)
            };
        }
        if (TravelTrade.Meeting(caravan) is not { } meeting || meeting.caravan == caravan) yield break;
        var trader = meeting.MeetingTrader;
        var command = new Command_Action
        {
            defaultLabel = "CommandTrade".Translate(),
            defaultDesc = "CommandTradeDesc".Translate(),
            icon = CaravanVisitUtility.TradeCommandTex,
            action = () => TravelTrade.Trade(caravan, meeting.caravan)
        };
        if (meeting.Trading) command.Disable("MpVersusTraderBusy".Translate());
        else if (!trader.CanTradeNow || trader.Faction.HostileTo(caravan.Faction) ||
                 BestCaravanPawnUtility.FindBestNegotiator(caravan, trader.Faction, trader.TraderKind) == null)
            command.Disable("CommandTradeFailNoNegotiator".Translate());
        yield return command;
    }
}

[HarmonyPatch(typeof(Caravan_Tweener), nameof(Caravan_Tweener.TweenedPosRoot), MethodType.Getter)]
static class TravelPosition
{
    static void Postfix(Caravan_Tweener __instance, ref Vector3 __result)
    {
        var caravan = __instance.caravan;
        if (TravelGroups.Of(caravan) is not { } group || !caravan.Spawned) return;
        var root = CaravanTweenerUtility.PatherTweenedPosRoot(group.Leader);
        var offset = GenGeo.RegularPolygonVertexPosition(group.Members.Count, group.Members.IndexOf(caravan));
        __result = root + WorldRendererUtility.ProjectOnQuadTangentialToPlanet(root, offset * (0.25f * Find.WorldGrid.AverageTileSize));
    }
}

[HarmonyPatch(typeof(Caravan), nameof(Caravan.GetInspectString))]
static class TravelInspect
{
    static void Postfix(Caravan __instance, ref string __result)
    {
        if (TravelGroups.Of(__instance) is not { } group) return;
        var companions = string.Join(", ", group.Members.Skip(1).Select(c => c.Label));
        var text = "MpVersusTravelGroup".Translate(group.Leader.Label, companions).Resolve();
        if (group.Leader.pather.MovingNow && group.Leader != __instance)
            __result = __result.Replace("CaravanWaiting".Translate(), "CaravanTraveling".Translate());
        if (TravelEncounter.Waiting(group)) text += "\n" + "MpVersusTravelWaiting".Translate();
        else if (group.Members.FirstOrDefault(c => c.CantMove || c.MassUsage > c.MassCapacity) is { } stopped)
        {
            string reason = stopped.AllOwnersDowned ? "AllCaravanMembersDowned" :
                stopped.AllOwnersHaveMentalBreak ? "AllCaravanMembersMentalBreak" :
                stopped.MassUsage > stopped.MassCapacity ? "CaravanImmobilizedByMass" :
                stopped.NightResting ? "CaravanResting" : "CaravanWaiting";
            text += "\n" + stopped.Label + ": " + reason.Translate();
        }
        __result = text + "\n" + __result;
    }
}
