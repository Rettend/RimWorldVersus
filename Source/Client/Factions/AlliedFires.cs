using HarmonyLib;
using RimWorld;
using Verse;
using Verse.AI;

namespace Multiplayer.Client.Factions;

[HarmonyPatch(typeof(WorkGiver_FightFires), nameof(WorkGiver_FightFires.HasJobOnThing))]
static class AlliedFires
{
    static bool Prefix(WorkGiver_FightFires __instance, Pawn pawn, Thing t, bool forced, ref bool __result)
    {
        if (forced || t is not Fire fire || fire.parent is Pawn || pawn.Map.areaManager.Home[t.Position] ||
            AlliedStorage.Current(pawn.Map) is not { allies.Length: > 0 } data) return true;
        foreach (var ally in data.allies)
        {
            if (!ally.areaManager.Home[t.Position]) continue;
            foreach (var own in pawn.Map.listerThings.ThingsOfDef(ThingDefOf.Fire))
                if (pawn.Map.areaManager.Home[own.Position] && !own.IsForbidden(pawn) &&
                    __instance.HasJobOnThing(pawn, own) && pawn.CanReach(own, PathEndMode.Touch, Danger.Deadly))
                    return false;
            __result = !pawn.WorkTagIsDisabled(WorkTags.Firefighting) &&
                (pawn.Position.DistanceToSquared(t.Position) <= 225 || pawn.CanReserve(t)) &&
                !WorkGiver_FightFires.FireIsBeingHandled(fire, pawn);
            return false;
        }
        return true;
    }
}
