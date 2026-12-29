using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using RimWorld;
using Verse;

namespace Multiplayer.Client.Factions;

static class AlliedStorage
{
    internal static FactionMapData Current(Map map)
    {
        if (!PlayerRelations.Active || map?.MpComp() is not { } comp) return null;
        if (comp.selected?.zoneManager == map.zoneManager) return comp.selected;
        foreach (var data in comp.Residents)
            if (data.zoneManager == map.zoneManager) return comp.selected = data;
        return null;
    }

    internal static bool InGroup(Map map, Faction actor, int id)
    {
        if (actor.loadID == id) return true;
        foreach (var data in map.MpComp().Residents)
            if (data.factionId == id) return PlayerRelations.Allied(actor, data.colony);
        return false;
    }

    internal static Faction Owner(object obj) => obj switch
    {
        Thing thing => thing.Faction,
        ThingComp component => component.parent?.Faction,
        Zone zone => Owner(zone),
        _ => null
    };

    static Faction Owner(Zone zone)
    {
        if (zone.Map?.MpComp() is not { } comp) return null;
        foreach (var data in comp.Residents)
            if (data.zoneManager == zone.zoneManager) return data.colony;
        return null;
    }

    static int Id(object obj) => obj switch
    {
        Zone zone => zone.ID,
        Thing thing => thing.thingIDNumber,
        ThingComp component => component.parent.thingIDNumber,
        _ => 0
    };

    internal static void Initialize(MultiplayerMapComp comp)
    {
        comp.InvalidateResidents();
        var residents = comp.Residents;
        foreach (var data in residents)
        {
            data.colony = Find.FactionManager.GetById(data.factionId);
            comp.customFactionData.TryGetValue(data.factionId, out data.permissions);
        }
        if (!residents.Any(d => d.allies.Length > 0 || residents.Any(o => PlayerRelations.Allied(d.colony, o.colony))))
            return;
        var destinations = residents.SelectMany(d => d.haulDestinationManager.allHaulDestinationsInOrder)
            .Distinct().ToList();
        var sources = residents.SelectMany(d => d.haulDestinationManager.allHaulSourcesInOrder)
            .Distinct().ToList();
        foreach (var data in residents)
        {
            if (!PlayerRelations.Player(data.colony)) continue;
            var allies = residents.Where(d => PlayerRelations.Allied(data.colony, d.colony)).ToArray();
            bool rebuild = allies.Length > 0 || data.allies.Length > 0;
            data.allies = allies;
            if (!rebuild) continue;
            var manager = data.haulDestinationManager;
            bool Include(object obj) => Owner(obj) is not { IsPlayer: true } owner
                ? manager.allHaulDestinationsInOrder.Contains(obj as IHaulDestination) ||
                  manager.allHaulSourcesInOrder.Contains(obj as IHaulSource)
                : owner == data.colony || PlayerRelations.Allied(data.colony, owner);
            var held = destinations.Where(Include).ToList();
            var containers = sources.Where(Include).ToList();
            manager.allHaulDestinationsInOrder.Clear();
            manager.allHaulDestinationsInOrder.AddRange(held);
            manager.allHaulSourcesInOrder.Clear();
            manager.allHaulSourcesInOrder.AddRange(containers);
            manager.allGroupsInOrder.Clear();
            foreach (var entry in held)
                if (entry is ISlotGroupParent parent) manager.allGroupsInOrder.Add(parent.GetSlotGroup());
            Sort(manager);
            System.Array.Clear(manager.groupGrid, 0, manager.groupGrid.Length);
            data.clipped.Clear();
            foreach (var group in manager.allGroupsInOrder)
                foreach (var cell in group.parent.AllSlotCellsList())
                    Place(data, group, cell);
            using var scope = new FactionMapScope(comp.map, data.colony);
            foreach (var group in manager.allGroupsInOrder)
                manager.map.listerHaulables.RecalcAllInCells(group.CellsList);
            manager.map.resourceCounter.UpdateResourceCounts();
            manager.map.listerHaulables.RecalculateAllInHaulSources(containers);
        }
    }

    static int Compare(IStoreSettingsParent a, IStoreSettingsParent b)
    {
        int result = b.GetStoreSettings().Priority.CompareTo(a.GetStoreSettings().Priority);
        if (result != 0) return result;
        if ((a is Zone) != (b is Zone)) return a is Zone ? 1 : -1;
        return Id(a).CompareTo(Id(b));
    }

    static void Sort(HaulDestinationManager m)
    {
        m.allHaulDestinationsInOrder.InsertionSort(Compare);
        m.allHaulSourcesInOrder.InsertionSort(Compare);
        m.allGroupsInOrder.InsertionSort((a, b) => Compare(a.parent, b.parent));
    }

    internal static bool Prefer(int candidate, int current) => candidate < current;

    static void Place(FactionMapData data, SlotGroup group, IntVec3 cell)
    {
        var grid = data.haulDestinationManager.groupGrid;
        var old = grid[cell.x, cell.y, cell.z];
        if (old != null && old != group)
        {
            if (!Prefer(Owner(group.parent)?.loadID ?? int.MaxValue,
                    Owner(old.parent)?.loadID ?? int.MaxValue)) (old, group) = (group, old);
            if (!data.clipped.TryGetValue(old, out var cells))
                data.clipped.Add(old, cells = new List<IntVec3>(old.parent.AllSlotCellsList()));
            cells.Remove(cell);
        }
        grid[cell.x, cell.y, cell.z] = group;
    }

    [HarmonyPatch(typeof(SlotGroup), nameof(SlotGroup.CellsList), MethodType.Getter)]
    static class Cells
    {
        static void Postfix(SlotGroup __instance, ref List<IntVec3> __result)
        {
            if (Current(__instance.parent.Map) is { clipped.Count: > 0 } data &&
                data.clipped.TryGetValue(__instance, out var cells)) __result = cells;
        }
    }

    [HarmonyPatch]
    static class Registration
    {
        static IEnumerable<MethodBase> TargetMethods()
        {
            foreach (string name in new[] { "AddHaulDestination", "RemoveHaulDestination", "AddHaulSource", "RemoveHaulSource" })
                yield return AccessTools.Method(typeof(HaulDestinationManager), name);
        }

        static bool Prefix(HaulDestinationManager __instance, object __0, MethodBase __originalMethod)
        {
            if (Current(__instance.map) is not { allies.Length: > 0 } data) return true;
            bool add = __originalMethod.Name.StartsWith("Add");
            bool source = __originalMethod.Name.EndsWith("Source");
            void Update(FactionMapData target)
            {
                var m = target.haulDestinationManager;
                if (source)
                {
                    var holder = (IHaulSource)__0;
                    if (!add) m.allHaulSourcesInOrder.Remove(holder);
                    else if (!m.allHaulSourcesInOrder.Contains(holder))
                    {
                        m.allHaulSourcesInOrder.Add(holder);
                        Sort(m);
                        m.map.listerHaulables.Notify_HaulSourceChanged(holder);
                    }
                    return;
                }
                var entry = (IHaulDestination)__0;
                var group = (entry as ISlotGroupParent)?.GetSlotGroup();
                if (add)
                {
                    if (m.allHaulDestinationsInOrder.Contains(entry)) return;
                    m.allHaulDestinationsInOrder.Add(entry);
                    if (group != null) m.allGroupsInOrder.Add(group);
                    Sort(m);
                }
                else
                {
                    m.allHaulDestinationsInOrder.Remove(entry);
                    if (group != null) m.allGroupsInOrder.Remove(group);
                }
                if (group == null) return;
                target.clipped.Remove(group);
                foreach (var cell in group.parent.AllSlotCellsList()) UpdateCell(target, cell, group, add);
            }
            Update(data);
            foreach (var ally in data.allies)
            {
                using var scope = new FactionMapScope(__instance.map, ally.colony);
                Update(ally);
            }
            return false;
        }
    }

    static void UpdateCell(FactionMapData data, IntVec3 c, SlotGroup group, bool add)
    {
        var m = data.haulDestinationManager;
        if (data.clipped.TryGetValue(group, out var cells))
        {
            if (add && !cells.Contains(c)) cells.Add(c);
            if (!add) cells.Remove(c);
        }
        if (add) Place(data, group, c);
        else if (m.SlotGroupAt(c) == group)
        {
            m.groupGrid[c.x, c.y, c.z] = null;
            foreach (var other in m.allGroupsInOrder)
                if (other != group && data.clipped.TryGetValue(other, out var list) &&
                    other.parent.AllSlotCellsList().Contains(c))
                {
                    list.Clear();
                    foreach (var cell in other.parent.AllSlotCellsList())
                        if (cell == c || m.SlotGroupAt(cell) == other) list.Add(cell);
                    Place(data, other, c);
                }
        }
        m.map.listerHaulables.RecalcAllInCell(c);
        m.map.listerMergeables.RecalcAllInCell(c);
    }

    [HarmonyPatch]
    static class Resize
    {
        static IEnumerable<MethodBase> TargetMethods()
        {
            yield return AccessTools.Method(typeof(HaulDestinationManager), "SetCellFor");
            yield return AccessTools.Method(typeof(HaulDestinationManager), "ClearCellFor");
        }

        static bool Prefix(Map ___map, IntVec3 c, SlotGroup group, MethodBase __originalMethod)
        {
            if (Current(___map) is not { allies.Length: > 0 } data) return true;
            bool add = __originalMethod.Name == "SetCellFor";
            UpdateCell(data, c, group, add);
            foreach (var ally in data.allies)
            {
                using var scope = new FactionMapScope(___map, ally.colony);
                UpdateCell(ally, c, group, add);
            }
            return false;
        }
    }

    [HarmonyPatch(typeof(HaulDestinationManager), nameof(HaulDestinationManager.Notify_HaulDestinationChangedPriority))]
    static class Priority
    {
        static void Postfix(Map ___map)
        {
            if (Current(___map) is not { allies.Length: > 0 } data) return;
            Sort(data.haulDestinationManager);
            foreach (var ally in data.allies) Sort(ally.haulDestinationManager);
        }
    }

    [HarmonyPatch(typeof(ListerHaulables), nameof(ListerHaulables.Notify_SlotGroupChanged))]
    static class Filters
    {
        static void Postfix(Map ___map, SlotGroup sg)
        {
            if (Current(___map) is not { } data) return;
            foreach (var ally in data.allies)
            {
                using var scope = new FactionMapScope(___map, ally.colony);
                ___map.listerHaulables.RecalcAllInCells(sg.CellsList);
            }
        }
    }

    [HarmonyPatch(typeof(StorageGroupUtility), nameof(StorageGroupUtility.StorageGroupMemberGizmos))]
    static class StorageLinks
    {
        static IEnumerable<Gizmo> Postfix(IEnumerable<Gizmo> __result)
        {
            foreach (var gizmo in __result)
            {
                if (Multiplayer.InInterface && gizmo is Command command && command.icon == StorageGroupUtility.LinkTex &&
                    !CommandOwnership.CanLinkStorage(Faction.OfPlayer)) continue;
                yield return gizmo;
            }
        }
    }

    [HarmonyPatch]
    static class Shelves
    {
        static IEnumerable<MethodBase> TargetMethods()
        {
            yield return AccessTools.Method(typeof(StoreUtility), nameof(StoreUtility.StoragePriorityAtFor),
                [typeof(IHaulDestination), typeof(Thing), typeof(bool)]);
            yield return AccessTools.Method(typeof(StoreUtility), nameof(StoreUtility.IsInValidBestStorage));
            yield return AccessTools.Method(typeof(StoreUtility), nameof(StoreUtility.TryFindBestBetterStoreCellFor));
            yield return AccessTools.Method(typeof(StoreUtility), nameof(StoreUtility.TryFindBestBetterNonSlotGroupStorageFor));
        }

        static Faction StorageFaction(Thing thing) =>
            thing is not Blueprint && PlayerRelations.Allied(thing.Faction, Faction.OfPlayer)
                ? Faction.OfPlayer : thing.Faction;

        static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
        {
            var getter = AccessTools.PropertyGetter(typeof(Thing), nameof(Thing.Faction));
            foreach (var instruction in instructions)
            {
                if (instruction.Calls(getter))
                {
                    instruction.opcode = OpCodes.Call;
                    instruction.operand = AccessTools.Method(typeof(Shelves), nameof(StorageFaction));
                }
                yield return instruction;
            }
        }
    }
}
