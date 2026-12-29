using System.Collections.Generic;
using HarmonyLib;
using RimWorld;
using Verse;

namespace Multiplayer.Client.Factions;

static class SharedCancellation
{
    static bool BuildingOrders(Thing thing, bool cancel)
    {
        if (thing is not Building or Frame || !thing.Spawned ||
            AlliedStorage.Current(thing.Map) is not { } data ||
            !BuildingAccess.Editable(thing, data.colony) || !BuildingAccess.Shareable(thing)) return false;

        // Vanilla marks Flick as non-cancelable and handles all other local orders itself.
        bool found = false;
        foreach (var manager in Managers(data))
        {
            var orders = manager.AllDesignationsOn(thing);
            for (int i = orders.Count - 1; i >= 0; --i)
            {
                var order = orders[i];
                if (order.def != DesignationDefOf.Flick &&
                    (manager == data.designationManager || !BuildingWork.BuildingOrder(order.def))) continue;
                if (!cancel) return true;
                manager.RemoveDesignation(order);
                found = true;
            }
        }
        return found;
    }

    static IEnumerable<DesignationManager> Managers(FactionMapData data)
    {
        yield return data.designationManager;
        foreach (var ally in data.allies) yield return ally.designationManager;
    }

    [HarmonyPatch(typeof(Designator_Cancel), nameof(Designator_Cancel.CanDesignateThing))]
    static class CanCancel
    {
        static void Postfix(Thing t, ref AcceptanceReport __result)
        {
            if (!__result.Accepted && BuildingOrders(t, false)) __result = true;
        }
    }

    [HarmonyPatch(typeof(Designator_Cancel), nameof(Designator_Cancel.DesignateThing))]
    static class Cancel
    {
        static void Postfix(Thing t, bool __runOriginal)
        {
            if (__runOriginal) BuildingOrders(t, true);
        }
    }

    [HarmonyPatch(typeof(Designator_Cancel), nameof(Designator_Cancel.CancelableDesignationsAt))]
    static class Floors
    {
        static void Postfix(Designator_Cancel __instance, IntVec3 c, ref IEnumerable<Designation> __result)
        {
            var map = __instance.Map;
            if (AlliedStorage.Current(map) is not { allies.Length: > 0 } data) return;
            List<Designation> combined = null;
            foreach (var ally in data.allies)
            {
                // AllDesignationsAt reuses a single scratch list and also returns non-floor orders.
                if (!ally.designationManager.TryGetCellDesignations(c, out var orders)) continue;
                foreach (var order in orders)
                    if (BuildingWork.FloorOrder(order.def) && !BuildingWork.ProtectedFloor(map, c,
                        order.def == DesignationDefOf.RemoveFoundation, data.colony))
                        (combined ??= new List<Designation>(__result)).Add(order);
            }
            if (combined != null) __result = combined;
        }
    }
}
