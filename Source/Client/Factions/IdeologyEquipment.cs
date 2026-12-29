using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using RimWorld;
using Verse;

namespace Multiplayer.Client.Factions;

static class IdeologyEquipment
{
    internal static Faction Host(Pawn pawn)
    {
        if (pawn == null) return null;
        return pawn.IsSlave ? pawn.Faction : pawn.HostFaction;
    }

    internal static Faction Colony(Pawn pawn) =>
        Host(pawn) ?? pawn?.Faction;

    internal static bool CanUse(Thing building, Pawn pawn)
    {
        if (!PlayerRelations.Active) return true;
        if (building == null || pawn == null) return false;

        var owner = building.Faction;
        var colony = Colony(pawn);

        if (!PlayerRelations.Player(owner) && !PlayerRelations.Player(colony))
            return true;

        return owner != null && owner == colony;
    }

    internal static Ideo ConversionTarget(Pawn recipient)
    {
        if (!PlayerRelations.Active || !ModsConfig.IdeologyActive)
            return null;

        var host = Host(recipient);
        return PlayerRelations.Player(host) ? host.ideos?.PrimaryIdeo : null;
    }

    internal static bool CanConvert(Pawn initiator, Pawn recipient)
    {
        if (!PlayerRelations.Active) return true;
        if (initiator == null || recipient == null) return false;

        var host = Host(recipient);
        if (!PlayerRelations.Player(host))
            return !PlayerRelations.Pair(Colony(initiator), recipient.Faction);

        return Colony(initiator) == host &&
            host.ideos?.PrimaryIdeo is { } primary &&
            initiator.Ideo == primary && recipient.Ideo != primary;
    }
}

[HarmonyPatch(typeof(CompBiosculpterPod), nameof(CompBiosculpterPod.CannotUseNowPawnReason))]
static class ColonyPodPawn
{
    static bool Prefix(CompBiosculpterPod __instance, Pawn p, ref string __result)
    {
        if (IdeologyEquipment.CanUse(__instance.parent, p)) return true;

        __result = "MpVersusEquipmentOtherColony".Translate();
        return false;
    }
}

[HarmonyPatch(typeof(CompBiosculpterPod), nameof(CompBiosculpterPod.CanAcceptOnceCycleChosen))]
static class ColonyPodAcceptance
{
    static bool Prefix(CompBiosculpterPod __instance, Pawn pawn, ref bool __result)
    {
        if (IdeologyEquipment.CanUse(__instance.parent, pawn)) return true;

        __result = false;
        return false;
    }
}

[HarmonyPatch(typeof(CompBiosculpterPod), nameof(CompBiosculpterPod.PrepareCycleJob))]
static class ColonyPodOrder
{
    static bool Prefix(CompBiosculpterPod __instance, Pawn hauler, Pawn biosculptee) =>
        IdeologyEquipment.CanUse(__instance.parent, hauler) &&
        IdeologyEquipment.CanUse(__instance.parent, biosculptee);
}

[HarmonyPatch(typeof(CompBiosculpterPod), nameof(CompBiosculpterPod.HasBiotunedAutoAgeReversePod))]
static class ColonyPodAutoAge
{
    static void Postfix(Pawn pawn, ref bool __result)
    {
        if (!PlayerRelations.Active || !__result) return;

        var pods = CompBiosculpterPod.BiotunedPods(pawn);

        __result = pods != null && pods.Any(pod =>
            pod.parent.Spawned &&
            pod.AutoAgeReversal &&
            IdeologyEquipment.CanUse(pod.parent, pawn));
    }
}

[HarmonyPatch(typeof(CompBiosculpterPod), nameof(CompBiosculpterPod.CanReachRequiredIngredients))]
static class ColonyPodIngredients
{
    static void Prefix(ref bool useCache)
    {
        if (Multiplayer.Client != null) useCache = false;
    }
}

[HarmonyPatch]
static class ColonyPodGizmoAge
{
    static readonly FieldInfo autoAge = AccessTools.Field(
        typeof(CompBiosculpterPod), nameof(CompBiosculpterPod.autoAgeReversal));

    static MethodBase TargetMethod() => AccessTools.EnumeratorMoveNext(
        AccessTools.Method(typeof(CompBiosculpterPod), nameof(CompBiosculpterPod.CompGetGizmosExtra)));

    static void WriteFromGizmo(CompBiosculpterPod pod, bool value)
    {
        if (Multiplayer.Client == null)
            pod.autoAgeReversal = value;
    }

    static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
    {
        int replaced = 0;

        foreach (var instruction in instructions)
        {
            if (instruction.opcode == OpCodes.Stfld && Equals(instruction.operand, autoAge))
            {
                instruction.opcode = OpCodes.Call;
                instruction.operand = AccessTools.Method(
                    typeof(ColonyPodGizmoAge), nameof(WriteFromGizmo));
                replaced++;
            }

            yield return instruction;
        }

        if (replaced != 1)
            throw new InvalidOperationException("Unexpected biosculpter gizmo age assignment.");
    }
}

[HarmonyPatch(typeof(CompBiosculpterPod), nameof(CompBiosculpterPod.CompTick))]
static class ColonyPodAgeTick
{
    static void Postfix(CompBiosculpterPod __instance)
    {
        if (Multiplayer.Client == null || !__instance.autoAgeReversal) return;

        var pawn = __instance.biotunedTo;

        if (pawn == null || !CompBiosculpterPod.CanAgeReverse(pawn) ||
            !IdeologyEquipment.CanUse(__instance.parent, pawn))
            __instance.autoAgeReversal = false;
    }
}

[HarmonyPatch(typeof(CompNeuralSupercharger), nameof(CompNeuralSupercharger.CanAutoUse))]
static class ColonySuperchargerAuto
{
    static bool Prefix(CompNeuralSupercharger __instance, Pawn pawn, ref bool __result)
    {
        if (IdeologyEquipment.CanUse(__instance.parent, pawn)) return true;

        __result = false;
        return false;
    }
}

[HarmonyPatch(typeof(CompNeuralSupercharger), nameof(CompNeuralSupercharger.CompFloatMenuOptions))]
static class ColonySuperchargerMenu
{
    static bool Prefix(CompNeuralSupercharger __instance, Pawn selPawn,
        ref IEnumerable<FloatMenuOption> __result)
    {
        if (IdeologyEquipment.CanUse(__instance.parent, selPawn)) return true;

        __result = Array.Empty<FloatMenuOption>();
        return false;
    }
}

[HarmonyPatch(typeof(Pawn_GuestTracker), nameof(Pawn_GuestTracker.GuestTrackerTickInterval))]
static class ColonyConversionTarget
{
    static void Prefix(Pawn_GuestTracker __instance)
    {
        if (!PlayerRelations.Active || !ModsConfig.IdeologyActive ||
            !__instance.IsPrisoner ||
            !__instance.IsInteractionEnabled(PrisonerInteractionModeDefOf.Convert))
            return;

        var primary = IdeologyEquipment.ConversionTarget(__instance.pawn);

        if (primary != null && __instance.ideoForConversion != primary)
            __instance.ideoForConversion = primary;
    }
}

[HarmonyPatch(typeof(WorkGiver_Warden_Convert), nameof(WorkGiver_Warden_Convert.JobOnThing))]
static class ColonyConversionWarden
{
    static bool Prefix(Pawn pawn, Thing t, ref Verse.AI.Job __result)
    {
        if (!PlayerRelations.Active || t is not Pawn prisoner) return true;

        var host = IdeologyEquipment.Host(prisoner);
        if (!PlayerRelations.Player(host)) return true;

        if (pawn.Faction == host && IdeologyEquipment.CanConvert(pawn, prisoner))
            return true;

        __result = null;
        return false;
    }
}

[HarmonyPatch(typeof(InteractionWorker_ConvertIdeoAttempt),
    nameof(InteractionWorker_ConvertIdeoAttempt.RandomSelectionWeight))]
static class ColonyConversionSelection
{
    static bool Prefix(Pawn initiator, Pawn recipient, ref float __result)
    {
        if (IdeologyEquipment.CanConvert(initiator, recipient)) return true;

        __result = 0f;
        return false;
    }
}

[HarmonyPatch(typeof(CompAbilityEffect_Convert), nameof(CompAbilityEffect_Convert.Valid))]
static class ColonyConversionAbilityValid
{
    static bool Prefix(CompAbilityEffect_Convert __instance, LocalTargetInfo target,
        ref bool __result)
    {
        if (IdeologyEquipment.CanConvert(__instance.parent.pawn, target.Pawn))
            return true;

        __result = false;
        return false;
    }
}

[HarmonyPatch(typeof(CompAbilityEffect_Convert), nameof(CompAbilityEffect_Convert.Apply))]
static class ColonyConversionAbility
{
    static bool Prefix(CompAbilityEffect_Convert __instance, LocalTargetInfo target) =>
        IdeologyEquipment.CanConvert(__instance.parent.pawn, target.Pawn);
}

[HarmonyPatch(typeof(InteractionWorker_ConvertIdeoAttempt),
    nameof(InteractionWorker_ConvertIdeoAttempt.Interacted))]
static class ColonyConversionInteraction
{
    static bool Prefix(Pawn initiator, Pawn recipient, ref string letterText,
        ref string letterLabel, ref LetterDef letterDef, ref LookTargets lookTargets)
    {
        if (IdeologyEquipment.CanConvert(initiator, recipient)) return true;

        letterText = null;
        letterLabel = null;
        letterDef = null;
        lookTargets = null;
        return false;
    }
}

[HarmonyPatch(typeof(ThoughtWorker_Precept_IdeoDiversity_Uniform),
    nameof(ThoughtWorker_Precept_IdeoDiversity_Uniform.ShouldHaveThought))]
static class ColonyUniformDiversity
{
    static bool Excluded(Pawn pawn) =>
        pawn.IsSlave || PlayerRelations.Active && pawn.IsPrisoner;

    static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
    {
        var getter = AccessTools.PropertyGetter(typeof(Pawn), nameof(Pawn.IsSlave));
        var replacement = AccessTools.Method(typeof(ColonyUniformDiversity), nameof(Excluded));

        foreach (var instruction in instructions)
        {
            if (instruction.Calls(getter))
            {
                instruction.opcode = OpCodes.Call;
                instruction.operand = replacement;
            }

            yield return instruction;
        }
    }
}

[HarmonyPatch]
static class ColonyMissingBuildingThought
{
    static IEnumerable<MethodBase> TargetMethods()
    {
        yield return AccessTools.Method(typeof(Thought_IdeoMissingBuilding), nameof(Thought_IdeoMissingBuilding.CurrentStateInternal));
        yield return AccessTools.Method(typeof(Thought_IdeoDisrespectedBuilding), nameof(Thought_IdeoDisrespectedBuilding.CurrentStateInternal));
    }

    static bool Prefix(Thought_Situational __instance,
        ref Map __state, ref ThoughtState __result)
    {
        if (!PlayerRelations.Active) return true;

        var pawn = __instance.pawn;
        var map = pawn.MapHeld;

        if (map == null || pawn.IsSlave || pawn.IsPrisoner ||
            !PlayerRelations.Player(pawn.Faction))
        {
            __result = ThoughtState.Inactive;
            return false;
        }

        map.PushFaction(pawn.Faction, force: true);
        __state = map;
        return true;
    }

    static void Finalizer(Map __state)
    {
        if (__state != null)
            __state.PopFaction();
    }
}

[HarmonyPatch(typeof(IdeoBuildingPresenceDemand), nameof(IdeoBuildingPresenceDemand.AllBuildings))]
static class ColonyDemandBuildings
{
    static void Postfix(ref IEnumerable<Thing> __result)
    {
        if (!PlayerRelations.Active) return;

        var owner = Faction.OfPlayer;
        __result = __result.Where(building => building.Faction == owner);
    }
}

[HarmonyPatch(typeof(IdeoBuildingPresenceDemand),
    nameof(IdeoBuildingPresenceDemand.RequirementsSatisfied))]
static class ColonyDemandRequirements
{
    static bool Prefix(IdeoBuildingPresenceDemand __instance, Map map, ref bool __result)
    {
        if (!PlayerRelations.Active || __instance.roomRequirements.NullOrEmpty())
            return true;

        __result = false;

        foreach (var building in __instance.AllBuildings(map))
        {
            if (building.GetRoom() == null ||
                __instance.NumRequirementsMet(building) != __instance.roomRequirements.Count)
                continue;

            __result = true;
            break;
        }

        return false;
    }
}

[HarmonyPatch(typeof(IdeoBuildingPresenceDemand), nameof(IdeoBuildingPresenceDemand.BestBuilding))]
static class ColonyDemandBestBuilding
{
    static bool Prefix(IdeoBuildingPresenceDemand __instance, Map map,
        bool ignoreFullyMetRequirements, ref Thing __result)
    {
        if (!PlayerRelations.Active) return true;

        __result = null;
        int best = -1;

        foreach (var building in __instance.AllBuildings(map))
        {
            int score = __instance.NumRequirementsMet(building);

            if (ignoreFullyMetRequirements &&
                __instance.roomRequirements != null &&
                score == __instance.roomRequirements.Count)
                continue;

            if (__instance.GetEffectiveRoom(building) != null)
                score++;

            if (score <= best) continue;

            best = score;
            __result = building;
        }

        return false;
    }
}

[HarmonyPatch(typeof(CompTreeConnection), nameof(CompTreeConnection.CompGetGizmosExtra))]
static class ConnectedTreeControls
{
    static bool Prefix(CompTreeConnection __instance, ref IEnumerable<Gizmo> __result)
    {
        if (!PlayerRelations.Pair(__instance.ConnectedPawn?.Faction, Faction.OfPlayer)) return true;
        __result = [];
        return false;
    }
}

[HarmonyPatch(typeof(Alert_GauranlenTreeWithoutProductionMode), nameof(Alert_GauranlenTreeWithoutProductionMode.GetTargets))]
static class ConnectedTreeAlert
{
    static void Postfix(Alert_GauranlenTreeWithoutProductionMode __instance)
    {
        if (PlayerRelations.Active)
            __instance.targets.RemoveAll(t => PlayerRelations.Pair(CommandTarget.Owner(t.Thing), Faction.OfPlayer));
    }
}

[HarmonyPatch]
static class ConnectedTreeLoss
{
    static IEnumerable<MethodBase> TargetMethods()
    {
        yield return AccessTools.Method(typeof(CompTreeConnection), nameof(CompTreeConnection.PostDestroy));
        yield return AccessTools.Method(typeof(CompTreeConnection), nameof(CompTreeConnection.TearConnection));
    }

    static void Prefix(CompTreeConnection __instance, ref bool __state)
    {
        if (ColonyIdeology.Active && PlayerRelations.Player(__instance.ConnectedPawn?.Faction))
            __state = ColonyIdeology.Push(__instance.ConnectedPawn.Faction);
    }

    static void Finalizer(bool __state) => ColonyIdeology.Pop(__state);
}

// Vanilla stores a single countdown on IdeoManager, but each colony ticks its own storyteller.
[HarmonyPatch(typeof(Storyteller), nameof(Storyteller.ExposeData))]
static class ColonyTreePods
{
    sealed class Counter
    {
        internal int ticks = GenDate.TicksPerYear;
    }

    static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Storyteller, Counter> timers = new();

    static void Postfix(Storyteller __instance)
    {
        if (Scribe.mode == LoadSaveMode.LoadingVars || timers.TryGetValue(__instance, out _))
            Scribe_Values.Look(ref timers.GetOrCreateValue(__instance).ticks, "mpTicksToGauranlenPod", GenDate.TicksPerYear);
    }

    internal static void Tick(Storyteller storyteller)
    {
        if (!PlayerRelations.Active || !ModsConfig.IdeologyActive)
        {
            storyteller.StorytellerTick();
            return;
        }

        var manager = Find.IdeoManager;
        var original = manager.ticksToNextGauranlenSpawn;
        if (!timers.TryGetValue(storyteller, out var timer))
        {
            timer = new Counter { ticks = original };
            timers.Add(storyteller, timer);
        }
        manager.ticksToNextGauranlenSpawn = timer.ticks;
        try { storyteller.StorytellerTick(); }
        finally
        {
            timer.ticks = manager.ticksToNextGauranlenSpawn;
            manager.ticksToNextGauranlenSpawn = original;
        }
    }
}

[HarmonyPatch(typeof(CompAffectedByFacilities), nameof(CompAffectedByFacilities.CanLinkTo))]
static class ColonySleepAccelerator
{
    static bool Prefix(CompAffectedByFacilities __instance, Thing facility) =>
        !PlayerRelations.Active || facility.def.defName != "SleepAccelerator" ||
        __instance.parent.Faction == facility.Faction;
}

[HarmonyPatch(typeof(Thing), nameof(Thing.SetFaction))]
static class RefreshSleepAccelerator
{
    static void Postfix(Thing __instance)
    {
        if (!PlayerRelations.Active || __instance is not Building { Spawned: true } building) return;
        if (building is Building_Bed)
            building.TryGetComp<CompAffectedByFacilities>()?.Notify_ThingChanged();
        else if (building.def.defName == "SleepAccelerator")
            building.TryGetComp<CompFacility>()?.Notify_ThingChanged();
    }
}

[HarmonyPatch(typeof(RitualOutcomeEffectWorker_Conversion), nameof(RitualOutcomeEffectWorker_Conversion.Apply))]
static class ColonyConversionOutcome
{
    static bool Prefix(LordJob_Ritual jobRitual) =>
        !PlayerRelations.Active ||
        IdeologyEquipment.CanConvert(jobRitual.PawnWithRole("moralist"), jobRitual.PawnWithRole("convertee"));
}
