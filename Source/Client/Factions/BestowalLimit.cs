using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using RimWorld;
using Verse;
using Verse.AI.Group;

namespace Multiplayer.Client.Factions;

[HarmonyPatch(typeof(QuestPart_RequirementsToAcceptNoOngoingBestowingCeremony), nameof(QuestPart_RequirementsToAcceptNoOngoingBestowingCeremony.CanAccept))]
static class BestowalLimit
{
    static bool Prefix(QuestPart __instance, ref AcceptanceReport __result)
    {
        if (!PlayerRelations.Active || !__instance.quest.TryGetPlayerFaction(out var player)) return true;
        bool busy = Find.QuestManager.QuestsListForReading.Any(q =>
            q.State == QuestState.Ongoing && q.root == QuestScriptDefOf.BestowingCeremony &&
            (!q.TryGetPlayerFaction(out var owner) || owner == player));
        __result = busy ? new AcceptanceReport("QuestCanNotStartUntilBestowingCeremonyFinished".Translate()) : true;
        return false;
    }
}

[HarmonyPatch(typeof(LordToil_BestowingCeremony_Wait), nameof(LordToil_BestowingCeremony_Wait.GetPawnGizmos))]
static class BestowalGizmos
{
    static void Postfix(LordToil_BestowingCeremony_Wait __instance, ref IEnumerable<Gizmo> __result)
    {
        if (PlayerRelations.Pair(__instance.target?.Faction, Faction.OfPlayer)) __result = [];
    }
}

[HarmonyPatch(typeof(LordToil_BestowingCeremony_Wait), nameof(LordToil_BestowingCeremony_Wait.ExtraFloatMenuOptions))]
static class BestowalMenu
{
    static void Postfix(LordToil_BestowingCeremony_Wait __instance, ref IEnumerable<FloatMenuOption> __result)
    {
        if (PlayerRelations.Pair(__instance.target?.Faction, Faction.OfPlayer)) __result = [];
    }
}
[HarmonyPatch(typeof(LordJob_BestowingCeremony), nameof(LordJob_BestowingCeremony.GetPawnGizmos))]
static class BestowalCancel
{
    static void Postfix(LordJob_BestowingCeremony __instance, Pawn p, ref IEnumerable<Gizmo> __result)
    {
        if (p == __instance.bestower && PlayerRelations.Pair(__instance.target?.Faction, Faction.OfPlayer))
            __result = [];
    }
}

[HarmonyPatch(typeof(LordJob_BestowingCeremony), nameof(LordJob_BestowingCeremony.CreateGraph))]
static class BestowingHarm
{
    static void Postfix(LordJob_BestowingCeremony __instance, StateGraph __result)
    {
        if (!PlayerRelations.Active || __instance.target?.Faction is not { } recipient) return;
        foreach (var transition in __result.transitions)
            foreach (var trigger in transition.triggers)
                if (trigger is Trigger_PawnHarmed { requireInstigatorWithFaction: true } harm)
                    harm.requireInstigatorWithSpecificFaction = recipient;
    }
}
