using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using RimWorld;
using Verse;

namespace Multiplayer.Client.Factions;

static class ColonyIdeology
{
    internal static bool Active =>
        PlayerRelations.Active &&
        Current.ProgramState == ProgramState.Playing &&
        Scribe.mode == LoadSaveMode.Inactive;

    internal static Faction Owner(Ideo ideo)
    {
        if (!Active || ideo == null || ideo.id < 0)
            return null;

        Faction owner = null;

        foreach (var faction in Find.FactionManager.AllFactionsListForReading)
        {
            if (!PlayerRelations.Player(faction) ||
                !ReferenceEquals(faction.ideos?.PrimaryIdeo, ideo))
                continue;

            if (owner != null)
                return null;

            owner = faction;
        }

        return owner;
    }

    internal static bool Push(Faction faction)
    {
        if (faction == null || faction == Faction.OfPlayer)
            return false;

        FactionExtensions.PushFaction(null, faction, force: true);
        return true;
    }

    internal static void Pop(bool pushed)
    {
        if (pushed)
            FactionExtensions.PopFaction();
    }

    internal static Faction EventFaction(HistoryEvent ev)
    {
        if (!Active)
            return null;

        if (ev.args.TryGetArg(HistoryEventArgsNames.Quest, out Quest quest) &&
            quest != null && quest.TryGetPlayerFaction(out var questFaction) &&
            PlayerRelations.Player(questFaction))
            return questFaction;

        if (ev.args.TryGetArg(HistoryEventArgsNames.Ideo, out Ideo ideo) &&
            Owner(ideo) is { } owner)
            return owner;

        if (ev.args.TryGetArg(HistoryEventArgsNames.Doer, out Pawn pawn) &&
            pawn != null && PlayerRelations.Player(pawn.Faction))
            return pawn.Faction;

        return null;
    }

    internal static bool Allowed(Precept precept, Faction actor)
    {
        if (!Active || precept?.ideo == null) return true;
        if (precept.Id < 0 || !precept.ideo.PreceptsListForReading.Contains(precept)) return false;
        return Owner(precept.ideo) is not { } owner || owner == actor;
    }
}

[HarmonyPatch]
static class ColonyBeliefContext
{
    static IEnumerable<MethodBase> TargetMethods()
    {
        yield return AccessTools.Method(typeof(Ideo), nameof(Ideo.IdeoTick));
        yield return AccessTools.Method(typeof(Ideo), nameof(Ideo.Notify_RelicSeenByPlayer));
        yield return AccessTools.Method(typeof(Ideo), nameof(Ideo.RecacheColonistBelieverCount));
        yield return AccessTools.Method(typeof(Ideo), nameof(Ideo.Notify_MemberDied));
        yield return AccessTools.Method(typeof(Ideo), nameof(Ideo.Notify_MemberCorpseDestroyed));
        yield return AccessTools.Method(typeof(Ideo), nameof(Ideo.Notify_MemberChangedFaction));
    }

    static void Prefix(Ideo __instance, ref bool __state) =>
        __state = ColonyIdeology.Push(ColonyIdeology.Owner(__instance));

    static void Finalizer(bool __state) => ColonyIdeology.Pop(__state);
}

[HarmonyPatch(typeof(FactionIdeosTracker), nameof(FactionIdeosTracker.RecalculateIdeosBasedOnPlayerPawns))]
static class ColonyIdeoTracker
{
    static void Prefix(FactionIdeosTracker __instance, ref bool __state)
    {
        if (ColonyIdeology.Active && PlayerRelations.Player(__instance.faction))
            __state = ColonyIdeology.Push(__instance.faction);
    }

    static void Finalizer(bool __state) => ColonyIdeology.Pop(__state);
}

[HarmonyPatch]
static class ColonyIdeologyConfigurationGuard
{
    static IEnumerable<MethodBase> TargetMethods()
    {
        yield return AccessTools.Method(typeof(Ideo),
            nameof(Ideo.RecacheColonistBelieverCount));

        yield return AccessTools.Method(typeof(FactionIdeosTracker),
            nameof(FactionIdeosTracker.RecalculateIdeosBasedOnPlayerPawns));
    }

    static IEnumerable<CodeInstruction> Transpiler(
        IEnumerable<CodeInstruction> instructions)
    {
        var replacement = AccessTools.Method(
            typeof(ColonyIdeologyConfigurationGuard), nameof(Configuring));

        foreach (var instruction in instructions)
        {
            if (instruction.operand is MethodInfo method &&
                method.Name == "IsOpen" &&
                method.IsGenericMethod &&
                method.GetGenericArguments().Length == 1 &&
                method.GetGenericArguments()[0] == typeof(Dialog_ConfigureIdeo) &&
                method.GetParameters().Length == 0 &&
                method.ReturnType == typeof(bool) &&
                !method.IsStatic)
            {
                instruction.opcode = OpCodes.Call;
                instruction.operand = replacement;
            }

            yield return instruction;
        }
    }

    static bool Configuring(object stack)
    {
        if (ColonyIdeology.Active)
            return false;

        return Find.WindowStack.IsOpen<Dialog_ConfigureIdeo>();
    }
}

[HarmonyPatch(typeof(IdeoUtility), nameof(IdeoUtility.Notify_HistoryEvent))]
static class ColonyIdeologyHistoryEvent
{
    static void Prefix(HistoryEvent ev, ref bool __state)
    {
        __state = ColonyIdeology.Push(ColonyIdeology.EventFaction(ev));
    }

    static void Finalizer(bool __state) => ColonyIdeology.Pop(__state);
}

[HarmonyPatch(typeof(IdeoUtility), nameof(IdeoUtility.Notify_QuestCleanedUp))]
static class ColonyIdeologyQuestCleanup
{
    static void Prefix(Quest quest, ref bool __state)
    {
        if (!ColonyIdeology.Active ||
            !quest.TryGetPlayerFaction(out var faction) ||
            !PlayerRelations.Player(faction))
            return;

        __state = ColonyIdeology.Push(faction);
    }

    static void Finalizer(bool __state) => ColonyIdeology.Pop(__state);
}

[HarmonyPatch(typeof(PreceptComp_DevelopmentPoints),
    nameof(PreceptComp_DevelopmentPoints.Notify_HistoryEvent))]
static class ColonyIdeologyDevelopmentEvent
{
    static bool Prefix(Precept precept)
    {
        var owner = ColonyIdeology.Owner(precept.ideo);
        return owner == null || owner == Faction.OfPlayer;
    }
}

[HarmonyPatch]
static class ColonyIdeologyDevelopment
{
    static IEnumerable<MethodBase> TargetMethods()
    {
        yield return AccessTools.Method(typeof(IdeoDevelopmentTracker),
            nameof(IdeoDevelopmentTracker.TryAddDevelopmentPoints));

        yield return AccessTools.Method(typeof(IdeoDevelopmentTracker),
            nameof(IdeoDevelopmentTracker.TryGainDevelopmentPointsForRitualOutcome));

        yield return AccessTools.Method(typeof(IdeoDevelopmentTracker),
            nameof(IdeoDevelopmentTracker.Notify_Reformed));
    }

    static void Prefix(IdeoDevelopmentTracker __instance, ref bool __state)
    {
        __state = ColonyIdeology.Push(ColonyIdeology.Owner(__instance.ideo));
    }

    static void Finalizer(bool __state) => ColonyIdeology.Pop(__state);
}

[HarmonyPatch(typeof(Pawn_IdeoTracker), nameof(Pawn_IdeoTracker.SetIdeo))]
static class ColonyIdeologySetIdeo
{
    static void Prefix(Pawn_IdeoTracker __instance, ref bool __state)
    {
        if (!ColonyIdeology.Active)
            return;

        var faction = __instance.pawn.HostFaction ?? __instance.pawn.Faction;
        if (PlayerRelations.Player(faction))
            __state = ColonyIdeology.Push(faction);
    }

    static void Finalizer(bool __state) => ColonyIdeology.Pop(__state);
}

[HarmonyPatch(typeof(Precept_Role), nameof(Precept_Role.ValidatePawn))]
static class ColonyIdeologyRoleValidation
{
    static bool Prefix(Precept_Role __instance, Pawn p, ref bool __result)
    {
        if (!ColonyIdeology.Active || !PlayerRelations.Player(p.Faction))
            return true;

        var owner = ColonyIdeology.Owner(__instance.ideo);
        if (owner == null || owner == p.Faction)
            return true;

        __result = false;
        return false;
    }
}

[HarmonyPatch(typeof(GatheringsUtility), nameof(GatheringsUtility.AnyLordJobPreventsNewRituals))]
static class ColonyRitualOverlap
{
    static bool Prefix(Map map, ref bool __result)
    {
        if (!PlayerRelations.Active) return true;
        foreach (var lord in map.lordManager.lords)
            if (lord.ownedPawns.Count != 0 && !lord.LordJob.AllowStartNewRituals &&
                !(lord.LordJob is LordJob_Ritual && PlayerRelations.Pair(lord.faction, Faction.OfPlayer)))
                return true;
        __result = false;
        return false;
    }
}

[HarmonyPatch(typeof(Ideo), nameof(Ideo.RecacheColonistBelieverCount))]
static class BelieverPreview
{
    static bool Prefix(Ideo __instance, ref int __result)
    {
        if (!ColonyIdeology.Active || !Multiplayer.InInterface) return true;
        var owner = ColonyIdeology.Owner(__instance);
        __result = 0;
        foreach (var pawn in PawnsFinder.AllMapsCaravansAndTravellingTransporters_Alive)
            if (pawn.Ideo == __instance && (owner == null || pawn.Faction == owner) &&
                Patches.RecacheColonistBelieverCountPatch.IsColonistAnyFaction(pawn) &&
                pawn.HostFaction == null && !pawn.InCryptosleep && !pawn.IsSlave && !pawn.IsQuestLodger())
                __result++;
        return false;
    }
}
