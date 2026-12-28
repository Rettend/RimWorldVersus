using HarmonyLib;
using RimWorld;
using Verse;

namespace Multiplayer.Client;

// The game clears orders only from the active colony's list, so other colonies kept orders on things that were gone.
static class StaleDesignations
{
    public static void ClearForAllColonies(Thing thing)
    {
        if (Multiplayer.Client == null || !thing.def.selectable)
            return;

        foreach (var map in Find.Maps)
        {
            if (map.MpComp() is not { } comp)
                continue;

            foreach (var data in comp.factionData.Values)
                data.designationManager.RemoveAllDesignationsOn(thing);
        }
    }
}

[HarmonyPatch(typeof(Thing), "RemoveAllReservationsAndDesignationsOnThis")]
static class ClearDestroyedDesignations
{
    static void Postfix(Thing __instance) => StaleDesignations.ClearForAllColonies(__instance);
}

[HarmonyPatch(typeof(ThingOwner), "NotifyAdded")]
static class ClearContainedDesignations
{
    static void Postfix(ThingOwner __instance, Thing item)
    {
        if (ThingOwnerUtility.ShouldRemoveDesignationsOnAddedThings(__instance.owner))
            StaleDesignations.ClearForAllColonies(item);
    }
}

[HarmonyPatch(typeof(Pawn), nameof(Pawn.SetFaction))]
static class ClearChangedFactionDesignations
{
    static void Prefix(Pawn __instance, Faction newFaction)
    {
        if (__instance.Spawned && newFaction != __instance.Faction)
            StaleDesignations.ClearForAllColonies(__instance);
    }
}
