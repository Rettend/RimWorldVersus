using HarmonyLib;
using RimWorld;
using Verse;

namespace Multiplayer.Client;

// Building.DeSpawn notifies only the currently installed faction's manager.
// Both DestroyMined and ordinary destruction pass through this notification.
[HarmonyPatch(typeof(DesignationManager), nameof(DesignationManager.Notify_BuildingDespawned))]
static class MiningDesignations
{
    static void Postfix(DesignationManager __instance, Thing b)
    {
        if (Multiplayer.Client == null || !b.def.mineable)
            return;

        var mapComp = __instance.map.MpComp();
        if (mapComp == null)
            return;

        // factionData is sorted by faction ID. Address each manager directly:
        // mining removal callbacks do not need a faction-context switch, and
        // this must not depend on which faction a client is viewing.
        foreach (var data in mapComp.factionData.Values)
            foreach (var cell in b.OccupiedRect())
            {
                data.designationManager.TryRemoveDesignation(cell, DesignationDefOf.Mine);
                data.designationManager.TryRemoveDesignation(cell, DesignationDefOf.MineVein);
            }
    }
}
