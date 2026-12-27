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

    private sealed class ManagerFaction
    {
        internal int id;
    }

    // SortedDictionary's enumerator allocates its traversal stack. Resolve a
    // manager only once, then validate the association against the live data.
    private static readonly ConditionalWeakTable<object, ManagerFaction> mapFactions = new();
    private static readonly ConditionalWeakTable<object, ManagerFaction> worldFactions = new();

    [ThreadStatic] private static Frame current;
    [ThreadStatic] private static Frame available;

    // Deliberately no fallback to OfPlayer, ParentFaction or the local client.
    // Destination adapters may only use an explicitly tracked execution scope.
    internal static Faction ReceivingFaction(Map map) =>
        map != null && current?.map == map ? current.faction : null;

    private static Settlement ReceivingSettlement(Map map, Faction faction)
    {
        if (Multiplayer.Client == null || Multiplayer.game?.gameComp?.multifaction != true ||
            faction?.IsPlayer != true || faction.defeated ||
            faction == Multiplayer.game.worldComp?.spectatorFaction ||
            map == null || map.Disposed || map.IsPocketMap ||
            map.info?.parent is not Settlement settlement || settlement.def?.canBePlayerHome != true ||
            settlement.Faction?.IsPlayer != true || Find.Maps?.Contains(map) != true || Find.World == null)
            return null;

        return settlement;
    }

    internal static bool IsSharedResident(Map map, Faction faction)
    {
        var settlement = ReceivingSettlement(map, faction);
        if (settlement == null)
            return false;

        var starts = Find.World.GetComponent<SharedMapFactionStarts>()?.starts;
        if (starts == null)
            return false;

        bool owner = faction == settlement.Faction;
        foreach (var start in starts)
        {
            if (start == null || start.mapId != map.uniqueID || start.factionId == settlement.Faction.loadID)
                continue;

            // A non-owner's own valid start proves both residence and sharing.
            // Do not resolve every unrelated resident before finding that start.
            if (!owner)
            {
                if (start.factionId == faction.loadID && Find.FactionManager.GetById(start.factionId) == faction)
                    return true;
                continue;
            }

            var resident = Find.FactionManager.GetById(start.factionId);
            if (resident?.IsPlayer != true || resident.defeated || resident == Multiplayer.game.worldComp?.spectatorFaction)
                continue;

            return true;
        }

        // In particular, leave an ordinary owner-only settlement unchanged.
        return false;
    }

    internal static Scope EnterIncident(IncidentWorker worker, IncidentParms parms)
    {
        if (worker.def != IncidentDefOf.VisitorGroup && worker.def != IncidentDefOf.RaidEnemy &&
            worker.def != IncidentDefOf.TraderCaravanArrival)
            return Suppress();

        var map = parms.target as Map;
        var faction = Faction.OfPlayerSilentFail;
        return IsSharedResident(map, faction) ? Enter(map, faction, parms) : Suppress();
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
        if (lord?.lordManager != null && lord.LordJob is LordJob_BestowingCeremony ceremony &&
            ceremony.target?.Faction is { } recipient && IsSharedResident(lord.Map, recipient))
            return Enter(lord.Map, recipient, lord: lord);

        // Rituals (including anima linking) can have no organizer pawn. The saved Lord faction created the gathering.
        if (Multiplayer.Client != null && Multiplayer.game?.gameComp?.multifaction == true &&
            lord?.lordManager != null && lord.faction is { IsPlayer: true, defeated: false } owner &&
            owner != Multiplayer.WorldComp?.spectatorFaction && lord.Map is { Disposed: false } map &&
            map.MpComp()?.factionData.ContainsKey(owner.loadID) == true &&
            Multiplayer.WorldComp?.factionData.ContainsKey(owner.loadID) == true)
            return Enter(map, owner, lord: lord);

        if (lord?.lordManager != null && receivers.TryGetValue(lord, out var receiver) &&
            lord.faction?.IsPlayer == false &&
            // Tick -> job tracker and Lord -> signal callbacks are one native
            // execution. Reuse its residency decision, not a creation frame or
            // another group's context. An outer entry always validates afresh.
            (current?.lord == lord && current.map == lord.Map && current.faction == receiver.faction &&
                ReceivingSettlement(lord.Map, receiver.faction) != null ||
                IsSharedResident(lord.Map, receiver.faction)))
            return Enter(lord.Map, receiver.faction, lord: lord);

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
    internal static Scope Suppress() => current == null ? default : Enter(null, null);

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

    internal static Scope Enter(Map map, Faction faction, IncidentParms incidentParms = null, Lord lord = null)
    {
        var frame = available;
        if (frame == null)
            frame = new Frame();
        else
            available = frame.parent;

        frame.parent = current;
        frame.map = map;
        frame.faction = faction;
        frame.incidentParms = incidentParms;
        frame.lord = lord;
        frame.generation++;
        frame.active = true;
        try
        {
            frame.Apply();
            current = frame;
            return new Scope(frame);
        }
        catch
        {
            frame.Release();
            throw;
        }
    }

    internal readonly struct Scope : IDisposable
    {
        private readonly Frame frame;
        private readonly ulong generation;

        internal Scope(Frame frame)
        {
            this.frame = frame;
            generation = frame.generation;
        }

        public void Dispose()
        {
            // Copies and stale Harmony state cannot dispose a recycled frame.
            if (frame == null || !frame.active || frame.generation != generation)
                return;
            if (current != frame)
                throw new InvalidOperationException("Incident scopes must be disposed in reverse entry order.");

            frame.active = false;
            try
            {
                if (frame.pushed)
                    frame.RestoreFaction();
            }
            finally
            {
                current = frame.parent;
                frame.Release();
            }
        }
    }

    internal sealed class Frame
    {
        internal Map map;
        internal Faction faction;
        internal IncidentParms incidentParms;
        internal Lord lord;
        internal Frame parent;
        internal ulong generation;
        internal bool active;
        internal bool pushed;
        private Faction previousMapFaction;
        private Faction previousWorldFaction;

        internal void Apply()
        {
            if (faction != null)
            {
                // Native pawn/job/Lord calls nest frequently. Keep a frame (so
                // nested creation cannot be mistaken for the worker itself),
                // but avoid swapping managers already selected for the receiver.
                var mapComp = map.MpComp();
                var worldComp = Multiplayer.WorldComp;
                if (parent?.map == map && parent.faction == faction && Faction.OfPlayerSilentFail == faction &&
                    (mapComp == null || mapComp.factionData.TryGetValue(faction.loadID, out var mapData) &&
                        ReferenceEquals(mapData.designationManager, map.designationManager)) &&
                    (worldComp == null || worldComp.factionData.TryGetValue(faction.loadID, out var worldData) &&
                        ReferenceEquals(worldData.storyteller, Current.Game.storyteller)))
                    return;

                // The world storyteller pass need not have selected this map's
                // managers. Remember their actual context, not just OfPlayer.
                if (mapComp != null)
                {
                    var manager = map.designationManager;
                    if (manager != null && mapFactions.TryGetValue(manager, out var cached) &&
                        mapComp.factionData.TryGetValue(cached.id, out var data) && ReferenceEquals(data.designationManager, manager))
                        previousMapFaction = Find.FactionManager.GetById(cached.id);
                    else
                    {
                        foreach (var entry in mapComp.factionData)
                            if (ReferenceEquals(entry.Value.designationManager, manager))
                            {
                                previousMapFaction = Find.FactionManager.GetById(entry.Key);
                                if (manager != null)
                                {
                                    mapFactions.Remove(manager);
                                    mapFactions.Add(manager, new ManagerFaction { id = entry.Key });
                                }
                                break;
                            }
                    }
                }

                if (worldComp != null)
                {
                    var manager = Current.Game.storyteller;
                    if (manager != null && worldFactions.TryGetValue(manager, out var cached) &&
                        worldComp.factionData.TryGetValue(cached.id, out var data) && ReferenceEquals(data.storyteller, manager))
                        previousWorldFaction = Find.FactionManager.GetById(cached.id);
                    else
                    {
                        foreach (var entry in worldComp.factionData)
                            if (ReferenceEquals(entry.Value.storyteller, manager))
                            {
                                previousWorldFaction = Find.FactionManager.GetById(entry.Key);
                                if (manager != null)
                                {
                                    worldFactions.Remove(manager);
                                    worldFactions.Add(manager, new ManagerFaction { id = entry.Key });
                                }
                                break;
                            }
                    }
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
        }

        internal void Release()
        {
            active = false;
            pushed = false;
            map = null;
            faction = previousMapFaction = previousWorldFaction = null;
            incidentParms = null;
            lord = null;
            parent = available;
            available = this;
        }

        internal void RestoreFaction()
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
