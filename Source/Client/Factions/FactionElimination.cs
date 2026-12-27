using RimWorld;
using RimWorld.Planet;
using Verse;

namespace Multiplayer.Client.Factions;

internal static class FactionElimination
{
    internal sealed class Creation : System.IDisposable
    {
        private static Faction current;
        private readonly Faction previous = current;

        internal Creation(Faction faction) => current = faction;
        internal static bool Active(Faction faction) => faction == current;
        public void Dispose() => current = previous;
    }

    internal static bool IsEliminated(Faction faction, bool forRestart = false)
    {
        if (Multiplayer.Client == null || Multiplayer.game?.gameComp?.multifaction != true ||
            faction?.IsPlayer != true || faction == Multiplayer.WorldComp.spectatorFaction ||
            Current.ProgramState != ProgramState.Playing || Creation.Active(faction) ||
            FactionCreator.generatingMap || !Multiplayer.WorldComp.factionData.ContainsKey(faction.loadID))
            return false;

        if (ColonyOwnership.Instance.Retired(faction.loadID))
            return true;
        foreach (var pawn in PawnsFinder.AllMapsCaravansAndTravellingTransporters_Alive)
            if (Captivity.Survivor(pawn, faction, forRestart))
                return false;
        foreach (var pawn in Find.WorldPawns.AllPawnsAlive)
            if (Captivity.Survivor(pawn, faction, forRestart))
                return false;
        if (Find.CurrentGravship != null)
            foreach (var pawn in Find.CurrentGravship.Pawns)
                if (Captivity.Survivor(pawn, faction, forRestart))
                    return false;
        return true;
    }

    internal static bool OtherColonyNeeds(Map map, Faction actor)
    {
        if (!PlayerRelations.Active || map == null) return false;

        foreach (var pawn in map.mapPawns.AllPawns)
        {
            if (pawn.Dead || pawn.Destroyed || !pawn.RaceProps.Humanlike) continue;
            var home = pawn.IsSlave ? pawn.SlaveFaction : pawn.Faction;
            if (home != actor && PlayerRelations.Participating(home)) return true;
            var owner = Captivity.Captor(pawn);
            if (owner != actor && PlayerRelations.Participating(owner)) return true;
        }

        foreach (var id in map.MpComp().factionData.Keys)
        {
            var faction = Find.FactionManager.GetById(id);
            if (faction != actor && SharedMapIncidentContext.IsSharedResident(map, faction) && !IsEliminated(faction))
                return true;
        }
        return false;
    }
}
