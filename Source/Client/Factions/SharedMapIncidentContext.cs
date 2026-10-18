using System;
using System.Runtime.CompilerServices;
using RimWorld;
using RimWorld.Planet;
using Verse;
using Verse.AI.Group;

namespace Multiplayer.Client.Factions;

// The NPC faction still owns its pawns and Lord. This association identifies
// the colony whose native incident created them, not their faction or host.
internal static class SharedMapIncidentContext
{
    private sealed class Receiver
    {
        internal Faction faction;
    }

    private static readonly ConditionalWeakTable<Lord, Receiver> receivers = new();

    [ThreadStatic] private static Scope current;

    // Deliberately no fallback to OfPlayer, ParentFaction or the local client.
    // Destination adapters may only use an explicitly tracked execution scope.
    internal static Faction ReceivingFaction(Map map) =>
        map != null && current?.map == map ? current.faction : null;

    internal static bool IsSharedResident(Map map, Faction faction)
    {
        if (Multiplayer.Client == null || Multiplayer.game?.gameComp?.multifaction != true ||
            faction?.IsPlayer != true || faction.defeated ||
            faction == Multiplayer.game.worldComp?.spectatorFaction ||
            map == null || map.Disposed || map.IsPocketMap ||
            map.info?.parent is not Settlement settlement || settlement.def?.canBePlayerHome != true ||
            settlement.Faction?.IsPlayer != true || Find.Maps?.Contains(map) != true || Find.World == null)
            return false;

        var starts = Find.World.GetComponent<SharedMapFactionStarts>()?.starts;
        if (starts == null)
            return false;

        bool hasOtherResident = false;
        bool isResident = faction == settlement.Faction;
        foreach (var start in starts)
        {
            if (start == null || start.mapId != map.uniqueID || start.factionId == settlement.Faction.loadID)
                continue;

            var resident = Find.FactionManager.GetById(start.factionId);
            if (resident?.IsPlayer != true || resident.defeated || resident == Multiplayer.game.worldComp?.spectatorFaction)
                continue;

            hasOtherResident = true;
            if (resident == faction)
                isResident = true;
        }

        // In particular, leave an ordinary owner-only settlement unchanged.
        return hasOtherResident && isResident;
    }

    internal static Scope EnterIncident(IncidentWorker worker, IncidentParms parms)
    {
        if (worker.def != IncidentDefOf.VisitorGroup && worker.def != IncidentDefOf.RaidEnemy)
            return Suppress();

        var map = parms.target as Map;
        var faction = Faction.OfPlayerSilentFail;
        return IsSharedResident(map, faction) ? new Scope(map, faction, parms) : Suppress();
    }

    internal static void CaptureLord(LordManager manager, Lord lord)
    {
        // Only a native worker's direct creation scope can establish ownership.
        // Never mistake parms.faction / Lord.faction (the NPC source) for the receiver.
        if (current?.incidentParms == null || current.map != manager.map ||
            lord?.faction == null || lord.faction.IsPlayer || lord.faction != current.incidentParms.faction)
            return;

        receivers.GetValue(lord, _ => new Receiver()).faction = current.faction;
    }

    internal static Scope EnterLord(Lord lord)
    {
        if (lord?.lordManager != null && receivers.TryGetValue(lord, out var receiver) &&
            lord.faction?.IsPlayer == false && IsSharedResident(lord.Map, receiver.faction))
            return new Scope(lord.Map, receiver.faction);

        return Suppress();
    }

    internal static Scope EnterPawn(Pawn pawn)
    {
        // Captured/recruited pawns and pawns transferred to another Lord no
        // longer inherit the old incident. The current native Lord is authoritative.
        if (pawn?.Spawned == true && pawn.Faction?.IsPlayer == false && pawn.lord?.faction == pawn.Faction &&
            pawn.lord.Map == pawn.Map)
            return EnterLord(pawn.lord);

        return Suppress();
    }

    // A nested untracked pawn/Lord must not borrow a different group's receiver.
    private static Scope Suppress() => current == null ? null : new Scope(null, null);

    internal static void ExposeReceiver(Lord lord)
    {
        // Each Lord is deep-saved in its native map. A separate faction reference
        // follows the same cross-reference passes during saves and map/rejoin loads.
        // Old saves deliberately remain untracked: their receiver cannot be inferred.
        if (Scribe.mode == LoadSaveMode.Saving &&
            (!receivers.TryGetValue(lord, out var saved) || saved.faction == null))
            return;
        if (Scribe.mode is not (LoadSaveMode.Saving or LoadSaveMode.LoadingVars or LoadSaveMode.ResolvingCrossRefs))
            return;

        var receiver = receivers.GetValue(lord, _ => new Receiver());
        Scribe_References.Look(ref receiver.faction, "mpSharedIncidentReceivingFaction");
    }

    internal sealed class Scope : IDisposable
    {
        internal readonly Map map;
        internal readonly Faction faction;
        internal readonly IncidentParms incidentParms;

        private readonly Scope parent;
        private readonly Faction previousMapFaction;
        private readonly Faction previousWorldFaction;
        private bool pushed;
        private bool disposed;

        internal Scope(Map map, Faction faction, IncidentParms incidentParms = null)
        {
            this.map = map;
            this.faction = faction;
            this.incidentParms = incidentParms;
            parent = current;

            if (faction != null)
            {
                // Native pawn/job/Lord calls nest frequently. Keep a frame (so
                // nested creation cannot be mistaken for the worker itself),
                // but avoid swapping the same managers again.
                if (parent?.map == map && parent.faction == faction && Faction.OfPlayerSilentFail == faction)
                {
                    current = this;
                    return;
                }

                // The world storyteller pass need not have selected this map's
                // managers. Remember their actual context, not just OfPlayer.
                var mapComp = map.MpComp();
                if (mapComp != null)
                    foreach (var entry in mapComp.factionData)
                        if (ReferenceEquals(entry.Value.designationManager, map.designationManager))
                        {
                            previousMapFaction = Find.FactionManager.GetById(entry.Key);
                            break;
                        }

                var worldComp = Multiplayer.WorldComp;
                if (worldComp != null)
                    foreach (var entry in worldComp.factionData)
                        if (ReferenceEquals(entry.Value.storyteller, Current.Game.storyteller))
                        {
                            previousWorldFaction = Find.FactionManager.GetById(entry.Key);
                            break;
                        }

                try
                {
                    // Force also applies the receiving map's managers when the
                    // surrounding native storyteller already selected OfPlayer.
                    map.PushFaction(faction, force: true);
                    pushed = true;
                }
                catch
                {
                    // PushFaction pushes before applying managers; unwind even
                    // when one of those setters fails during a partial load.
                    RestoreFaction();
                    throw;
                }
            }

            current = this;
        }

        public void Dispose()
        {
            if (disposed)
                return;
            disposed = true;
            try
            {
                if (pushed)
                    RestoreFaction();
            }
            finally
            {
                current = parent;
            }
        }

        private void RestoreFaction()
        {
            try
            {
                map.PopFaction();
            }
            finally
            {
                try
                {
                    if (previousWorldFaction != null)
                        Multiplayer.WorldComp?.SetFaction(previousWorldFaction);
                }
                finally
                {
                    if (previousMapFaction != null)
                        map.MpComp()?.SetFaction(previousMapFaction);
                }
            }
        }
    }
}
