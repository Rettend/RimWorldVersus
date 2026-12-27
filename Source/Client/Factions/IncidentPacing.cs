using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using Verse;

namespace Multiplayer.Client.Factions;

[HarmonyPatch(typeof(IncidentCycleUtility), nameof(IncidentCycleUtility.IncidentCountThisInterval))]
internal static class ColonyIncidentCycle
{
    static void Prefix(ref int randSeedSalt)
    {
        if (Multiplayer.Client != null && Multiplayer.game?.gameComp?.multifaction == true)
            randSeedSalt = Gen.HashCombineInt(randSeedSalt, Faction.OfPlayer.loadID);
    }
}

[HarmonyPatch(typeof(IncidentQueue), nameof(IncidentQueue.IncidentQueueTick))]
internal static class WorldIncidentQueue
{
    static bool Prefix() => Multiplayer.Client == null || Multiplayer.game?.gameComp?.multifaction != true ||
        AsyncTimeComp.tickingMap == null;
}

internal static class IncidentPacing
{
    internal static bool Allow(FiringIncident incident)
    {
        if (Multiplayer.Client == null || Multiplayer.game?.gameComp?.multifaction != true)
            return true;
        var faction = Faction.OfPlayer;
        if (FactionElimination.IsEliminated(faction))
            return false;
        if (incident.parms.quest != null || incident.sourceQuestPart != null ||
            incident.def.gameCondition == null && incident.def.Worker is not
                (IncidentWorker_MakeGameCondition or IncidentWorker_Flashstorm or IncidentWorker_PsychicEmanation or
                 IncidentWorker_SeasonalFlooding or IncidentWorker_LavaFlow or IncidentWorker_LavaEmergence or
                 IncidentWorker_CropBlight or IncidentWorker_AnimalInsanityMass or IncidentWorker_HerdMigration))
            return true;

        var map = incident.parms.target as Map;
        if (map == null && incident.parms.target is not World)
            return true;

        int count = 0;
        int index = -1;
        foreach (var id in Multiplayer.WorldComp.factionData.Keys)
        {
            var candidate = Find.FactionManager.GetById(id);
            if (candidate == null || candidate == Multiplayer.WorldComp.spectatorFaction ||
                map != null && !EligibleOnMap(candidate, map) ||
                FactionElimination.IsEliminated(candidate))
                continue;
            if (candidate == faction)
                index = count;
            count++;
        }

        return count == 0 || index == Find.TickManager.TicksGame / GenDate.TicksPerDay % count;
    }

    private static bool EligibleOnMap(Faction faction, Map map) =>
        map.ParentFaction is { IsPlayer: true } owner
            ? owner == faction || SharedMapIncidentContext.IsSharedResident(map, faction)
            : SharedMapFactionArrival.IsFactionMap(faction, map);
}
