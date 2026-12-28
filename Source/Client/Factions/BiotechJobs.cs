using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using RimWorld;
using Verse;
using Verse.AI;

namespace Multiplayer.Client.Factions;

[HarmonyPatch(typeof(GeneUtility), nameof(GeneUtility.CanAbsorbXenogerm))]
static class CaptiveGenes
{
    internal static bool Allowed(Pawn subject, Faction actor) =>
        subject == null || !PlayerRelations.Active || !PlayerRelations.Player(actor) ||
        Captivity.Captor(subject) is not { } captor || captor == actor;

    static bool Prefix(Pawn pawn) => Allowed(pawn, Faction.OfPlayer);
}

[HarmonyPatch]
static class CaptiveAbilities
{
    static IEnumerable<MethodBase> TargetMethods()
    {
        foreach (var type in new[] { typeof(CompAbilityEffect_ReimplantXenogerm), typeof(CompAbilityEffect_BloodfeederBite) })
        {
            yield return AccessTools.Method(type, nameof(CompAbilityEffect.Valid), [typeof(LocalTargetInfo), typeof(bool)]);
            yield return AccessTools.Method(type, nameof(CompAbilityEffect.Apply), [typeof(LocalTargetInfo), typeof(LocalTargetInfo)]);
        }
    }

    static bool Prefix(CompAbilityEffect __instance, LocalTargetInfo __0) =>
        CaptiveGenes.Allowed(__0.Pawn, CommandTarget.Owner(__instance.parent.pawn));
}

[HarmonyPatch(typeof(GeneUtility), nameof(GeneUtility.GiveReimplantJob))]
static class AbsorbOrder
{
    static bool Prefix(Pawn pawn, Pawn targPawn) => CaptiveGenes.Allowed(targPawn, pawn.Faction);
}

[HarmonyPatch(typeof(Recipe_ExtractHemogen), nameof(Recipe_ExtractHemogen.ApplyOnPawn))]
static class ExtractHemogen
{
    static bool Prefix(Pawn pawn, Pawn billDoer) => CaptiveGenes.Allowed(pawn, billDoer?.Faction);
}

[HarmonyPatch(typeof(JobDriver), nameof(JobDriver.SetupToils))]
static class BiotechJobs
{
    internal static bool Machine(Thing t) =>
        t is Building_GeneExtractor or Building_GrowthVat or Building_SubcoreScanner or Building_GeneAssembler;

    static bool Invalid(JobDriver driver)
    {
        var job = driver.job;
        var actor = driver.pawn.Faction;
        var a = job.targetA.Thing;
        var b = job.targetB.Thing;
        if (driver is JobDriver_AbsorbXenogerm or JobDriver_PrisonerBloodfeed || job.def == JobDefOf.DeliverToBed)
            return !CaptiveGenes.Allowed(a as Pawn, actor);
        var building = driver is JobDriver_HaulToContainer or JobDriver_CarryGenepackToContainer ? b : a;
        if (driver is JobDriver_CarryGenepackToContainer && PlayerRelations.Allied(actor, building?.Faction))
            return false;
        return PlayerRelations.Pair(building?.Faction, actor) ||
               driver is JobDriver_CarryToBuilding && !CaptiveGenes.Allowed(b as Pawn, actor);
    }

    static void Postfix(JobDriver __instance)
    {
        if (!PlayerRelations.Active) return;
        var job = __instance.job;
        if (__instance is JobDriver_AbsorbXenogerm or JobDriver_PrisonerBloodfeed or JobDriver_CreateXenogerm
            or JobDriver_CarryGenepackToContainer ||
            __instance is JobDriver_HaulToContainer && Machine(job.targetB.Thing) ||
            __instance is JobDriver_CarryToBuilding or JobDriver_EnterBuilding && Machine(job.targetA.Thing) ||
            job.def == JobDefOf.DeliverToBed && job.targetA.Thing is Pawn { Deathresting: true })
            __instance.AddFailCondition(() => Invalid(__instance));
    }
}

[HarmonyPatch]
static class BiotechWork
{
    static IEnumerable<MethodBase> TargetMethods()
    {
        foreach (var type in new[] { typeof(WorkGiver_CarryToBuilding), typeof(WorkGiver_CreateXenogerm),
                     typeof(WorkGiver_HaulToGrowthVat), typeof(WorkGiver_HaulToSubcoreScanner) })
            yield return AccessTools.Method(type, nameof(WorkGiver_Scanner.HasJobOnThing));
    }

    static bool Prefix(Pawn pawn, Thing t) => !BiotechJobs.Machine(t) || !PlayerRelations.Pair(t.Faction, pawn.Faction);
}

[HarmonyPatch]
static class BiotechPatients
{
    static IEnumerable<MethodBase> TargetMethods()
    {
        foreach (var type in new[] { typeof(Building_GeneExtractor), typeof(Building_GrowthVat), typeof(Building_SubcoreScanner) })
            yield return AccessTools.Method(type, nameof(Building_Enterable.CanAcceptPawn));
    }

    static bool Prefix(Building_Enterable __instance, Pawn __0, ref AcceptanceReport __result)
    {
        if (__0 == null || !PlayerRelations.Pair(__instance.Faction, CommandTarget.Owner(__0))) return true;
        __result = false;
        return false;
    }
}

[HarmonyPatch(typeof(CompAffectedByFacilities), nameof(CompAffectedByFacilities.CanLinkTo))]
static class GeneFacilities
{
    internal static bool Prefix(CompAffectedByFacilities __instance, Thing facility) =>
        __instance.parent is not Building_GeneAssembler || __instance.parent.Faction == facility.Faction || !PlayerRelations.Active ||
        facility.TryGetComp<CompGenepackContainer>() != null && PlayerRelations.Allied(__instance.parent.Faction, facility.Faction);
}

[HarmonyPatch(typeof(Thing), nameof(Thing.SetFaction))]
static class RefreshGeneLinks
{
    static void Postfix(Thing __instance)
    {
        if (__instance is not Building building || !building.Spawned || !PlayerRelations.Active) return;
        if (building is Building_GeneAssembler)
            building.TryGetComp<CompAffectedByFacilities>()?.Notify_ThingChanged();
        else if (building.TryGetComp<CompFacility>() is { } facility &&
                 ((CompProperties_Facility)facility.props).linkableBuildings?.Contains(ThingDefOf.GeneAssembler) == true)
            facility.Notify_ThingChanged();
    }
}
