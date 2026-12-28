using System.Collections.Generic;
using HarmonyLib;
using RimWorld;
using UnityEngine;
using Verse;

namespace Multiplayer.Client.Factions;

internal sealed class ColonyMapView
{
    internal readonly record struct Colony(Faction Owner, FactionMapData Data, ColonyView View, Color Color);
    internal readonly List<Colony> visible = new();
    internal readonly AlliedOrders orders = new();
    internal Area hoveredArea;
    internal Vector2 areaScroll;
    private Faction viewer;

    internal static ColonyView Access(Faction actor, Faction owner)
    {
        if (!PlayerRelations.Pair(actor, owner)) return ColonyView.Hidden;
        return ColonyViewRules.Foreign(actor.RelationWith(owner, allowNull: true)?.kind == FactionRelationKind.Hostile,
            PlayerRelations.Allied(actor, owner));
    }

    internal static Faction Owner(Zone zone)
    {
        if (zone?.Map?.MpComp() is not { } comp) return null;
        var factions = Find.FactionManager.AllFactionsListForReading;
        for (int i = 0; i < factions.Count; i++)
            if (comp.factionData.TryGetValue(factions[i].loadID, out var data) && data.zoneManager == zone.zoneManager)
                return factions[i];
        return null;
    }

    internal static Zone Resolve(Map map, int id)
    {
        foreach (var zone in map.zoneManager.AllZones)
            if (zone.ID == id) return zone;
        if (!PlayerRelations.Active || map.MpComp() is not { } comp) return null;
        foreach (var (owner, data) in comp.factionData)
        {
            if (data.zoneManager == map.zoneManager || !PlayerRelations.Allied(Faction.OfPlayer, Find.FactionManager.GetById(owner))) continue;
            foreach (var zone in data.zoneManager.AllZones)
                if (zone.ID == id) return zone;
        }
        return null;
    }

    internal void Refresh(MultiplayerMapComp comp, Faction actor)
    {
        bool changed = actor != viewer;
        viewer = actor;
        int count = 0;
        var factions = Find.FactionManager.AllFactionsListForReading;
        for (int i = 0; i < factions.Count; i++)
        {
            var owner = factions[i];
            if (!comp.factionData.TryGetValue(owner.loadID, out var data)) continue;
            var access = Access(actor, owner);
            if (access == ColonyView.Hidden) continue;
            var colony = new Colony(owner, data, access, owner.Color);
            if (count == visible.Count)
            {
                visible.Add(colony);
                changed = true;
            }
            else if (visible[count] != colony)
            {
                visible[count] = colony;
                changed = true;
            }
            count++;
        }
        if (Find.CurrentMap == comp.map && Find.Selector.SelectedZone is { } zone &&
            zone.zoneManager != comp.map.zoneManager && (zone.CellCount == 0 || zone.Hidden ||
                (changed || count != visible.Count) && Access(actor, Owner(zone)) == ColonyView.Hidden))
            Find.Selector.ClearSelection();
        if (!changed && count == visible.Count) return;
        visible.RemoveRange(count, visible.Count - count);
        orders.Reset();
        comp.map.mapDrawer.WholeMapChanged(MapMeshFlagDefOf.Zone | MapMeshFlagDefOf.Plan | MapMeshFlagDefOf.Things);
    }
}

[HarmonyPatch(typeof(MapDrawer), nameof(MapDrawer.MapMeshDrawerUpdate_First))]
static class RefreshColonyMapView
{
    static void Prefix(MapDrawer __instance)
    {
        if (PlayerRelations.Active && __instance.map.MpComp() is { } comp)
            comp.colonyView.Refresh(comp, Multiplayer.RealPlayerFaction);
    }
}
