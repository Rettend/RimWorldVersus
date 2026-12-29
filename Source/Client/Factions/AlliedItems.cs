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
        if (!comp.heldItemOwners)
        {
            AssignContents(map, null);
            comp.heldItemOwners = true;
        }
        if (comp.Residents.Any(d => d.allies.Length > 0)) Refresh(comp, null);
        comp.sharedItems = true;
    }

    internal static bool Set(Map map, Thing thing, bool allowed)
    {
        var comp = map.MpComp();
        if (allowed && NeutralItems.Owner(thing, Faction.OfPlayer) != null) return false;
        var actor = comp.GetCustomFactionData(GetForbidPatch.ForbidOwner(thing, Faction.OfPlayer));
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
        if (changes == null || changes.Count == 0) return;
        bool split = changes.Exists(c => c.Before == FactionRelationKind.Ally);
        bool alliance = split || changes.Exists(c => c.After == FactionRelationKind.Ally);
        if (!alliance && !changes.Exists(c => c.After == FactionRelationKind.Neutral)) return;
        foreach (var map in Find.Maps)
        {
            var comp = map.MpComp();
            if (split)
            {
                AssignContents(map, changes);
                foreach (var item in map.listerThings.AllThings)
                    if (item.def.category == ThingCategory.Item)
                        AssignStorage(comp, item, changes);
            }
            if (alliance) AlliedStorage.Initialize(comp);
            Refresh(comp, changes);
        }
    }

    internal static void AssignContents(Map map, List<AllianceGroups.Change> changes, Faction host = null)
    {
        foreach (var building in map.listerThings.AllThings)
        {
            if (building is not Building or Building_CorpseCasket or ISlotGroupParent) continue;
            var storage = building.Faction;
            if (!PlayerRelations.Player(storage) || host != null && storage != host) continue;
            IThingHolder holder = building is IHaulDestination ? building as IThingHolder :
                building.TryGetComp<CompGenepackContainer>();
            var contents = holder?.GetDirectlyHeldThings();
            if (contents == null) continue;
            foreach (var item in contents)
            {
                if (item.def.category != ThingCategory.Item) continue;
                if (changes == null)
                {
                    if (ItemOwnership.Get(item) == null) ItemOwnership.Migrate(item, storage);
                }
                else if (Transfers(changes, storage.loadID, ItemOwnership.Get(item)?.loadID ?? -1))
                    ItemOwnership.Set(item, storage);
            }
        }
    }

    static bool Transfers(List<AllianceGroups.Change> changes, int storage, int previous) =>
        changes.Exists(c => c.Before == FactionRelationKind.Ally &&
            (c.A == storage && (previous < 0 || c.B == previous) ||
             c.B == storage && (previous < 0 || c.A == previous)));

    static void AssignStorage(MultiplayerMapComp comp, Thing item, List<AllianceGroups.Change> changes)
    {
        int previous = LooseItemWealth.Owner(item)?.loadID ?? -1;
        int storage = LooseItemWealth.Storage(item.Position, comp.Residents, previous);
        if (storage < 0 || storage == previous) return;
        if (changes != null && !Transfers(changes, storage, previous)) return;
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
            data.colony ??= Find.FactionManager.GetById(data.factionId);
            if (!comp.customFactionData.TryGetValue(data.factionId, out data.permissions) ||
                !PlayerRelations.Player(data.colony)) continue;
            bool alliance = changes == null && data.allies.Length > 0;
            var former = new HashSet<int>();
            var peaceful = new HashSet<int>();
            if (changes != null)
                foreach (var change in changes)
                {
                    if (change.A != data.factionId && change.B != data.factionId) continue;
                    int other = change.A == data.factionId ? change.B : change.A;
                    if (change.Before == FactionRelationKind.Ally) former.Add(other);
                    if (change.After == FactionRelationKind.Neutral) peaceful.Add(other);
                    alliance |= change.After == FactionRelationKind.Ally || change.Before == FactionRelationKind.Ally;
                }
            if (!alliance && peaceful.Count == 0) continue;
            using var scope = new FactionMapScope(map, data.colony);
            if (alliance)
                foreach (var assembler in map.listerBuildings.allBuildingsColonist)
                    if (assembler is Building_GeneAssembler && assembler.Faction == data.colony)
                        assembler.TryGetComp<CompAffectedByFacilities>()?.Notify_ThingChanged();
            var mergeables = map.listerMergeables.ThingsPotentiallyNeedingMerging();
            mergeables.Clear();
            foreach (var item in items)
            {
                bool changed = alliance && (changes != null || !comp.sharedItems) && Reconcile(data, item, former);
                if (peaceful.Count > 0 && ItemOwnership.Get(item) is { } owner && peaceful.Contains(owner.loadID))
                    changed |= data.permissions.SetAllowed(item, false);
                map.listerHaulables.Check(item);
                if (map.listerMergeables.ShouldBeMergeable(item)) mergeables.Add(item);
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
