using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;

namespace Multiplayer.Client.Patches;

static class RouteWaypoints
{
    static bool Show(WorldObjectsHolder holder) => holder.RoutePlannerWaypointsCount != 0 && Multiplayer.InInterface;

    // Keep local markers in the drawing and selection caches, outside the saved and ticked list.
    [HarmonyPatch(typeof(WorldObjectsHolder), nameof(WorldObjectsHolder.Add))]
    static class Add
    {
        static bool Prefix(WorldObjectsHolder __instance, WorldObject o)
        {
            if (o is not RoutePlannerWaypoint || Multiplayer.Client == null) return true;
            if (__instance.Contains(o)) return false;
            __instance.AddToCache(o);
            o.SpawnSetup();
            o.PostAdd();
            return false;
        }
    }

    [HarmonyPatch(typeof(WorldObjectsHolder), nameof(WorldObjectsHolder.Remove))]
    static class Remove
    {
        static bool Prefix(WorldObjectsHolder __instance, WorldObject o)
        {
            if (o is not RoutePlannerWaypoint || Multiplayer.Client == null) return true;
            if (!__instance.Contains(o)) return false;
            __instance.RemoveFromCache(o);
            o.PostRemove();
            return false;
        }
    }

    [HarmonyPatch(typeof(WorldObjectsHolder), nameof(WorldObjectsHolder.AllWorldObjects), MethodType.Getter)]
    static class All
    {
        static void Postfix(WorldObjectsHolder __instance, ref List<WorldObject> __result)
        {
            if (Show(__instance)) __result = [.. __result, .. __instance.RoutePlannerWaypoints];
        }
    }

    [HarmonyPatch(typeof(WorldObjectsHolder), nameof(WorldObjectsHolder.WorldObjectsCount), MethodType.Getter)]
    static class Count
    {
        static void Postfix(WorldObjectsHolder __instance, ref int __result)
        {
            if (Show(__instance)) __result += __instance.RoutePlannerWaypointsCount;
        }
    }

    [HarmonyPatch(typeof(WorldObjectsHolder), nameof(WorldObjectsHolder.AllWorldObjectsOnLayer))]
    static class Layer
    {
        static void Postfix(WorldObjectsHolder __instance, ref List<WorldObject> __result)
        {
            if (__instance.RoutePlannerWaypointsCount != 0 && Multiplayer.Client != null && !Multiplayer.InInterface)
                __result = __result.FindAll(o => o is not RoutePlannerWaypoint);
        }
    }

    [HarmonyPatch(typeof(WorldObjectsHolder), nameof(WorldObjectsHolder.ObjectsAt))]
    static class At
    {
        static void Postfix(WorldObjectsHolder __instance, PlanetTile tileID, ref IEnumerable<WorldObject> __result)
        {
            if (tileID.Valid && Show(__instance))
                __result = __result.Concat(__instance.RoutePlannerWaypoints.Where(w => w.Tile == tileID));
        }
    }

    [HarmonyPatch(typeof(WorldObjectsHolder), nameof(WorldObjectsHolder.AnyWorldObjectOnLayer))]
    static class OnLayer
    {
        static void Postfix(WorldObjectsHolder __instance, PlanetLayer layer, ref bool __result)
        {
            if (!__result && Show(__instance)) __result = __instance.RoutePlannerWaypoints.Any(w => w.Tile.Layer == layer);
        }
    }

    [HarmonyPatch]
    static class ByDef
    {
        static IEnumerable<MethodBase> TargetMethods()
        {
            yield return AccessTools.Method(typeof(WorldObjectsHolder), nameof(WorldObjectsHolder.WorldObjectAt),
                [typeof(PlanetTile), typeof(WorldObjectDef)]);
            yield return AccessTools.Method(typeof(WorldObjectsHolder), nameof(WorldObjectsHolder.WorldObjectOfDefAt));
        }

        static void Postfix(WorldObjectsHolder __instance, PlanetTile tile, WorldObjectDef def, ref WorldObject __result)
        {
            if (__result == null && Show(__instance))
                __result = __instance.RoutePlannerWaypoints.Find(w => w.Tile == tile && w.def == def);
        }
    }

    [HarmonyPatch]
    static class Any
    {
        static MethodBase TargetMethod() =>
            typeof(WorldObjectsHolder).GetMethod(nameof(WorldObjectsHolder.AnyWorldObjectAt), 0, [typeof(PlanetTile)]);

        static void Postfix(WorldObjectsHolder __instance, PlanetTile tile, ref bool __result)
        {
            if (!__result && Show(__instance)) __result = __instance.RoutePlannerWaypointAt(tile) != null;
        }
    }
}