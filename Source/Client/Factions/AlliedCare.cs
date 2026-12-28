using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using Multiplayer.Client.Util;
using RimWorld;
using Verse;
using Verse.AI;

namespace Multiplayer.Client.Factions;

static class AlliedCare
{
    static bool Patient(Pawn patient, Faction helper) =>
        PlayerRelations.Allied(helper, patient.Faction) && patient.RaceProps.Humanlike &&
        !patient.IsPrisoner && !patient.IsSlave && patient.HostFaction == null &&
        !patient.IsQuestLodger() && !patient.IsWildMan() && !patient.Drafted && !patient.IsFighting();

    [HarmonyPatch]
    static class Operations
    {
        static IEnumerable<MethodBase> TargetMethods()
        {
            yield return AccessTools.Method(typeof(WorkGiver_DoBill), "JobOnThing");
            yield return AccessTools.Method(typeof(WorkGiver_TakeToBedToOperate), "HasJobOnThing");
        }

        static bool Prefix(Pawn pawn, Thing __1, bool forced) =>
            forced || __1 is not Pawn patient || !PlayerRelations.Allied(pawn.Faction, patient.Faction) ||
            Captivity.CanOperate(patient, pawn.Faction);
    }

    [HarmonyPatch(typeof(WorkGiver_RescueDowned), nameof(WorkGiver_RescueDowned.ShouldSkip))]
    static class RescueScan
    {
        static void Postfix(Pawn pawn, bool forced, ref bool __result)
        {
            if (!__result || forced || AlliedStorage.Current(pawn.Map) is not { allies.Length: > 0 }) return;
            foreach (var other in pawn.Map.mapPawns.SpawnedDownedPawns)
                if (Patient(other, pawn.Faction) && !other.InBed())
                {
                    __result = false;
                    return;
                }
        }
    }

    [HarmonyPatch]
    static class Assistance
    {
        static IEnumerable<MethodBase> TargetMethods()
        {
            yield return AccessTools.Method(typeof(WorkGiver_Tend), "HasJobOnThing");
            yield return AccessTools.Method(typeof(WorkGiver_FeedPatient), "HasJobOnThing");
            yield return AccessTools.Method(typeof(WorkGiver_RescueDowned), "HasJobOnThing");
            yield return MpMethodUtil.GetLambda(typeof(JobDriver_FoodFeedPatient), "MakeNewToils", lambdaOrdinal: 0);
            yield return MpMethodUtil.GetLambda(typeof(JobDriver_TendPatient), "MakeNewToils", lambdaOrdinal: 1);
        }

        static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
        {
            foreach (var instruction in instructions)
            {
                if (instruction.operand is MethodInfo method)
                {
                    if (method.DeclaringType == typeof(HealthAIUtility) && method.Name == "CanRescueNow")
                        instruction.operand = AccessTools.Method(typeof(Assistance), nameof(Rescue));
                    if (method.DeclaringType == typeof(HealthAIUtility) && method.Name == "ShouldBeTendedNowByPlayer")
                        instruction.operand = AccessTools.Method(typeof(Assistance), nameof(Tend));
                    if (method.DeclaringType == typeof(FoodUtility) && method.Name == "ShouldBeFedBySomeone")
                        instruction.operand = AccessTools.Method(typeof(Assistance), nameof(StillNeedsFood));
                    if (method.DeclaringType == typeof(FeedPatientUtility) && method.Name == "ShouldBeFed")
                        instruction.operand = AccessTools.Method(typeof(Assistance), nameof(Feed));
                }
                yield return instruction;
            }
        }

        static bool Rescue(Pawn rescuer, Pawn patient, bool forced)
        {
            if (forced || !Patient(patient, rescuer.Faction))
                return HealthAIUtility.CanRescueNow(rescuer, patient, forced);
            return HealthAIUtility.WantsToBeRescued(patient) && !patient.IsForbidden(rescuer) &&
                !GenAI.EnemyIsNear(patient, 25f) && rescuer.CanReserveAndReach(patient, PathEndMode.OnCell, Danger.Deadly);
        }

        static bool Tend(Pawn patient)
        {
            if (!Patient(patient, Faction.OfPlayer)) return HealthAIUtility.ShouldBeTendedNowByPlayer(patient);
            using var scope = new FactionMapScope(patient.MapHeld, patient.Faction);
            return HealthAIUtility.ShouldBeTendedNowByPlayer(patient);
        }

        static bool StillNeedsFood(Pawn patient) => PlayerRelations.Allied(Faction.OfPlayer, patient.Faction) &&
            patient.HostFaction == null ? Patient(patient, Faction.OfPlayer) && Feed(patient) :
            FoodUtility.ShouldBeFedBySomeone(patient);

        static bool Feed(Pawn patient)
        {
            if (!Patient(patient, Faction.OfPlayer)) return FeedPatientUtility.ShouldBeFed(patient);
            using var scope = new FactionMapScope(patient.MapHeld, patient.Faction);
            return FeedPatientUtility.ShouldBeFed(patient);
        }
    }

    [HarmonyPatch(typeof(JobGiver_Work), nameof(JobGiver_Work.TryIssueJobPackage))]
    static class Search
    {
        [System.ThreadStatic] static (Pawn pawn, JobGiver_Work giver, bool? local) current;

        static void Prefix(JobGiver_Work __instance, Pawn pawn, out (Pawn, JobGiver_Work, bool?) __state)
        {
            __state = current;
            current = (pawn, __instance, null);
        }

        static void Finalizer((Pawn, JobGiver_Work, bool?) __state) => current = __state;

        internal static bool Local(Pawn pawn)
        {
            if (pawn.workSettings == null) return false;
            if (current.pawn == pawn && current.local.HasValue) return current.local.Value;
            bool found = HasWork(pawn, pawn.workSettings.WorkGiversInOrderEmergency) ||
                         HasWork(pawn, pawn.workSettings.WorkGiversInOrderNormal);
            if (current.pawn == pawn) current.local = found;
            return found;
        }

        static bool HasWork(Pawn pawn, List<WorkGiver> givers)
        {
            foreach (var giver in givers)
            {
                if (giver is not (WorkGiver_Tend or WorkGiver_RescueDowned or WorkGiver_FeedPatient)) continue;
                if (current.pawn == pawn && !current.giver.PawnCanUseWorkGiver(pawn, giver)) continue;
                var scanner = (WorkGiver_Scanner)giver;
                foreach (var candidate in scanner.PotentialWorkThingsGlobal(pawn))
                    if (candidate is Pawn other && (other.HostFaction ?? other.Faction) == pawn.Faction &&
                        !other.IsForbidden(pawn) && scanner.HasJobOnThing(pawn, other) &&
                        pawn.CanReach(other, scanner.PathEndMode, scanner.MaxPathDanger(pawn))) return true;
            }
            return false;
        }
    }

    [HarmonyPatch]
    static class LocalFirst
    {
        static IEnumerable<MethodBase> TargetMethods()
        {
            yield return AccessTools.Method(typeof(WorkGiver_Tend), "HasJobOnThing");
            yield return AccessTools.Method(typeof(WorkGiver_FeedPatient), "HasJobOnThing");
            yield return AccessTools.Method(typeof(WorkGiver_RescueDowned), "HasJobOnThing");
        }

        static void Postfix(Pawn pawn, Thing t, bool forced, ref bool __result)
        {
            if (!__result || forced || t is not Pawn patient || patient.HostFaction == pawn.Faction ||
                !PlayerRelations.Allied(pawn.Faction, patient.Faction)) return;
            __result = Patient(patient, pawn.Faction) && !Search.Local(pawn);
        }
    }

    [HarmonyPatch(typeof(WorkGiver_TakeToBed), nameof(WorkGiver_TakeToBed.FindBed))]
    static class PatientBed
    {
        static bool Prefix(WorkGiver_TakeToBed __instance, Pawn pawn, Pawn patient, ref Building_Bed __result)
        {
            if (__instance is not WorkGiver_RescueDowned || !Patient(patient, pawn.Faction)) return true;
            using var scope = new FactionMapScope(pawn.Map, patient.Faction);
            __result = RestUtility.FindBedFor(patient, pawn, false, false, patient.GuestStatus);
            return __result == null;
        }
    }

    [HarmonyPatch(typeof(RestUtility), nameof(RestUtility.IsValidBedFor))]
    static class BedFaction
    {
        static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
        {
            var getter = AccessTools.PropertyGetter(typeof(Thing), nameof(Thing.Faction));
            foreach (var instruction in instructions)
            {
                if (instruction.Calls(getter))
                {
                    yield return new CodeInstruction(OpCodes.Ldarg_1).MoveLabelsFrom(instruction);
                    yield return CodeInstruction.Call(typeof(BedFaction), nameof(Owner));
                }
                else yield return instruction;
            }
        }

        static Faction Owner(Thing thing, Pawn sleeper) =>
            thing is Pawn traveler && sleeper.Downed && sleeper.Faction == Faction.OfPlayer &&
            Patient(sleeper, traveler.Faction) ? sleeper.Faction : thing.Faction;
    }

    [HarmonyPatch(typeof(Pawn_Ownership), nameof(Pawn_Ownership.ClaimBedIfNonMedical))]
    static class TemporaryBed
    {
        static bool Prefix(Pawn ___pawn, Building_Bed newBed) =>
            !PlayerRelations.Allied(___pawn.Faction, newBed?.Faction);
    }
}
