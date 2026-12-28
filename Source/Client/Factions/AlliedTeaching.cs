using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using Multiplayer.Client.Util;
using RimWorld;
using Verse;
using Verse.AI;

namespace Multiplayer.Client.Factions;

static class AlliedTeaching
{
    static IEnumerable<Pawn> Allies(Pawn pawn)
    {
        if (AlliedStorage.Current(pawn.Map) is not { allies.Length: > 0 }) yield break;
        foreach (var ally in pawn.Map.MpComp().Residents)
            if (PlayerRelations.Allied(pawn.Faction, ally.colony))
                foreach (var other in pawn.Map.mapPawns.FreeHumanlikesSpawnedOfFaction(ally.colony))
                    yield return other;
    }

    [HarmonyPatch(typeof(SchoolUtility), nameof(SchoolUtility.FindTeacher))]
    static class Teacher
    {
        static void Postfix(Pawn child, ref Pawn __result)
        {
            __result ??= Allies(child).FirstOrDefault(teacher => SchoolUtility.CanTeachNow(teacher) &&
                teacher.CanReach(child, PathEndMode.Touch, Danger.Deadly));
        }
    }

    [HarmonyPatch(typeof(WorkGiver_Teach), nameof(WorkGiver_Teach.PotentialWorkThingsGlobal))]
    static class Students
    {
        static void Postfix(Pawn teacher, ref IEnumerable<Thing> __result)
        {
            var students = Allies(teacher).Where(SchoolUtility.NeedsTeacher).ToList<Thing>();
            if (students.Count != 0) __result = __result.Concat(students);
        }
    }

    [HarmonyPatch(typeof(WorkGiver_Teach), nameof(WorkGiver_Teach.HasJobOnThing))]
    static class OwnFirst
    {
        static void Postfix(WorkGiver_Teach __instance, Pawn pawn, Thing t, bool forced, ref bool __result)
        {
            if (!__result || forced || !PlayerRelations.Allied(pawn.Faction, t.Faction)) return;
            foreach (var own in pawn.Map.mapPawns.SpawnedPawnsInFaction(pawn.Faction))
                if (SchoolUtility.NeedsTeacher(own) && __instance.HasJobOnThing(pawn, own))
                {
                    __result = false;
                    return;
                }
        }
    }

    [HarmonyPatch]
    static class Desk
    {
        static MethodBase TargetMethod() =>
            MpMethodUtil.GetLambda(typeof(SchoolUtility), nameof(SchoolUtility.ClosestSchoolDesk));

        static void Postfix(Pawn ___child, Thing __0, ref bool __result) =>
            __result = __result && AlliedJobs.CanUse(___child.Faction, __0.Faction);
    }
}
