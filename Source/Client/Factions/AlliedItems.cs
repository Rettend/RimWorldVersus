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
        if (comp.sharedItemsInitialized) return;
        foreach (var (a, b) in PlayerRelations.Pairs())
            if (PlayerRelations.Allied(a, b)) Change(map, a, b, true);
        comp.sharedItemsInitialized = true;
    }

    internal static bool Set(Map map, Thing thing, bool allowed)
    {
        var comp = map.MpComp();
        var actor = comp.GetCurrentCustomFactionData();
        if (!PlayerRelations.Active || thing.def.category != ThingCategory.Item)
            return actor.SetAllowed(thing, allowed);

        var data = comp.factionData[actor.factionId];
        if (data.allies.Length == 0) return actor.SetAllowed(thing, allowed);
        int owner = thing.Spawned ? LooseItemWealth.Owner(thing.Position, comp.Residents) : -1;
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

    internal static void Change(Faction a, Faction b, bool allied)
    {
        foreach (var map in Find.Maps)
        {
            AlliedStorage.Initialize(map.MpComp());
            Change(map, a, b, allied);
            if (!allied) AlliedJobs.Stop(map, a, b);
        }
    }

    static void Change(Map map, Faction a, Faction b, bool allied)
    {
        var comp = map.MpComp();
        if (!comp.customFactionData.TryGetValue(a.loadID, out var first) ||
            !comp.customFactionData.TryGetValue(b.loadID, out var second)) return;

        var items = map.listerThings.AllThings.Where(t => t.def.category == ThingCategory.Item)
            .OrderBy(t => t.thingIDNumber).ToList();
        Update(first, second, b);
        Update(second, first, a);

        bool StillShared(Thing item, Faction faction)
        {
            foreach (var relation in faction.relations)
                if (relation.kind == FactionRelationKind.Ally && PlayerRelations.Pair(faction, relation.other) &&
                    comp.customFactionData.TryGetValue(relation.other.loadID, out var other) && other.CanShare(item))
                    return true;
            return false;
        }

        void Update(CustomFactionMapData source, CustomFactionMapData data, Faction faction)
        {
            using var scope = new FactionMapScope(map, faction);
            foreach (var item in items)
            {
                bool changed = allied
                    ? source.unforbidden.Contains(item) && data.SetAllowed(item, true, true)
                    : data.Separate(item, LooseItemWealth.Owner(item.Position, comp.Residents),
                        source.factionId, StillShared(item, faction));
                map.listerHaulables.Check(item);
                map.listerMergeables.Check(item);
                if (!changed) continue;
                (item as ThingWithComps)?.compForbiddable?.UpdateOverlayHandle();
            }
        }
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
