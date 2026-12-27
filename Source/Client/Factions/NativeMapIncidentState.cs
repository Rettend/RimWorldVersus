using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Runtime.ExceptionServices;
using HarmonyLib;
using RimWorld;
using Verse;

namespace Multiplayer.Client.Factions;

// Keep the native managers, their save formats, recount intervals and formulas.
// Only their owning faction and the map fields which select them are different.
internal static class NativeMapIncidentState
{
    private sealed class ManagerOwner(MultiplayerMapComp comp, int factionId)
    {
        internal readonly System.WeakReference<MultiplayerMapComp> comp = new(comp);
        internal readonly int factionId = factionId;
    }

    private static readonly ConditionalWeakTable<ZoneManager, FactionMapData> selections = new();
    private static readonly ConditionalWeakTable<DamageWatcher, ManagerOwner> damageOwners = new();
    private static readonly ConditionalWeakTable<WealthWatcher, ManagerOwner> wealthOwners = new();

    // Capturing/loading native fields can precede the first MP manager selection.
    internal static void RegisterManagers(FactionMapData data)
    {
        if (data.map.MpComp() is { } comp)
            RegisterManagers(comp, data);
    }

    internal static void RegisterMapManagers(MultiplayerMapComp comp)
    {
        foreach (var data in comp.factionData.Values)
            RegisterManagers(comp, data);
    }

    // Also called whenever native map fields are selected, including after load.
    // Weak keys must not turn def-owned workers or pooled scopes into map roots.
    internal static void RegisterManagers(MultiplayerMapComp comp, FactionMapData data)
    {
        if (data.zoneManager != null && (!selections.TryGetValue(data.zoneManager, out var selected) || selected != data))
        {
            // Loading can wrap the same native managers in a new faction node.
            selections.Remove(data.zoneManager);
            selections.Add(data.zoneManager, data);
        }

        ManagerOwner owner = null;
        if (data.damageWatcher != null && (!damageOwners.TryGetValue(data.damageWatcher, out var damageOwner) ||
            damageOwner.factionId != data.factionId || !damageOwner.comp.TryGetTarget(out var damageComp) || damageComp != comp))
        {
            damageOwners.Remove(data.damageWatcher);
            damageOwners.Add(data.damageWatcher, owner = new ManagerOwner(comp, data.factionId));
        }
        if (data.wealthWatcher != null && (!wealthOwners.TryGetValue(data.wealthWatcher, out var wealthOwner) ||
            wealthOwner.factionId != data.factionId || !wealthOwner.comp.TryGetTarget(out var wealthComp) || wealthComp != comp))
        {
            wealthOwners.Remove(data.wealthWatcher);
            wealthOwners.Add(data.wealthWatcher, owner ?? new ManagerOwner(comp, data.factionId));
        }
    }

    internal static FactionMapData SelectedManagers(MultiplayerMapComp comp)
    {
        FactionMapData selected = null;
        if (comp.map.zoneManager != null && selections.TryGetValue(comp.map.zoneManager, out var cached) &&
            comp.factionData.TryGetValue(cached.factionId, out var current) && current.zoneManager == comp.map.zoneManager)
        {
            // A load can replace a faction wrapper without selecting it first.
            if (cached != current)
                RegisterManagers(comp, current);
            return current;
        }

        // Loading/capturing a native map can precede its first SetFactionData.
        // Only this cold path needs a reverse lookup; ticks use the weak index.
        foreach (var data in comp.factionData.Values)
        {
            RegisterManagers(comp, data);
            if (data.zoneManager == comp.map.zoneManager)
                selected = data;
        }
        return selected;
    }

    internal static MultiplayerMapComp DamageMap(DamageWatcher watcher)
    {
        if (!damageOwners.TryGetValue(watcher, out var owner) || !owner.comp.TryGetTarget(out var comp))
            return null;
        if (comp.factionData.TryGetValue(owner.factionId, out var current) && current.damageWatcher == watcher)
            return comp;

        // Legacy conversion can transfer a watcher to another faction wrapper.
        // A stale entry needs only this map's cold lookup, never an all-map scan.
        foreach (var data in comp.factionData.Values)
            if (data.damageWatcher == watcher)
            {
                RegisterManagers(comp, data);
                return comp;
            }
        return null;
    }

    internal static bool IsSelected(Map map, FactionMapData data) =>
        map.designationManager == data.designationManager && map.areaManager == data.areaManager &&
        map.zoneManager == data.zoneManager && map.planManager == data.planManager &&
        map.storyState == data.storyState && map.damageWatcher == data.damageWatcher && map.wealthWatcher == data.wealthWatcher &&
        map.dangerWatcher == data.dangerWatcher &&
        map.haulDestinationManager == data.haulDestinationManager && map.listerHaulables == data.listerHaulables &&
        map.resourceCounter == data.resourceCounter && map.listerFilthInHomeArea == data.listerFilthInHomeArea &&
        map.listerMergeables == data.listerMergeables;

    internal static void RestoreLegacyOwner(MultiplayerMapComp comp, int savedFactionId)
    {
        if (!comp.factionData.TryGetValue(savedFactionId, out var saved) ||
            comp.map.ParentFaction is not { IsPlayer: true } owner ||
            owner.loadID == savedFactionId ||
            !comp.factionData.TryGetValue(owner.loadID, out var ownerData))
            return;

        ownerData.storyState = saved.storyState;
        ownerData.damageWatcher = saved.damageWatcher;
        saved.storyState = new StoryState(comp.map);
        saved.damageWatcher = new DamageWatcher();
        comp.SetFactionData(saved);
    }

    internal static Faction WealthFaction(WealthWatcher watcher)
    {
        if (wealthOwners.TryGetValue(watcher, out var owner) && owner.comp.TryGetTarget(out var registered) &&
            registered.factionData.TryGetValue(owner.factionId, out var current) && current.wealthWatcher == watcher)
            return Find.FactionManager.GetById(owner.factionId);

        var comp = watcher.map.MpComp();
        if (comp != null)
            foreach (var data in comp.factionData.Values)
            {
                RegisterManagers(comp, data);
                if (data.wealthWatcher == watcher)
                    return Find.FactionManager.GetById(data.factionId);
            }
        return null;
    }

    internal static MapManagersScope EnterMapManagers(Map map, Faction faction) => MapManagersScope.Enter(map?.MpComp(), faction);

    internal static MapManagersScope PreserveMapManagers(Map map) => MapManagersScope.Enter(map?.MpComp(), null, preserve: true);

    internal static AllMapManagersScope EnterAllMapManagers(Faction faction) => AllMapManagersScope.Enter(faction);

    internal static WealthRecountScope EnterWealthRecount(WealthWatcher watcher) => WealthRecountScope.Enter(watcher);

    internal sealed class WealthRecountScope : IDisposable
    {
        [ThreadStatic] private static WealthRecountScope available;
        private WealthRecountScope next;
        private bool multiplayer;
        private AllMapManagersScope maps;
        private bool disposed;

        internal static WealthRecountScope Enter(WealthWatcher watcher)
        {
            var scope = available ?? new WealthRecountScope();
            available = scope.next;
            scope.next = null;
            scope.disposed = false;
            scope.multiplayer = Multiplayer.Client != null;
            var faction = scope.multiplayer ? WealthFaction(watcher) ?? watcher.map.ParentFaction : watcher.map.ParentFaction;
            bool pushed = false;
            try
            {
                if (scope.multiplayer)
                    FactionExtensions.PushFaction(null, faction, force: true);
                else
                    FactionContext.Push(faction);
                pushed = true;
                // Native recount also reads source-linked pocket maps. Select
                // this faction's watcher there, not the pocket map owner's cache.
                if (scope.multiplayer)
                    scope.maps = EnterAllMapManagers(faction);
                return scope;
            }
            catch
            {
                if (pushed)
                    scope.PopFaction();
                scope.Release();
                throw;
            }
        }

        public void Dispose()
        {
            if (disposed)
                return;
            disposed = true;

            try
            {
                maps?.Dispose();
            }
            finally
            {
                try { PopFaction(); }
                finally { Release(); }
            }
        }

        private void Release()
        {
            maps = null;
            disposed = true;
            next = available;
            available = this;
        }

        private void PopFaction()
        {
            if (multiplayer)
                FactionExtensions.PopFaction();
            else
                FactionContext.Pop();
        }
    }

    internal sealed class MapManagersScope : IDisposable
    {
        [ThreadStatic] private static MapManagersScope available;
        private MapManagersScope next;
        private MultiplayerMapComp comp;
        private FactionMapData previous;

        internal static MapManagersScope Enter(MultiplayerMapComp comp, Faction faction, bool preserve = false)
        {
            FactionMapData selected = null;
            if (comp == null || !preserve && (faction == null || !comp.factionData.TryGetValue(faction.loadID, out selected)))
                return null;

            var previous = SelectedManagers(comp);
            if (previous == null)
                return null;

            var scope = available ?? new MapManagersScope();
            available = scope.next;
            scope.next = null;
            scope.comp = comp;
            scope.previous = previous;
            try
            {
                if (!preserve && !IsSelected(comp.map, selected))
                    comp.SetFactionData(selected);
                return scope;
            }
            catch
            {
                scope.Dispose();
                throw;
            }
        }

        public void Dispose()
        {
            if (comp == null)
                return;
            try
            {
                if (!IsSelected(comp.map, previous))
                    comp.SetFactionData(previous);
            }
            finally
            {
                comp = null;
                previous = null;
                next = available;
                available = this;
            }
        }
    }

    internal sealed class AllMapManagersScope : IDisposable
    {
        [ThreadStatic] private static AllMapManagersScope available;
        private AllMapManagersScope next;
        private readonly List<(MultiplayerMapComp comp, FactionMapData previous)> maps = new();
        private bool disposed;

        internal static AllMapManagersScope Enter(Faction faction)
        {
            if (faction == null)
                return null;

            AllMapManagersScope scope = null;
            try
            {
                // Retain all-map coverage: native and modded callbacks can read
                // linked maps even when the ordinary storyteller does not.
                var comps = Multiplayer.game.mapComps;
                for (int i = 0; i < comps.Count; i++)
                {
                    var comp = comps[i];
                    if (!comp.factionData.TryGetValue(faction.loadID, out var selected))
                        continue;
                    var previous = SelectedManagers(comp);
                    if (previous == null)
                        continue;

                    if (scope == null)
                    {
                        scope = available ?? new AllMapManagersScope();
                        available = scope.next;
                        scope.next = null;
                        scope.disposed = false;
                    }
                    scope.maps.Add((comp, previous));
                    if (!IsSelected(comp.map, selected))
                        comp.SetFactionData(selected);
                }
                return scope;
            }
            catch
            {
                scope?.Dispose();
                throw;
            }
        }

        public void Dispose()
        {
            if (disposed)
                return;
            disposed = true;
            try
            {
                Exception failure = null;
                for (int i = maps.Count - 1; i >= 0; i--)
                    try
                    {
                        if (!IsSelected(maps[i].comp.map, maps[i].previous))
                            maps[i].comp.SetFactionData(maps[i].previous);
                    }
                    catch (Exception e)
                    {
                        failure ??= e;
                    }
                if (failure != null)
                    ExceptionDispatchInfo.Capture(failure).Throw();
            }
            finally
            {
                // Pools keep capacity, never the game or its unloaded maps.
                maps.Clear();
                next = available;
                available = this;
            }
        }
    }
}

[HarmonyPatch(typeof(MultiplayerMapComp), nameof(MultiplayerMapComp.SetFactionData))]
internal static class NativeFactionManagerSelection
{
    internal static void Postfix(MultiplayerMapComp __instance, FactionMapData data) => NativeMapIncidentState.RegisterManagers(__instance, data);
}

[HarmonyPatch(typeof(DamageWatcher), nameof(DamageWatcher.Notify_DamageTaken))]
internal static class NativeFactionDamageTaken
{
    private static bool notifying;

    internal static bool Prefix(DamageWatcher __instance, Thing damagee, float amount)
    {
        if (Multiplayer.Client == null || notifying)
            return true;

        // TakeDamage keeps its original map in a local before applying damage.
        // A lethal hit may already have destroyed/despawned damagee here, so its
        // MapHeld is not reliable. Identify the map from the callback receiver.
        var comp = NativeMapIncidentState.DamageMap(__instance);
        if (comp == null)
            return true;

        var faction = damagee.Faction;
        if (faction == null || !comp.factionData.TryGetValue(faction.loadID, out var data))
            return false;

        // Invoke the native callback exactly once, under the damaged faction,
        // rather than letting the map owner's ticking context claim every hit.
        notifying = true;
        FactionContext.Push(faction);
        try
        {
            data.damageWatcher.Notify_DamageTaken(damagee, amount);
        }
        finally
        {
            try { FactionContext.Pop(); }
            finally { notifying = false; }
        }
        return false;
    }
}

[HarmonyPatch(typeof(StoryState), nameof(StoryState.ExposeData))]
internal static class NativeFactionStoryStatePostLoad
{
    internal static void Prefix(StoryState __instance, ref bool __state)
    {
        if (Multiplayer.Client == null || Scribe.mode != LoadSaveMode.PostLoadInit || __instance.Target is not Map map)
            return;

        FactionMapData data = null;
        if (map.MpComp() is { } comp)
            foreach (var candidate in comp.factionData.Values)
                if (candidate.storyState == __instance)
                {
                    data = candidate;
                    break;
                }
        var faction = data == null ? null : Find.FactionManager.GetById(data.factionId);
        if (faction == null)
            return;

        // Native PostLoadInit records population. This object may be the one
        // stored in Map's native node, outside FactionMapData's ExposeActors.
        FactionExtensions.PushFaction(null, faction, force: true);
        __state = true;
    }

    internal static void Finalizer(bool __state)
    {
        if (__state)
            FactionExtensions.PopFaction();
    }
}

[HarmonyPatch(typeof(IncidentWorker), nameof(IncidentWorker.CanFireNow))]
internal static class NativeFactionIncidentCanFireCache
{
    internal sealed class Cache
    {
        internal int tick = int.MinValue;
        internal bool result;
    }

    private sealed class FactionContexts
    {
        internal readonly ConditionalWeakTable<Faction, Cache> caches = new();
        internal readonly Cache noFaction = new();
    }

    private sealed class WorkerContexts
    {
        internal readonly ConditionalWeakTable<IIncidentTarget, FactionContexts> targets = new();
        internal readonly FactionContexts noTarget = new();
    }

    private sealed class GameContexts
    {
        internal readonly ConditionalWeakTable<IncidentWorker, WorkerContexts> workers = new();
    }

    // IncidentDef.Worker survives games. Neither it nor a long-lived game may
    // retain discarded targets, factions, or a previous game through this cache.
    private static readonly ConditionalWeakTable<MultiplayerGame, GameContexts> contexts = new();

    internal static void Prefix(IncidentWorker __instance, IncidentParms parms, ref Cache __state)
    {
        if (Multiplayer.Client == null || Multiplayer.game == null)
            return;

        var game = contexts.GetValue(Multiplayer.game, static _ => new GameContexts());
        var worker = game.workers.GetValue(__instance, static _ => new WorkerContexts());
        var target = parms.target == null ? worker.noTarget : worker.targets.GetValue(parms.target, static _ => new FactionContexts());
        var cache = Faction.OfPlayer is { } faction ? target.caches.GetValue(faction, static _ => new Cache()) : target.noFaction;

        // IncidentDef.Worker is shared by all storytellers and maps. Select its
        // native tick/result pair by faction AND target, retaining same-tick
        // caching even after another context ran. Do not reroll CanFireNowSub.
        __instance.lastCheckCanRunTick = cache.tick;
        __instance.lastCanRunResult = cache.result;
        __state = cache;
    }

    internal static void Postfix(IncidentWorker __instance, Cache __state)
    {
        if (__state == null)
            return;

        __state.tick = __instance.lastCheckCanRunTick;
        __state.result = __instance.lastCanRunResult;
    }
}
