using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using Multiplayer.Client.Util;
using RimWorld;
using RimWorld.Planet;
using Verse;

namespace Multiplayer.Client.Factions;

internal static class Battlefield
{
    internal static Faction[] Colonies(Map map) => Find.FactionManager.AllFactions
        .Where(f => PlayerRelations.Player(f) && map.mapPawns.FreeHumanlikesSpawnedOfFaction(f).Count != 0)
        .OrderBy(f => f.loadID).ToArray();

    internal static IEnumerable<Faction> Raiders(Map map, Faction defender) =>
        Colonies(map).Where(f => defender.HostileTo(f));

    internal static bool Clear(Map map, Faction[] colonies, bool dormant = false, bool fogged = false)
    {
        if (colonies.Length == 0) return false;
        foreach (var colony in colonies)
            if (GenHostility.AnyHostileActiveThreatTo(map, colony, dormant, fogged))
                return false;
        return true;
    }

    internal static void RecordTale(Map map, TaleDef tale)
    {
        var pawns = map.mapPawns.FreeColonists;
        if (pawns.Count != 0)
            TaleRecorder.RecordTale(tale, pawns.RandomElement());
    }
}

[HarmonyPatch(typeof(CaravansBattlefield), nameof(CaravansBattlefield.CheckWonBattle))]
static class CaravanBattleVictory
{
    static bool Prefix(CaravansBattlefield __instance)
    {
        if (!PlayerRelations.Active) return true;
        if (__instance.WonBattle) return false;

        var map = __instance.Map;
        var colonies = Battlefield.Colonies(map);
        if (!Battlefield.Clear(map, colonies)) return false;

        var detection = __instance.GetComponent<TimedDetectionRaids>();
        detection.SetNotifiedSilently();
        __instance.wonBattle = true;
        foreach (var colony in colonies)
        {
            using var scope = new FactionMapScope(map, colony);
            Find.LetterStack.ReceiveLetter("LetterLabelCaravansBattlefieldVictory".Translate(),
                "LetterCaravansBattlefieldVictory".Translate(detection.DetectionCountdownTimeLeftString),
                LetterDefOf.PositiveEvent, __instance);
            Battlefield.RecordTale(map, TaleDefOf.CaravanAmbushDefeated);
        }
        return false;
    }
}

[HarmonyPatch]
static class SiteThreats
{
    static IEnumerable<MethodBase> TargetMethods()
    {
        yield return AccessTools.Method(typeof(Site), nameof(Site.Tick));
        yield return AccessTools.Method(typeof(Site), nameof(Site.CheckAllEnemiesDefeated));
        yield return MpMethodUtil.GetLambda(typeof(Site), nameof(Site.ShouldRemoveMapNow));
    }

    static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
    {
        var check = AccessTools.Method(typeof(GenHostility), nameof(GenHostility.AnyHostileActiveThreatToPlayer));
        int matches = 0;
        foreach (var instruction in instructions)
        {
            if (instruction.Calls(check))
            {
                instruction.operand = AccessTools.Method(typeof(SiteThreats), nameof(ThreatsRemain));
                matches++;
            }
            yield return instruction;
        }
        if (matches != 1) throw new InvalidOperationException("Expected one site threat check.");
    }

    static bool ThreatsRemain(Map map, bool dormant, bool fogged)
    {
        if (!PlayerRelations.Active)
            return GenHostility.AnyHostileActiveThreatToPlayer(map, dormant, fogged);

        var colonies = Battlefield.Colonies(map);
        // A raid source can be checked for removal after the last caravan has left.
        if (colonies.Length == 0)
            colonies = Find.FactionManager.AllFactions.Where(PlayerRelations.Player).OrderBy(f => f.loadID).ToArray();
        return !Battlefield.Clear(map, colonies, dormant, fogged);
    }
}

[HarmonyPatch(typeof(Site), nameof(Site.CheckRecordAssaultSuccessfulTale))]
static class SiteVictory
{
    static bool Prefix(Site __instance)
    {
        if (!PlayerRelations.Active) return true;
        if (!__instance.anyEnemiesInitially || __instance.caravanAssaultSuccessfulTaleRecorded) return false;

        var map = __instance.Map;
        var colonies = Battlefield.Colonies(map);
        if (!Battlefield.Clear(map, colonies)) return false;
        __instance.caravanAssaultSuccessfulTaleRecorded = true;
        foreach (var colony in colonies)
        {
            using var scope = new FactionMapScope(map, colony);
            Battlefield.RecordTale(map, TaleDefOf.CaravanAssaultSuccessful);
        }
        return false;
    }
}

[HarmonyPatch(typeof(SettlementDefeatUtility), nameof(SettlementDefeatUtility.IsDefeated))]
static class SettlementDefenders
{
    static bool Prefix(Map map, Faction faction, ref bool __result)
    {
        if (!PlayerRelations.Active || map == null || faction is not { IsPlayer: false }) return true;

        __result = false;
        var colonies = Battlefield.Raiders(map, faction).ToArray();
        if (colonies.Length == 0) return false;
        bool fogged = map.Parent is Settlement && map.Parent.Faction == faction;
        foreach (var pawn in map.mapPawns.SpawnedPawnsInFaction(faction))
            if (pawn.RaceProps.Humanlike)
                foreach (var colony in colonies)
                    if (GenHostility.IsActiveThreatTo(pawn, colony, ignoreHives: true, canBeFogged: fogged))
                        return false;

        __result = true;
        return false;
    }
}

[HarmonyPatch(typeof(TimedDetectionRaids), nameof(TimedDetectionRaids.CompTickInterval))]
static class BattlefieldDetection
{
    static void Prefix(TimedDetectionRaids __instance, int delta, ref FactionMapScope __state)
    {
        if (!PlayerRelations.Active || __instance.parent is not MapParent { Map: { } map } ||
            PlayerRelations.Player(Faction.OfPlayer)) return;

        bool Due(int ticks) => ticks > 0 && ticks <= delta;
        if (!Due(__instance.ticksLeftTillNotifyPlayer) && !Due(__instance.TicksLeftToSendRaids)) return;

        var colony = Battlefield.Colonies(map).FirstOrDefault();
        if (colony != null)
            __state = new FactionMapScope(map, colony);
    }

    static void Finalizer(FactionMapScope __state) => __state?.Dispose();
}

[HarmonyPatch(typeof(TimedDetectionRaids), nameof(TimedDetectionRaids.NotifyPlayer))]
static class BattlefieldCountdownLetter
{
    static void Prefix(TimedDetectionRaids __instance, out SharedBattlefieldNotifications.Notice __state)
    {
        __state = SharedBattlefieldNotifications.current;
        if (SharedBattlefieldNotifications.Active && __instance.parent is MapParent { Map: { } map })
            SharedBattlefieldNotifications.current = new(map);
    }

    static void Finalizer(SharedBattlefieldNotifications.Notice __state) => SharedBattlefieldNotifications.current = __state;
}
