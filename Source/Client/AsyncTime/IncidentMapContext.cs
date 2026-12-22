using System;
using Multiplayer.Client.Factions;
using RimWorld;
using Verse;

namespace Multiplayer.Client.AsyncTime;

internal sealed class IncidentMapContext : IDisposable
{
    [ThreadStatic] private static IncidentMapContext available;
    [ThreadStatic] private static IncidentMapContext current;
    private IncidentMapContext next;
    private IncidentMapContext previous;
    private Map map;
    private Faction faction;
    private Map previousTickingMap;
    private NativeMapIncidentState.MapManagersScope managers;
    private bool timeContext;
    private bool factionContext;
    private bool disposed;

    internal static IncidentMapContext Enter(IIncidentTarget target)
    {
        if (Multiplayer.Client == null || target is not Map map)
            return null;

        var faction = SharedMapIncidentContext.ReceivingFaction(map) ?? Faction.OfPlayer;
        // TryFire -> CanFireNow/TryExecute -> DefaultParms/ThreatPoints commonly
        // nests this exact context. Preserve its managers for cleanup, but do
        // not push the same world faction or enter its clock/RNG again.
        bool nested = current?.map == map && current.faction == faction && Faction.OfPlayer == faction &&
            AsyncTimeComp.tickingMap == (current.timeContext ? map : current.previousTickingMap) &&
            map.MpComp()?.factionData.TryGetValue(faction.loadID, out var data) == true && NativeMapIncidentState.IsSelected(map, data) &&
            WorldManagersSelected(faction);

        var scope = available ?? new IncidentMapContext();
        available = scope.next;
        scope.next = null;
        scope.map = map;
        scope.faction = faction;
        scope.previousTickingMap = AsyncTimeComp.tickingMap;
        scope.timeContext = !nested && AsyncWorldTimeComp.tickingWorld && scope.previousTickingMap != map;
        scope.factionContext = !nested;
        scope.disposed = false;
        int factionDepth = FactionContext.stack.Count;
        try
        {
            if (nested)
            {
                scope.managers = NativeMapIncidentState.PreserveMapManagers(map);
            }
            else if (scope.timeContext)
            {
                // PreContext applies the managers itself. Only preserve their
                // exact prior selection here, rather than applying them twice.
                scope.managers = NativeMapIncidentState.PreserveMapManagers(map);
                AsyncTimeComp.tickingMap = map;
                map.AsyncTime().PreContext(faction);
            }
            else
            {
                scope.managers = NativeMapIncidentState.EnterMapManagers(map, faction);
                FactionExtensions.PushFaction(null, faction, force: true);
            }
            scope.previous = current;
            current = scope;
            return scope;
        }
        catch
        {
            if (scope.timeContext)
                AsyncTimeComp.tickingMap = scope.previousTickingMap;
            try
            {
                // A failed manager setter inside PushFaction may have pushed
                // the faction before PreContext could finish entering time.
                while (FactionContext.stack.Count > factionDepth)
                    FactionExtensions.PopFaction();
            }
            finally
            {
                try { scope.managers?.Dispose(); }
                finally { scope.Release(); }
            }
            throw;
        }
    }

    private static bool WorldManagersSelected(Faction faction)
    {
        if (Multiplayer.WorldComp?.factionData.TryGetValue(faction.loadID, out var data) != true || Current.Game is not { } game)
            return false;

        // FactionContext.Push can change OfPlayer without changing these fields.
        // Only skip the forced push when the actual world context also matches.
        return game.researchManager == data.researchManager && game.drugPolicyDatabase == data.drugPolicyDatabase &&
            game.outfitDatabase == data.outfitDatabase && game.foodRestrictionDatabase == data.foodRestrictionDatabase &&
            game.playSettings == data.playSettings && game.history == data.history &&
            game.storyteller == data.storyteller && game.storyWatcher == data.storyWatcher;
    }

    public void Dispose()
    {
        if (disposed)
            return;
        disposed = true;

        try
        {
            if (timeContext)
                map.AsyncTime().PostContext();
            else if (factionContext)
                FactionExtensions.PopFaction();
        }
        finally
        {
            if (timeContext)
                AsyncTimeComp.tickingMap = previousTickingMap;
            current = previous;
            try { managers?.Dispose(); }
            finally { Release(); }
        }
    }

    private void Release()
    {
        // A free frame must not retain a removed map or the last game's graph.
        map = null;
        faction = null;
        previousTickingMap = null;
        managers = null;
        previous = null;
        disposed = true;
        next = available;
        available = this;
    }
}
