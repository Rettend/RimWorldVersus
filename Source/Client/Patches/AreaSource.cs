using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using Verse;

namespace Multiplayer.Client.Patches
{
    [HarmonyPatch]
    static class AreaSource_Patch
    {
        static IEnumerable<MethodBase> TargetMethods()
        {
            yield return AccessTools.DeclaredMethod(typeof(AreaSource), nameof(AreaSource.ComputeAll));
            yield return AccessTools.DeclaredMethod(typeof(AreaSource), nameof(AreaSource.UpdateIncrementally));
        }
        static void Prefix(AreaSource __instance, ref AreaManager __state)
        {
            if (Multiplayer.Client == null || !Multiplayer.GameComp.multifaction) return;
            __state = __instance.map.areaManager;
            if (__instance.map.MpComp() is { } comp)
                __instance.map.areaManager = comp.AllAreaManager();
        }

        // The game never clears applied changes, so it repeats them and rebuilds every path grid each tick.
        static void Postfix(AreaSource __instance)
        {
            if (Multiplayer.Client == null) return;
            foreach (var deltas in __instance.areaToDeltas.Values)
                deltas.Clear();
        }

        static void Finalizer(AreaSource __instance, AreaManager __state)
        {
            if (Multiplayer.Client == null || !Multiplayer.GameComp.multifaction) return;

            // restore original
            __instance.map.areaManager = __state;
        }
    }

    [HarmonyPatch]
    static class WholeAreaChangeUpdatesPaths
    {
        static IEnumerable<MethodBase> TargetMethods()
        {
            yield return AccessTools.DeclaredMethod(typeof(Area), nameof(Area.Invert));
            yield return AccessTools.DeclaredMethod(typeof(Area), nameof(Area.Clear));
        }

        static void Postfix(Area __instance)
        {
            if (Multiplayer.Client == null || __instance.Map?.pathFinder?.MapData is not { } data) return;
            foreach (var cell in __instance.Map.AllCells)
                data.Notify_AreaDelta(__instance, cell);
        }
    }
}