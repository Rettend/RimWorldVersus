using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using HarmonyLib;
using RimWorld;
using Verse;

namespace Multiplayer.Client.Factions;

// Keep the native managers, their save formats, recount intervals and formulas.
// Only their owning faction and the map fields which select them are different.
internal static class NativeMapIncidentState
{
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
        var comp = watcher.map.MpComp();
        var data = comp?.factionData.Values.FirstOrDefault(d => d.wealthWatcher == watcher);
        return data == null ? null : Find.FactionManager.GetById(data.factionId);
    }

    internal static IDisposable EnterMapManagers(Map map, Faction faction) => new MapManagersScope(map?.MpComp(), faction);

    internal static IDisposable EnterAllMapManagers(Faction faction) => new AllMapManagersScope(faction);

    internal static IDisposable EnterWealthRecount(WealthWatcher watcher) => new WealthRecountScope(watcher);

    private sealed class WealthRecountScope : IDisposable
    {
        private readonly bool multiplayer;
        private readonly IDisposable maps;
        private bool disposed;

        internal WealthRecountScope(WealthWatcher watcher)
        {
            multiplayer = Multiplayer.Client != null;
            var faction = multiplayer ? WealthFaction(watcher) ?? watcher.map.ParentFaction : watcher.map.ParentFaction;
            if (multiplayer)
                FactionExtensions.PushFaction(null, faction, force: true);
            else
                FactionContext.Push(faction);

            try
            {
                // Native recount also reads source-linked pocket maps. Select
                // this faction's watcher there, not the pocket map owner's cache.
                if (multiplayer)
                    maps = EnterAllMapManagers(faction);
            }
            catch
            {
                PopFaction();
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
                PopFaction();
            }
        }

        private void PopFaction()
        {
            if (multiplayer)
                FactionExtensions.PopFaction();
            else
                FactionContext.Pop();
        }
    }

    private sealed class MapManagersScope : IDisposable
    {
        private readonly MultiplayerMapComp comp;
        private readonly FactionMapData previous;

        internal MapManagersScope(MultiplayerMapComp comp, Faction faction)
        {
            if (comp == null || faction == null || !comp.factionData.ContainsKey(faction.loadID))
                return;

            previous = comp.factionData.Values.FirstOrDefault(d => d.zoneManager == comp.map.zoneManager);
            if (previous == null)
                return;

            this.comp = comp;
            comp.SetFaction(faction);
        }

        public void Dispose()
        {
            if (comp != null)
                comp.SetFactionData(previous);
        }
    }

    private sealed class AllMapManagersScope : IDisposable
    {
        private readonly List<IDisposable> maps = new();

        internal AllMapManagersScope(Faction faction)
        {
            foreach (var comp in Multiplayer.game.mapComps)
                maps.Add(new MapManagersScope(comp, faction));
        }

        public void Dispose()
        {
            for (int i = maps.Count - 1; i >= 0; i--)
                maps[i].Dispose();
        }
    }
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
        var comp = Multiplayer.game.mapComps.FirstOrDefault(c =>
            c.factionData.Values.Any(d => d.damageWatcher == __instance));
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
            FactionContext.Pop();
            notifying = false;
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

        var data = map.MpComp()?.factionData.Values.FirstOrDefault(d => d.storyState == __instance);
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

    private sealed class WorkerContexts
    {
        internal MultiplayerGame game;
        internal readonly Dictionary<(Faction, IIncidentTarget), Cache> caches = new();
    }

    private static readonly ConditionalWeakTable<IncidentWorker, WorkerContexts> contexts = new();

    internal static void Prefix(IncidentWorker __instance, IncidentParms parms, ref Cache __state)
    {
        if (Multiplayer.Client == null)
            return;

        var worker = contexts.GetValue(__instance, _ => new WorkerContexts());
        if (worker.game != Multiplayer.game)
        {
            worker.caches.Clear();
            worker.game = Multiplayer.game;
        }

        var key = (Faction.OfPlayer, parms.target);
        if (!worker.caches.TryGetValue(key, out var cache))
            worker.caches[key] = cache = new Cache();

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
