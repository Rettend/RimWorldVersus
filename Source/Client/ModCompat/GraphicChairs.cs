using System.Collections.Generic;
using System.Reflection;
using System.Runtime.CompilerServices;
using HarmonyLib;
using Verse;

namespace Multiplayer.Client.ModCompat;

internal static class GraphicChairs
{
    private static BuildingLayer layer;

    internal static ModPatches Resolve(Assembly assembly)
    {
        var plan = new ModPatches(assembly, typeof(GraphicChairs));
        const string comp = "DoubleGraphicLayer.CompSecondLayer";
        layer = new BuildingLayer(plan, assembly, comp, "toggleSecondLayer");
        plan.Native(typeof(ThingComp), nameof(ThingComp.Initialize), postfix: nameof(Initialize));
        plan.sync = AccessTools.Method(typeof(GraphicChairs), nameof(Set));
        return plan;
    }

    private static void Initialize(ThingComp __instance) => layer.Initialize(__instance);

    private static void Wire(ThingComp __instance, ref IEnumerable<Gizmo> __result)
    {
        if (Multiplayer.Client != null) __result = layer.Commands(__instance, __result, Set);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void Set(ThingWithComps building, bool value) => layer.Set(building, value);
}
