using System;
using RimWorld;
using Verse;

namespace Multiplayer.Client.Factions;

internal sealed class FactionMapScope : IDisposable
{
    private readonly IDisposable managers;
    private bool disposed;

    internal FactionMapScope(Map map, Faction faction)
    {
        FactionExtensions.PushFaction(null, faction, force: true);
        try { managers = NativeMapIncidentState.EnterMapManagers(map, faction); }
        catch
        {
            FactionExtensions.PopFaction();
            throw;
        }
    }

    public void Dispose()
    {
        if (disposed)
            return;
        disposed = true;
        try { managers?.Dispose(); }
        finally { FactionExtensions.PopFaction(); }
    }
}
