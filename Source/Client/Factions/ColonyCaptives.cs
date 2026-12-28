using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using RimWorld.QuestGen;
using Verse;
using Verse.AI;

namespace Multiplayer.Client.Factions;

static class Captivity
{
    internal static Faction Captor(Pawn pawn) => pawn.IsPrisoner ? pawn.HostFaction : pawn.IsSlave ? pawn.Faction : null;

    internal static bool CanOperate(Pawn pawn, Faction actor)
    {
        if (!PlayerRelations.Active) return true;
        if (!PlayerRelations.Player(actor) || pawn == null || pawn.Dead) return false;
        if (pawn.IsPrisoner || pawn.IsSlave) return Captor(pawn) == actor;
        if (PlayerRelations.Player(pawn.Faction)) return pawn.Faction == actor;
        return pawn.HostFaction == actor || pawn.Downed && !pawn.RaceProps.Humanlike &&
            pawn.CurrentBed()?.Faction == actor;
    }

    internal static bool CanTreat(Pawn pawn, Faction actor)
    {
        if (CanOperate(pawn, actor)) return true;
        if (!PlayerRelations.Player(actor) || pawn == null || pawn.Dead || pawn.IsPrisoner || pawn.IsSlave) return false;
        if (PlayerRelations.Player(pawn.Faction))
            return pawn.Downed && pawn.RaceProps.Animal && pawn.CurrentBed()?.Faction == actor;
        return pawn.ParentHolder is Building_HoldingPlatform platform && platform.Faction == actor ||
            pawn.CurrentBed()?.Faction == actor;
    }

    internal static bool Survivor(Pawn pawn, Faction faction, bool forRestart)
    {
        if (pawn.Faction != faction && (forRestart || !pawn.IsSlave || pawn.SlaveFaction != faction))
            return false;
        if (pawn.wasLeftBehindStartingPawn || pawn.Dead || pawn.Destroyed || !pawn.RaceProps.Humanlike)
            return false;
        if (forRestart && (pawn.DevelopmentalStage & (DevelopmentalStage.Newborn | DevelopmentalStage.Baby)) != 0)
            return false;
        return !forRestart || ((!pawn.IsPrisoner || pawn.HostFaction == faction) && !PawnUtility.IsKidnappedPawn(pawn));
    }
}

[HarmonyPatch(typeof(RecruitUtility), nameof(RecruitUtility.Recruit))]
static class RecruitOwnCaptives
{
    internal static bool Prefix(Pawn pawn, Faction faction) => !PlayerRelations.Pair(faction, Captivity.Captor(pawn));
}

// Only colony selection, orders and work require ownership. Pawn simulation and registration use native status.
[HarmonyPatch]
static class CaptiveOrders
{
    static readonly Type[] consumers =
    [
        typeof(Building_GeneExtractor), typeof(Building_SubcoreScanner), typeof(CaravanFormingUtility),
        typeof(CompAbilityEffect_BloodfeederBite), typeof(CompAbilityEffect_Farskip),
        typeof(CompAbilityEffect_OffsetPrisonerResistance), typeof(CompAbilityEffect_ReimplantXenogerm),
        typeof(CompAbilityEffect_StartTrial), typeof(CompAssignableToPawn_Bed), typeof(CompShuttle),
        typeof(CompStudiable), typeof(Dialog_ChooseThingsForNewColony), typeof(Dialog_MapSearch),
        typeof(FloatMenuOptionProvider_CarryDeathrestingToCasket),
        typeof(FloatMenuOptionProvider_CarryPawnToExit),
        typeof(FloatMenuOptionProvider_CarryToBiosculpterPod),
        typeof(FloatMenuOptionProvider_CarryToShuttle), typeof(FloatMenuOptionProvider_CarryingPawn),
        typeof(FloatMenuOptionProvider_DraftedTend), typeof(FloatMenuOptionProvider_PrisonerBloodfeed),
        typeof(FloatMenuOptionProvider_ReturnSlaveToBed), typeof(FloatMenuOptionProvider_Xenogerm),
        typeof(GeneGizmo_Resource), typeof(GeneGizmo_ResourceHemogen), typeof(Gizmo_GrowthTier),
        typeof(GravshipUtility), typeof(ITab_Pawn_Gear), typeof(ITab_Pawn_Health),
        typeof(ITab_Pawn_Prisoner), typeof(ITab_Pawn_Slave), typeof(ITab_Pawn_Visitor),
        typeof(IncidentWorker_DiseaseHuman), typeof(IncidentWorker_GoldenCubeArrival),
        typeof(IncidentWorker_UnnaturalCorpseArrival), typeof(JobDriver_ChatWithPrisoner),
        typeof(JobDriver_ConvertPrisoner), typeof(JobDriver_EmancipateSlave),
        typeof(JobDriver_EnslaveOrReduceWillPrisoner), typeof(JobDriver_Execute),
        typeof(JobDriver_ExecuteSlave), typeof(JobDriver_FoodDeliver),
        typeof(JobDriver_InterrogatePrisoner), typeof(JobDriver_PrisonerBloodfeed),
        typeof(JobDriver_ReleasePrisoner), typeof(JobDriver_SuppressSlave), typeof(JobDriver_TakeToBed),
        typeof(JobGiver_GetHemogen), typeof(MapPawns), typeof(PawnsFinder), typeof(QuestGen_Pawns),
        typeof(QuestNode_GetPawn), typeof(QuestNode_Root_MysteriousCargo), typeof(QuestPart_JoinPlayer),
        typeof(QuestUtility), typeof(RitualRolePrisoner), typeof(RitualRolePrisonerOrSlave),
        typeof(StorytellerUtility), typeof(StorytellerUtilityPopulation), typeof(StrippableUtility),
        typeof(TargetingParameters), typeof(Toils_Interpersonal), typeof(TransferableOneWayWidget),
        typeof(TransferableUIUtility), typeof(WardenFeedUtility), typeof(WorkGiver_CarryToBuilding),
        typeof(WorkGiver_TakeToBedToOperate), typeof(WorkGiver_Warden),
        typeof(WorkGiver_Warden_DeliverFood), typeof(Xenogerm),
    ];

    static readonly MethodInfo prisoner = AccessTools.PropertyGetter(typeof(Pawn), nameof(Pawn.IsPrisonerOfColony));
    static readonly MethodInfo slave = AccessTools.PropertyGetter(typeof(Pawn), nameof(Pawn.IsSlaveOfColony));

    static IEnumerable<Type> WithClosures(Type type)
    {
        yield return type;
        foreach (var nested in type.GetNestedTypes(BindingFlags.NonPublic | BindingFlags.Public))
            foreach (var child in WithClosures(nested)) yield return child;
    }

    internal static IEnumerable<MethodBase> TargetMethods()
    {
        foreach (var type in consumers.SelectMany(WithClosures))
            foreach (var method in AccessTools.GetDeclaredMethods(type))
            {
                if (method.ContainsGenericParameters || method.GetMethodBody() == null ||
                    type == typeof(MapPawns) && method.Name != "get_PrisonersOfColony" ||
                    type == typeof(Building_GeneExtractor) && method.Name == "Finish") continue;
                if (PatchProcessor.ReadMethodBody(method).Any(i => Equals(i.Value, prisoner) || Equals(i.Value, slave)))
                    yield return method;
            }
    }

    internal static bool Prisoner(Pawn pawn) => pawn.IsPrisonerOfColony &&
        (!PlayerRelations.Active || pawn.HostFaction == Faction.OfPlayer);

    internal static bool Slave(Pawn pawn) => pawn.IsSlaveOfColony &&
        (!PlayerRelations.Active || pawn.Faction == Faction.OfPlayer);

    static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
    {
        foreach (var instruction in instructions)
        {
            if (instruction.Calls(prisoner) || instruction.Calls(slave))
            {
                instruction.operand = AccessTools.Method(typeof(CaptiveOrders), instruction.Calls(prisoner) ? nameof(Prisoner) : nameof(Slave));
                instruction.opcode = OpCodes.Call;
            }
            yield return instruction;
        }
    }
}

[HarmonyPatch]
static class ColonyCaptives
{
    static IEnumerable<MethodBase> TargetMethods()
    {
        yield return AccessTools.PropertyGetter(typeof(MapPawns), nameof(MapPawns.PrisonersOfColonySpawned));
        yield return AccessTools.PropertyGetter(typeof(MapPawns), nameof(MapPawns.SlavesOfColonySpawned));
        yield return AccessTools.PropertyGetter(typeof(MapPawns), nameof(MapPawns.SlavesAndPrisonersOfColonySpawned));
    }

    static void Postfix(ref List<Pawn> __result)
    {
        if (PlayerRelations.Active && __result.Count != 0)
            __result = __result.FindAll(p => Captivity.Captor(p) == Faction.OfPlayer);
    }
}
