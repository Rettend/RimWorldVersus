using System.Collections.Generic;
using System.Reflection;
using System.Runtime.CompilerServices;
using HarmonyLib;
using Verse;

namespace Multiplayer.Client.ModCompat;

internal static class SenseOfDepth
{
    private static BuildingLayer layer;

    internal static ModPatches Resolve(Assembly assembly)
    {
        var plan = new ModPatches(assembly, typeof(SenseOfDepth));
        const string comp = "SenseOfDepthForTallBuilding.CompBackSideLayer";
        layer = new BuildingLayer(plan, assembly, comp, "toggleBSL");
        plan.Add(comp, "Initialize", "Void(CompProperties)", postfix: nameof(Initialize));
        plan.Add("SenseOfDepthForTallBuilding.Patches.Patch_BuildableDef_Altitude", "Postfix",
            "static Void(Thing,Vector3&)", prefix: nameof(Visual));
        plan.sync = AccessTools.Method(typeof(SenseOfDepth), nameof(Set));
        return plan;
    }

    private static bool Visual() => Multiplayer.Client == null || Multiplayer.InInterface;

    private static void Initialize(ThingComp __instance) => layer.Initialize(__instance);

    private static void Wire(ThingComp __instance, ref IEnumerable<Gizmo> __result)
    {
        if (Multiplayer.Client != null) __result = layer.Commands(__instance, __result, Set);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void Set(ThingWithComps building, bool value) => layer.Set(building, value);
}
