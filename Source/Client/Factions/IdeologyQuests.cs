using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using Verse;

namespace Multiplayer.Client.Factions;

internal static class ColonyIdeologyQuests
{
    internal static Faction Owner(Ideo ideo)
    {
        if (!PlayerRelations.Active || ideo == null) return null;

        var owner = ColonyIdeology.Owner(ideo);
        return owner != null && PlayerRelations.Participating(owner) ? owner : null;
    }

    internal static bool Visible(Ideo ideo)
    {
        var owner = Owner(ideo);
        return owner == null || owner == Faction.OfPlayer;
    }

    internal static bool OwnComplex(Site site)
    {
        if (!ColonyQuestLimits.Scoped) return true;

        foreach (var quest in Find.QuestManager.ActiveQuestsListForReading)
        {
            foreach (var part in quest.PartsListForReading)
            {
                if (part is not QuestPart_SpawnWorldObject spawn || spawn.worldObject != site)
                    continue;

                return !quest.TryGetPlayerFaction(out var owner) || owner == Faction.OfPlayer;
            }
        }

        // An unowned world site keeps its vanilla blocking behavior.
        return true;
    }
}

[HarmonyPatch(typeof(RitualAttachableOutcomeEffectWorker_DiscoverAncientComplex),
    nameof(RitualAttachableOutcomeEffectWorker_DiscoverAncientComplex.CanApplyNow))]
internal static class ColonyRitualComplexAvailability
{
    static Site OwnSite(Site site) =>
        site == null || ColonyIdeologyQuests.OwnComplex(site) ? site : null;

    static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
    {
        var ownSite = AccessTools.Method(typeof(ColonyRitualComplexAvailability), nameof(OwnSite));
        bool found = false;

        foreach (var instruction in instructions)
        {
            yield return instruction;

            if (instruction.opcode != OpCodes.Isinst || !Equals(instruction.operand, typeof(Site)))
                continue;

            found = true;
            yield return new CodeInstruction(OpCodes.Call, ownSite);
        }

        if (!found)
            throw new InvalidOperationException("No ancient complex site check in CanApplyNow");
    }
}

[HarmonyPatch]
internal static class ColonyIdeologyAlertPrecepts
{
    static IEnumerable<MethodBase> TargetMethods()
    {
        yield return AccessTools.Method(typeof(Alert_DateRitualComing),
            nameof(Alert_DateRitualComing.UpcomingRituals));
        yield return AccessTools.Method(typeof(Alert_RolesEmpty),
            nameof(Alert_RolesEmpty.GetTargets));
    }

    static List<Precept> VisiblePrecepts(Ideo ideo) =>
        ColonyIdeologyQuests.Visible(ideo) ? ideo.PreceptsListForReading : [];

    static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions, MethodBase original)
    {
        var getter = AccessTools.PropertyGetter(typeof(Ideo), nameof(Ideo.PreceptsListForReading));
        var visible = AccessTools.Method(typeof(ColonyIdeologyAlertPrecepts), nameof(VisiblePrecepts));
        bool found = false;

        foreach (var instruction in instructions)
        {
            if (instruction.Calls(getter))
            {
                found = true;
                instruction.opcode = OpCodes.Call;
                instruction.operand = visible;
            }

            yield return instruction;
        }

        if (!found)
            throw new InvalidOperationException($"No ideology precept list in {original.DeclaringType}.{original.Name}");
    }
}

[HarmonyPatch(typeof(Alert_RolesEmpty), nameof(Alert_RolesEmpty.GetTargets))]
internal static class ColonyEmptyRoleTargets
{
    static void Postfix(Alert_RolesEmpty __instance)
    {
        if (!ColonyQuestLimits.Scoped) return;

        var targets = __instance.targets;
        var labels = __instance.targetLabels;

        for (int i = targets.Count - 1; i >= 0; i--)
        {
            if (targets[i].Pawn?.Faction == Faction.OfPlayer) continue;

            targets.RemoveAt(i);
            labels.RemoveAt(i);
        }
    }
}

[HarmonyPatch]
internal static class ColonyIdeologyBuildingAlerts
{
    static IEnumerable<MethodBase> TargetMethods()
    {
        yield return AccessTools.Method(typeof(Alert_IdeoBuildingMissing),
            nameof(Alert_IdeoBuildingMissing.GetReport));
        yield return AccessTools.Method(typeof(Alert_IdeoBuildingDisrespected),
            nameof(Alert_IdeoBuildingDisrespected.GetReport));
    }

    static bool Prefix(Alert_Precept __instance, ref AlertReport __result)
    {
        if (!PlayerRelations.Active || !ModsConfig.IdeologyActive) return true;
        if (ColonyIdeologyQuests.Visible(__instance.sourcePrecept?.ideo)) return true;

        __result = false;
        return false;
    }
}

[HarmonyPatch]
static class ColonyPreceptContext
{
    static IEnumerable<MethodBase> TargetMethods()
    {
        yield return AccessTools.Method(typeof(Precept_Ritual), nameof(Precept_Ritual.AddObligation));
        yield return AccessTools.Method(typeof(Precept_Relic), nameof(Precept_Relic.Notify_ThingLost));
        yield return AccessTools.Method(typeof(Precept_Relic), nameof(Precept_Relic.Notify_RemovedByReforming));
        yield return AccessTools.Method(typeof(Precept_Role), nameof(Precept_Role.Notify_PawnAssigned));
        yield return AccessTools.Method(typeof(Precept_Role), nameof(Precept_Role.Notify_PawnUnassigned));
    }

    static void Prefix(Precept __instance, ref bool __state) =>
        __state = ColonyIdeology.Push(ColonyIdeology.Owner(__instance.ideo));

    static void Finalizer(bool __state) => ColonyIdeology.Pop(__state);
}

// Route transient feedback through local message IDs; duplicate suppression depends on each client's frame.
[HarmonyPatch]
static class ColonyBeliefMessages
{
    static IEnumerable<MethodBase> TargetMethods()
    {
        yield return AccessTools.Method(typeof(Precept_Role), nameof(Precept_Role.Notify_PawnAssigned));
        yield return AccessTools.Method(typeof(Precept_Role), nameof(Precept_Role.Notify_PawnUnassigned));
        yield return AccessTools.Method(typeof(PreceptComp_DevelopmentPoints), nameof(PreceptComp_DevelopmentPoints.Notify_HistoryEvent));
        yield return AccessTools.Method(typeof(IdeoDevelopmentTracker), nameof(IdeoDevelopmentTracker.TryGainDevelopmentPointsForRitualOutcome));
        yield return AccessTools.Method(typeof(IdeoUtility), nameof(IdeoUtility.Notify_QuestCleanedUp));
        yield return AccessTools.DeclaredMethod(typeof(CompAbilityEffect_Convert), nameof(CompAbilityEffect_Convert.Apply));
        yield return AccessTools.Method(typeof(CompTreeConnection), nameof(CompTreeConnection.TearConnection));
    }

    static void Notice(string text, MessageTypeDef type, bool historical) =>
        Targeted(text, null, type, historical);

    static void Targeted(string text, LookTargets targets, MessageTypeDef type, bool historical)
    {
        if (!PlayerRelations.Active || Multiplayer.RealPlayerFaction == Faction.OfPlayer)
            Messages.Message(text, targets, type, historical && !PlayerRelations.Active);
    }

    static void QuestNotice(string text, LookTargets targets, MessageTypeDef type, Quest quest, bool historical)
    {
        if (PlayerRelations.Active) Targeted(text, targets, type, false);
        else Messages.Message(text, targets, type, quest, historical);
    }

    static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
    {
        foreach (var instruction in instructions)
        {
            if (instruction.operand is MethodInfo method && method.DeclaringType == typeof(Messages) &&
                method.Name == nameof(Messages.Message))
                instruction.operand = AccessTools.Method(typeof(ColonyBeliefMessages), method.GetParameters().Length switch
                {
                    3 => nameof(Notice),
                    4 => nameof(Targeted),
                    5 => nameof(QuestNotice),
                    _ => throw new InvalidOperationException(method.ToString())
                });
            yield return instruction;
        }
    }
}
