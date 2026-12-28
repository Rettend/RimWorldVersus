using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;
using Verse;

namespace Multiplayer.Client;

// The game never frees the meshes of area and grid overlays.
[HarmonyPatch(typeof(CellBoolDrawer), nameof(CellBoolDrawer.RegenerateMesh))]
static class AreaOverlayMeshes
{
    private static readonly HashSet<CellBoolDrawer> drawers = [];

    static void Postfix(CellBoolDrawer __instance)
    {
        if (Multiplayer.Client != null) drawers.Add(__instance);
    }

    internal static void Destroy()
    {
        foreach (var drawer in drawers)
        {
            foreach (var mesh in drawer.meshes)
                Object.Destroy(mesh);
            drawer.meshes.Clear();
            drawer.SetDirty();
        }
        drawers.Clear();
    }
}
