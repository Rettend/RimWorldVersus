using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using RimWorld;
using Verse;

namespace Multiplayer.Client.Factions;

[HarmonyPatch(typeof(MapComponentUtility), nameof(MapComponentUtility.FinalizeInit))]
static class AlliedItems
{
    static void Postfix(Map map)
    {
        if (!PlayerRelations.Active || map.MpComp() is not { } comp) return;
        AlliedStorage.Initialize(comp);
        if (!comp.itemOwners)
        {
            foreach (var item in map.listerThings.AllThings)
                if (item.def.category == ThingCategory.Item)
                    AssignStorage(comp, item, null);
            comp.itemOwners = true;
        }
        if (comp.sharedItems) return;
        Refresh(comp, null);
        comp.sharedItems = true;
    }

    internal static bool Set(Map map, Thing thing, bool allowed)
    {
        var comp = map.MpComp();
        if (allowed && NeutralItems.Owner(thing, Faction.OfPlayer) != null) return false;
        var actor = comp.GetCurrentCustomFactionData();
        if (!PlayerRelations.Active || thing.def.category != ThingCategory.Item)
            return actor.SetAllowed(thing, allowed);

        var data = comp.factionData[actor.factionId];
        if (data.allies.Length == 0) return actor.SetAllowed(thing, allowed);
        int owner = LooseItemWealth.Owner(thing)?.loadID ?? -1;
        if (!AlliedStorage.InGroup(map, data.colony, owner)) owner = actor.factionId;
        bool changed = actor.Toggle(thing, allowed, actor.factionId != owner);
        foreach (var ally in data.allies)
        {
            if (!ally.permissions.Toggle(thing, allowed, ally.factionId != owner) || !thing.Spawned) continue;
            using var scope = new FactionMapScope(map, ally.colony);
            Notify(thing, allowed);
            changed = true;
        }
        return changed;
    }

    internal static void Arrived(List<AllianceGroups.Change> changes)
    {
        if (changes == null) return;
        Apply(changes);
        NeutralItems.Peace(changes);
        foreach (var change in changes)
            if (change.Before == FactionRelationKind.Ally)
                foreach (var map in Find.Maps)
                    AlliedJobs.Stop(map, Find.FactionManager.GetById(change.A), Find.FactionManager.GetById(change.B));
    }

    internal static void Apply(List<AllianceGroups.Change> changes)
    {
        if (changes == null || !changes.Exists(c => c.Before == FactionRelationKind.Ally || c.After == FactionRelationKind.Ally))
            return;
        foreach (var map in Find.Maps)
        {
            var comp = map.MpComp();
            if (changes.Exists(c => c.Before == FactionRelationKind.Ally))
                foreach (var item in map.listerThings.AllThings)
                    if (item.def.category == ThingCategory.Item)
                        AssignStorage(comp, item, changes);
            AlliedStorage.Initialize(comp);
            Refresh(comp, changes);
        }
    }

    static void AssignStorage(MultiplayerMapComp comp, Thing item, List<AllianceGroups.Change> changes)
    {
        int previous = LooseItemWealth.Owner(item)?.loadID ?? -1;
        int storage = LooseItemWealth.Storage(item.Position, comp.Residents, previous);
        if (storage < 0 || storage == previous) return;
        if (changes != null && !changes.Exists(c => c.Before == FactionRelationKind.Ally &&
            (c.A == storage && (previous < 0 || c.B == previous) ||
             c.B == storage && (previous < 0 || c.A == previous)))) return;
        var colony = Find.FactionManager.GetById(storage);
        if (changes == null) ItemOwnership.Migrate(item, colony);
        else ItemOwnership.Set(item, colony);
    }

    static void Refresh(MultiplayerMapComp comp, List<AllianceGroups.Change> changes)
    {
        var map = comp.map;
        var items = map.listerThings.AllThings.Where(t => t.def.category == ThingCategory.Item)
            .OrderBy(t => t.thingIDNumber).ToList();
        foreach (var data in comp.Residents)
        {
            if (data.permissions == null) continue;
            if (changes == null ? data.allies.Length == 0 : !changes.Exists(c =>
                (c.A == data.factionId || c.B == data.factionId) &&
                (c.Before == FactionRelationKind.Ally || c.After == FactionRelationKind.Ally))) continue;
            using var scope = new FactionMapScope(map, data.colony);
            foreach (var assembler in map.listerBuildings.allBuildingsColonist)
                if (assembler is Building_GeneAssembler && assembler.Faction == data.colony)
                    assembler.TryGetComp<CompAffectedByFacilities>()?.Notify_ThingChanged();
            var former = new HashSet<int>();
            if (changes != null)
                foreach (var change in changes)
                    if (change.Before == FactionRelationKind.Ally)
                    {
                        if (change.A == data.factionId) former.Add(change.B);
                        if (change.B == data.factionId) former.Add(change.A);
                    }
            foreach (var item in items)
            {
                bool changed = Reconcile(data, item, former);
                map.listerHaulables.Check(item);
                map.listerMergeables.Check(item);
                if (changed) (item as ThingWithComps)?.compForbiddable?.UpdateOverlayHandle();
            }
        }
    }

    static bool Reconcile(FactionMapData data, Thing item, HashSet<int> former)
    {
        var access = data.permissions;
        int owner = former.Count == 0 ? -1 : LooseItemWealth.Owner(item)?.loadID ?? -1;
        bool shared = false;
        foreach (var ally in data.allies)
        {
            if (owner == ally.factionId) return access.Toggle(item, true, true);
            shared |= ally.permissions.CanShare(item);
        }
        return access.Separate(item, owner, former.Contains(owner), shared);
    }

    static void Notify(Thing item, bool allowed)
    {
        if (allowed)
        {
            item.Map.listerHaulables.Notify_Unforbidden(item);
            item.Map.listerMergeables.Notify_Unforbidden(item);
        }
        else
        {
            item.Map.listerHaulables.Notify_Forbidden(item);
            item.Map.listerMergeables.Notify_Forbidden(item);
        }
    }
}
