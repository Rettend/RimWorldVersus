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
        if (!PlayerRelations.Active || map.MpComp() is not { sharedItemsInitialized: false } comp) return;
        foreach (var (a, b) in PlayerRelations.Pairs())
            if (PlayerRelations.Allied(a, b)) Change(map, a, b, true);
        comp.sharedItemsInitialized = true;
    }

    internal static bool Set(Map map, Thing thing, bool allowed)
    {
        var comp = map.MpComp();
        var actor = comp.GetCurrentCustomFactionData();
        if (actor.unforbidden.Contains(thing) == allowed) return false;
        bool changed = actor.SetAllowed(thing, allowed);
        if (!PlayerRelations.Active || thing.def.category != ThingCategory.Item) return changed;

        var source = Find.FactionManager.GetById(actor.factionId);
        foreach (var data in comp.customFactionData.Values)
        {
            var ally = Find.FactionManager.GetById(data.factionId);
            if (PlayerRelations.Allied(source, ally) && data.SetAllowed(thing, allowed, true) && thing.Spawned)
            {
                using var scope = new FactionMapScope(map, ally);
                Notify(thing, allowed);
            }
        }
        return changed;
    }

    internal static void Change(Faction a, Faction b, bool allied)
    {
        foreach (var map in Find.Maps) Change(map, a, b, allied);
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

        void Update(CustomFactionMapData source, CustomFactionMapData data, Faction faction)
        {
            using var scope = new FactionMapScope(map, faction);
            foreach (var item in items)
            {
                if (allied ? !source.CanShare(item) :
                    LooseItemWealth.Owner(item.Position, comp.factionData.Values) != source.factionId) continue;
                if (!data.SetAllowed(item, allied, true)) continue;
                Notify(item, allied);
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
