using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using Multiplayer.Client.Comp;
using RimWorld;
using UnityEngine;
using Verse.Sound;
using Verse;

namespace Multiplayer.Client.Factions;

internal static class QuestOwnership
{
    internal static bool Enabled => Multiplayer.Client != null && Multiplayer.game?.gameComp?.multifaction == true;

    internal static bool CanAct(Quest quest) => !Enabled ||
        quest != null && (!quest.TryGetPlayerFaction(out var owner) || owner == (TickPatch.currentExecutingCmdFaction ?? Faction.OfPlayer));

    public static void SetDismissed(Quest quest, bool dismissed)
    {
        if (quest == null || quest.Historical || !CanAct(quest)) return;
        quest.dismissed = dismissed;
        foreach (var child in quest.GetSubquests())
            if (CanAct(child)) child.dismissed = dismissed;
    }

    internal struct Scope : IDisposable
    {
        private SharedMapIncidentContext.Scope incident;
        private NativeMapIncidentState.AllMapManagersScope maps;
        private AsyncTimeComp time;
        private Map previous;
        private bool pushed;

        internal static Scope Enter(Quest quest, bool accepting = false)
        {
            if (Multiplayer.Client == null || quest == null || quest.cleanedUp && quest.Historical)
                return default;

            Scope scope = default;
            int depth = FactionContext.stack.Count;
            try
            {
                Faction owner = null;
                if (Enabled && quest.TryGetPlayerFaction(out owner))
                {
                    scope.incident = SharedMapIncidentContext.Suppress();
                    scope.maps = NativeMapIncidentState.EnterAllMapManagers(owner);
                    FactionExtensions.PushFaction(null, owner, force: true);
                    scope.pushed = true;
                }
                if (Multiplayer.GameComp.asyncTime)
                {
                    var clock = accepting ? MultiplayerAsyncQuest.CacheQuest(quest) : MultiplayerAsyncQuest.TryGetCachedQuestMap(quest);
                    if (clock != null && !clock.InContext)
                    {
                        clock.PreContext(owner);
                        scope.time = clock;
                        scope.previous = AsyncTimeComp.tickingMap;
                        AsyncTimeComp.tickingMap = clock.map;
                    }
                }
                return scope;
            }
            catch
            {
                scope.pushed = FactionContext.stack.Count > depth;
                scope.Dispose();
                throw;
            }
        }

        public void Dispose()
        {
            try
            {
                if (time != null)
                {
                    AsyncTimeComp.tickingMap = previous;
                    time.PostContext();
                }
            }
            finally
            {
                try
                {
                    if (pushed)
                        FactionExtensions.PopFaction();
                }
                finally
                {
                    try { maps?.Dispose(); }
                    finally { incident.Dispose(); }
                }
            }
        }
    }
}

[HarmonyPatch(typeof(MainTabWindow_Quests), nameof(MainTabWindow_Quests.DoDismissButton))]
static class DismissQuest
{
    static bool Prefix(MainTabWindow_Quests __instance, Quest ___selected, Rect innerRect)
    {
        if (Multiplayer.Client == null) return true;
        if (!QuestOwnership.CanAct(___selected)) return false;
        if (___selected.Historical) return true;
        bool dismiss = !___selected.dismissed;
        var rect = new Rect(innerRect.xMax - 36f, innerRect.y, 32f, 32f);
        if (Widgets.ButtonImage(rect, dismiss ? MainTabWindow_Quests.DismissIcon : MainTabWindow_Quests.ResumeQuestIcon))
        {
            QuestOwnership.SetDismissed(___selected, dismiss);
            (dismiss ? SoundDefOf.Tick_Low : SoundDefOf.Tick_High).PlayOneShotOnCamera();
            __instance.Select(null);
        }
        TooltipHandler.TipRegion(rect, (dismiss ? "DismissQuest" : "UnDismissQuest").Translate());
        return false;
    }
}

[HarmonyPatch(typeof(Quest), nameof(Quest.MakeRaw))]
internal static class RecordQuestOwner
{
    static void Postfix(Quest __result)
    {
        if (QuestOwnership.Enabled && Faction.OfPlayerSilentFail is { IsPlayer: true } owner &&
            owner != Multiplayer.WorldComp.spectatorFaction)
            __result.RecordOwner(owner);
    }
}

[HarmonyPatch(typeof(Quest), nameof(Quest.ExposeData))]
internal static class SaveQuestOwner
{
    static void Postfix(Quest __instance) => __instance.ExposeOwner();
}

[HarmonyPatch(typeof(QuestUtility), nameof(QuestUtility.CanAcceptQuest))]
internal static class QuestAcceptance
{
    internal const string RoyalAscent = "EndGame_RoyalAscent";

    static bool Prefix(Quest quest, ref AcceptanceReport __result)
    {
        if (!QuestOwnership.CanAct(quest))
            __result = "MessageCannotAcceptQuest".Translate();
        else if (StellarchBusy(quest))
            __result = "MpVersusStellarchBusy".Translate();
        else return true;
        return false;
    }

    internal static bool StellarchBusy(Quest quest)
    {
        if (!QuestOwnership.Enabled || quest.root?.defName != RoyalAscent) return false;

        // This list follows vanilla's ReplaceLostLeaderReferences signal.
        var pawn = quest.GetFirstPartOfType<QuestPart_RequirementsToAcceptBedroom>()?.targetPawns.Find(PawnUtility.IsFactionLeader);
        if (pawn == null || pawn.Dead || pawn.Destroyed || pawn.Spawned || pawn.holdingOwner != null ||
            !Find.WorldPawns.Contains(pawn) || pawn.IsPrisoner || pawn.teleporting ||
            PawnUtility.IsKidnappedPawn(pawn) || pawn.IsBorrowedByAnyFaction()) return true;

        foreach (var other in Find.QuestManager.ActiveQuestsListForReading)
            if (other != quest && other.State == QuestState.Ongoing &&
                (other.QuestReserves(pawn) || other.root == quest.root &&
                    other.GetFirstPartOfType<QuestPart_RequirementsToAcceptBedroom>()?.targetPawns.Contains(pawn) == true))
                return true;
        return false;
    }
}

[HarmonyPatch(typeof(QuestPart_Choice), nameof(QuestPart_Choice.Choose))]
internal static class QuestRewardChoice
{
    static bool Prefix(QuestPart_Choice __instance, ref QuestOwnership.Scope __state)
    {
        if (!QuestOwnership.Enabled)
            return true;
        if (!QuestOwnership.CanAct(__instance.quest))
            return false;
        __state = QuestOwnership.Scope.Enter(__instance.quest);
        return true;
    }

    static void Finalizer(QuestOwnership.Scope __state) => __state.Dispose();
}

[HarmonyPatch(typeof(Quest), nameof(Quest.Notify_SignalReceived))]
internal static class QuestSignals
{
    static bool Prefix(Quest __instance, Signal signal, ref QuestOwnership.Scope __state)
    {
        if (QuestOwnership.Enabled && signal.global && signal.tag == ResearchManager.ResearchCompletedSignal)
        {
            // Each manager emits its own global completion. Unowned quests hear only the original.
            if (__instance.TryGetPlayerFaction(out var owner)
                ? !Multiplayer.WorldComp.factionData.TryGetValue(owner.loadID, out var data) || data.researchManager != Find.ResearchManager
                : AlliedResearch.Receiving)
                return false;
        }
        if (QuestOwnership.Enabled && (signal.global || signal.tag.StartsWith($"Quest{__instance.id}.", StringComparison.Ordinal)))
            __state = QuestOwnership.Scope.Enter(__instance);
        return true;
    }

    static void Finalizer(QuestOwnership.Scope __state) => __state.Dispose();
}

[HarmonyPatch]
internal static class QuestCallbacks
{
    static IEnumerable<MethodBase> TargetMethods()
    {
        foreach (var method in AccessTools.GetDeclaredMethods(typeof(Quest)))
            if (method.Name.StartsWith("Notify_", StringComparison.Ordinal) && method.Name != nameof(Quest.Notify_SignalReceived) ||
                method.Name is nameof(Quest.QuestTick) or nameof(Quest.End) or nameof(Quest.Initiate) or nameof(Quest.PostAdded)
                    or nameof(Quest.CleanupQuestParts))
                yield return method;
    }

    static void Prefix(Quest __instance, MethodBase __originalMethod, ref QuestOwnership.Scope __state)
    {
        if (QuestOwnership.Enabled || __originalMethod.Name == nameof(Quest.CleanupQuestParts))
            __state = QuestOwnership.Scope.Enter(__instance);
    }

    static void Finalizer(QuestOwnership.Scope __state) => __state.Dispose();
}
