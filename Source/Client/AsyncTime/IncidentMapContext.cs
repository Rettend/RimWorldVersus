using System;
using Multiplayer.Client.Factions;
using RimWorld;
using Verse;

namespace Multiplayer.Client.AsyncTime;

internal sealed class IncidentMapContext : IDisposable
{
    private readonly Map map;
    private readonly Map previousTickingMap;
    private readonly IDisposable managers;
    private readonly bool timeContext;
    private bool disposed;

    internal static IncidentMapContext Enter(IIncidentTarget target)
    {
        if (Multiplayer.Client == null || target is not Map map)
            return null;

        return new IncidentMapContext(map);
    }

    private IncidentMapContext(Map map)
    {
        this.map = map;
        var faction = SharedMapIncidentContext.ReceivingFaction(map) ?? Faction.OfPlayer;
        managers = NativeMapIncidentState.EnterMapManagers(map, faction);
        previousTickingMap = AsyncTimeComp.tickingMap;
        timeContext = AsyncWorldTimeComp.tickingWorld && previousTickingMap != map;
        if (timeContext)
        {
            AsyncTimeComp.tickingMap = map;
            // A world storyteller is already running as its own faction. The
            // ordinary map-tick default would replace it with the settlement
            // owner, including the owner's storyteller and difficulty.
            map.AsyncTime().PreContext(faction);
        }
        else
        {
            map.PushFaction(faction, force: true);
        }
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
            else
                map.PopFaction();
        }
        finally
        {
            if (timeContext)
                AsyncTimeComp.tickingMap = previousTickingMap;
            managers.Dispose();
        }
    }
}
