using System;
using System.Collections.Generic;
using System.Linq;
using RimWorld;
using RimWorld.Planet;
using Verse;

namespace Multiplayer.Client.Factions;

// Captures only the state owned by one creation command. Never rewind IDs or
// remove pre-existing things. Rollback failures are reported, not called safe.
sealed class SharedMapCreationRollback
{
    internal readonly List<Thing> things = new();
    readonly HashSet<Faction> factions = new(Find.FactionManager.AllFactionsListForReading);
    readonly HashSet<Ideo> ideos = new(Find.IdeoManager.IdeosListForReading);
    readonly HashSet<Pawn> worldPawns = new(Find.WorldPawns.AllPawnsAliveOrDead);
    readonly HashSet<int> worldData = new(Multiplayer.WorldComp.factionData.Keys);
    readonly Dictionary<Map, HashSet<int>> mapData = Find.Maps.ToDictionary(m => m, m => new HashSet<int>(m.MpComp().factionData.Keys));
    readonly Dictionary<Map, HashSet<int>> customData = Find.Maps.ToDictionary(m => m, m => new HashSet<int>(m.MpComp().customFactionData.Keys));
    readonly HashSet<string> references = new(ScribeUtil.sharedCrossRefs.allObjectsByLoadID.Keys, StringComparer.Ordinal);
    readonly HashSet<SharedMapFactionStart> starts = new(Find.World.GetComponent<SharedMapFactionStarts>().starts);
    readonly Action restoreOwners = ColonyOwnership.Instance.Snapshot();
    readonly Action restoreOffers = PlayerRelations.Current.offers.Snapshot();
    readonly List<(Faction a, Faction b, FactionRelationKind kind)> relations = PlayerRelations.Pairs()
        .Select(p => (p.Item1, p.Item2, p.Item1.RelationKindWith(p.Item2))).ToList();
    readonly List<Action> restoreLetters = Multiplayer.WorldComp.factionData.Values
        .Select(data => FactionLetterStack.Snapshot(data.history)).ToList();
    readonly List<Letter> queued = Find.LetterStack.letterQueue.ToList();
    readonly HashSet<MultiplayerMapComp> mapComps = new(Multiplayer.game.mapComps);
    readonly HashSet<AsyncTimeComp> timeComps = new(Multiplayer.game.asyncTimeComps);
    readonly int callbacks = LongEventHandler.toExecuteWhenFinished.Count;
    readonly HashSet<Settlement> settlements = new(Find.WorldObjects.Settlements);
    readonly Map map;
    readonly bool[] fog;
    readonly HashSet<Thing> preexistingThings;

    internal SharedMapCreationRollback(Map map)
    {
        this.map = map;
        fog = new bool[map?.cellIndices.NumGridCells ?? 0];
        for (int i = 0; i < fog.Length; i++)
            fog[i] = map.fogGrid.fogGrid.IsSet(i);
        preexistingThings = new HashSet<Thing>(Find.Maps.SelectMany(m => m.listerThings.AllThings).Concat(worldPawns));
        foreach (var thing in preexistingThings.ToList())
            if (thing is IThingHolder holder)
                preexistingThings.UnionWith(ThingOwnerUtility.GetAllThingsRecursively(holder));
    }

    internal void Track(Thing thing)
    {
        if (thing == null || preexistingThings.Contains(thing))
            throw new InvalidOperationException("Starting things must be newly created objects.");
        things.Add(thing);
    }

    internal void Rollback()
    {
        var errors = new List<Exception>();
        void Attempt(Action action)
        {
            try { action(); }
            catch (Exception error) { errors.Add(error); }
        }

        Attempt(restoreOwners);
        Attempt(restoreOffers);
        foreach (var (a, b, kind) in relations)
            Attempt(() =>
            {
                if (a.RelationKindWith(b) == kind && b.RelationKindWith(a) == kind) return;
                RelationOffers.Set(a, b, kind);
                PlayerRelations.Refresh(a, b);
            });

        var directory = ScribeUtil.sharedCrossRefs.allObjectsByLoadID;
        var owned = new HashSet<Thing>(things);
        foreach (var item in directory.Where(kv => !references.Contains(kv.Key)).Select(kv => kv.Value).OfType<Thing>())
            owned.Add(item);
        foreach (var pawn in Find.WorldPawns.AllPawnsAliveOrDead.Where(p => !worldPawns.Contains(p)).ToList())
            owned.Add(pawn);
        foreach (var item in owned.ToList())
            if (item is IThingHolder holder)
                Attempt(() => owned.UnionWith(ThingOwnerUtility.GetAllThingsRecursively(holder)));
        owned.ExceptWith(preexistingThings);

        foreach (var thing in owned.OrderByDescending(t => t.thingIDNumber))
        {
            Attempt(() =>
            {
                var ownerMap = thing.MapHeld;
                var owner = thing.Faction ?? RwSerialization.GetAnyParent<Pawn>(thing)?.Faction ?? Faction.OfPlayer;
                ownerMap.PushFaction(owner, force: true);
                try
                {
                    if (thing.Spawned)
                        thing.DeSpawn();
                    thing.holdingOwner?.Remove(thing);
                    if (thing is Pawn pawn)
                    {
                        if (Find.WorldPawns.Contains(pawn))
                            Find.WorldPawns.RemovePawn(pawn);
                        pawn.Discard(silentlyRemoveReferences: true);
                    }
                    else if (!thing.Destroyed)
                        thing.Destroy(DestroyMode.Vanish);
                }
                finally { ownerMap.PopFaction(); }
            });
            Attempt(() =>
            {
                if (Multiplayer.ThingsById.TryGetValue(thing.thingIDNumber, out var registered) && ReferenceEquals(registered, thing))
                    Multiplayer.ThingsById.Unregister(thing);
                ScribeUtil.sharedCrossRefs.Unregister(thing);
            });
        }

        foreach (var added in Find.Maps.Where(m => !mapData.ContainsKey(m)).ToList())
            Attempt(() => Current.Game.DeinitAndRemoveMap(added, notifyPlayer: false));
        Multiplayer.game.mapComps.RemoveAll(c => !mapComps.Contains(c));
        Multiplayer.game.asyncTimeComps.RemoveAll(c => !timeComps.Contains(c));
        foreach (var added in Find.WorldObjects.Settlements.Where(s => !settlements.Contains(s)).ToList())
            Attempt(() => Find.WorldObjects.Remove(added));

        foreach (var faction in Find.FactionManager.AllFactionsListForReading.Where(f => !factions.Contains(f)).ToList())
            Attempt(() =>
            {
                foreach (var existingMap in Find.Maps)
                    existingMap.attackTargetsCache.Notify_FactionRemoved(faction);
                ColonyKits.Set(faction, null);
                faction.RemoveAllRelations();
                Find.FactionManager.allFactions.Remove(faction);
                Find.FactionManager.toRemove.Remove(faction);
            });
        Attempt(() =>
        {
            var current = Faction.OfPlayer;
            Find.FactionManager.RecacheFactions();
            FactionContext.Set(current);
        });
        foreach (int id in Multiplayer.WorldComp.factionData.Keys.Where(id => !worldData.Contains(id)).ToList())
            Multiplayer.WorldComp.factionData.Remove(id);
        foreach (var existingMap in mapData.Keys)
        {
            foreach (int id in existingMap.MpComp().factionData.Keys.Where(id => !mapData[existingMap].Contains(id)).ToList())
                existingMap.MpComp().factionData.Remove(id);
            foreach (int id in existingMap.MpComp().customFactionData.Keys.Where(id => !customData[existingMap].Contains(id)).ToList())
                existingMap.MpComp().customFactionData.Remove(id);
            existingMap.MpComp().InvalidateResidents();
        }
        foreach (var ideo in Find.IdeoManager.IdeosListForReading.Where(i => !ideos.Contains(i)).ToList())
        {
            Find.IdeoManager.IdeosListForReading.Remove(ideo);
            Find.IdeoManager.toRemove.Remove(ideo);
        }
        foreach (var key in directory.Keys.Where(k => !references.Contains(k)).ToList())
            directory.Remove(key);
        Find.World.GetComponent<SharedMapFactionStarts>().starts.RemoveAll(s => !starts.Contains(s));
        foreach (var ideo in ideos)
            Attempt(() => ideo.RecacheColonistBelieverCount());
        Attempt(() =>
        {
            if (map == null) return;
            for (int i = 0; i < fog.Length; i++)
                map.fogGrid.fogGrid.Set(i, fog[i]);
            Rand.PushState();
            try { map.mapDrawer.RegenerateEverythingNow(); }
            finally { Rand.PopState(); }
        });
        foreach (var restore in restoreLetters)
            Attempt(restore);
        Find.LetterStack.letterQueue.Clear();
        Find.LetterStack.letterQueue.AddRange(queued);
        var pending = LongEventHandler.toExecuteWhenFinished;
        if (pending.Count > callbacks)
            pending.RemoveRange(callbacks, pending.Count - callbacks);
        if (errors.Count != 0)
            throw new AggregateException("Shared-map faction rollback was incomplete.", errors);
    }
}
