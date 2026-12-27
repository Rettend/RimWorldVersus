using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse.Profile;

namespace Multiplayer.Client.Factions;

// Keep the native draw calls, expanded screen rectangle, priority, highlights
// and hit-testing. There is still exactly one selectable settlement at the tile.
[HarmonyPatch(typeof(WorldRenderer), nameof(WorldRenderer.DrawWorldLayers))]
static class SharedSettlementRefreshPatch
{
    static void Prefix() => SharedSettlementPresentation.Refresh();
}

[HarmonyPatch(typeof(Settlement), nameof(Settlement.Material), MethodType.Getter)]
static class SharedSettlementMaterialPatch
{
    static void Postfix(Settlement __instance, ref Material __result)
    {
        if (SharedSettlementPresentation.TryGet(__instance, out var appearance))
            __result = appearance.GetMaterial(__result);
    }
}

[HarmonyPatch(typeof(Settlement), nameof(Settlement.ExpandingIcon), MethodType.Getter)]
static class SharedSettlementIconPatch
{
    static void Postfix(Settlement __instance, ref Texture2D __result)
    {
        if (SharedSettlementPresentation.TryGet(__instance, out var appearance))
            __result = appearance.GetIcon(__result);
    }
}

[HarmonyPatch(typeof(WorldObject), nameof(WorldObject.ExpandingIconColor), MethodType.Getter)]
static class SharedSettlementIconColorPatch
{
    static void Postfix(WorldObject __instance, ref Color __result)
    {
        if (!SharedSettlementPresentation.TryGet(__instance, out var appearance))
            return;

        // Native GUI drawing asks for the tint before asking for the icon.
        // Generate it now so a failed texture copy keeps the original tint.
        _ = __instance.ExpandingIcon;
        __result = appearance.HasIcon ? Color.white : __instance.def.expandingIconColor ?? __instance.Faction.Color;
    }
}

[HarmonyPatch(typeof(WorldObject), nameof(WorldObject.AppendFactionToInspectString), MethodType.Getter)]
static class SharedSettlementInspectFactionPatch
{
    static void Postfix(WorldObject __instance, ref bool __result)
    {
        if (SharedSettlementPresentation.TryGet(__instance, out _))
            __result = false;
    }
}

[HarmonyPatch(typeof(WorldObject), nameof(WorldObject.GetInspectString))]
static class SharedSettlementInspectPatch
{
    static void Postfix(WorldObject __instance, ref string __result)
    {
        if (SharedSettlementPresentation.TryGet(__instance, out var appearance))
            __result = appearance.FactionLine + (string.IsNullOrEmpty(__result) ? "" : "\n" + __result);
    }
}

[HarmonyPatch(typeof(Settlement), nameof(Settlement.GetInspectString))]
static class SharedSettlementRelationPatch
{
    static void Postfix(Settlement __instance, ref string __result) =>
        __result = SharedSettlementPresentation.InspectString(__instance, __result);
}

[HarmonyPatch(typeof(MemoryUtility), nameof(MemoryUtility.ClearAllMapsAndWorld))]
static class SharedSettlementClearPatch
{
    static void Prefix() => SharedSettlementPresentation.Clear();
}
