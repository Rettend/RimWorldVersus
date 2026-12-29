using HarmonyLib;
using RimWorld;
using RimWorld.QuestGen;
using RimWorld.Planet;
using Verse;

namespace Multiplayer.Client.Factions;

internal static class SharedIntroQuests
{
    internal static bool Intro(QuestScriptDef def) =>
        def?.defName is "Intro_Wimp" or "Intro_Deserter";

    internal static bool Taken(QuestScriptDef def)
    {
        if (!Intro(def) || !SharedFinds.Active) return false;

        foreach (var quest in Find.QuestManager.QuestsListForReading)
            if (quest.root == def && quest.EverAccepted)
                return true;

        return false;
    }

    internal static bool BlocksOffer(QuestScriptDef def)
    {
        if (!Intro(def) || !SharedFinds.Active) return false;

        foreach (var quest in Find.QuestManager.QuestsListForReading)
        {
            if (quest.root != def) continue;
            if (quest.EverAccepted) return true;
            if (quest.TryGetPlayerFaction(out var owner) && owner == Faction.OfPlayer)
                return true;
        }

        return false;
    }

    internal static void WithdrawOthers(Quest accepted)
    {
        var quests = Find.QuestManager.QuestsListForReading.FindAll(q =>
            q != accepted && q.root == accepted.root && !q.EverAccepted);

        quests.Sort((a, b) => a.id.CompareTo(b.id));

        foreach (var quest in quests)
        {
            using var scope = QuestOwnership.Scope.Enter(quest);
            if (quest.EverAccepted || quest.State != QuestState.NotYetAccepted) continue;

            var stack = Find.LetterStack;
            foreach (var letter in stack.LettersListForReading.FindAll(l => l is ChoiceLetter choice && choice.quest == quest))
                stack.RemoveLetter(letter);

            quest.hiddenInUI = true;
            quest.End(QuestEndOutcome.InvalidPreAcceptance, false, false);
        }
    }
}

[HarmonyPatch(typeof(Quest), nameof(Quest.Accept))]
static class AcceptSharedIntro
{
    static bool Prefix(Quest __instance, ref bool __state)
    {
        if (!SharedIntroQuests.Intro(__instance.root) || !SharedFinds.Active ||
            Multiplayer.InInterface)
            return true;

        if (!QuestOwnership.CanAct(__instance) || SharedIntroQuests.Taken(__instance.root))
            return false;

        __state = !__instance.EverAccepted && __instance.State == QuestState.NotYetAccepted;
        return true;
    }

    static void Postfix(Quest __instance, bool __state)
    {
        if (__state && __instance.EverAccepted)
            SharedIntroQuests.WithdrawOthers(__instance);
    }
}

[HarmonyPatch(typeof(QuestScriptDef), nameof(QuestScriptDef.CanRun),
    [typeof(Slate), typeof(IIncidentTarget)])]
static class SharedIntroEligibility
{
    static bool Prefix(QuestScriptDef __instance, ref bool __result)
    {
        if (!SharedIntroQuests.BlocksOffer(__instance)) return true;

        __result = false;
        return false;
    }
}

[HarmonyPatch(typeof(IncidentWorker_GiveQuest), nameof(IncidentWorker_GiveQuest.TryExecuteWorker))]
static class ExecuteSharedIntro
{
    static bool Prefix(IncidentWorker_GiveQuest __instance, IncidentParms parms, ref bool __result)
    {
        var def = __instance.def.questScriptDef ?? parms.questScriptDef;
        if (!SharedIntroQuests.BlocksOffer(def)) return true;

        __result = false;
        return false;
    }
}
