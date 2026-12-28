using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using RimWorld.QuestGen;
using Verse;

namespace Multiplayer.Client.Factions;

// Quests the game offers once, or only while no other copy exists, count separately for each colony.
[HarmonyPatch]
internal static class ColonyQuestLimits
{
    static bool Scoped => PlayerRelations.Active && PlayerRelations.Player(Faction.OfPlayerSilentFail);

    static bool Mine(Quest quest) => !quest.TryGetPlayerFaction(out var owner) || owner == Faction.OfPlayer;

    static List<Quest> Own(List<Quest> quests) => Scoped ? quests.FindAll(Mine) : quests;

    static IEnumerable<MethodBase> TargetMethods()
    {
        yield return AccessTools.PropertyGetter(typeof(StorytellerComp_ImportantQuest), nameof(StorytellerComp_ImportantQuest.BeenGivenQuest));
        yield return AccessTools.EnumeratorMoveNext(AccessTools.Method(typeof(StorytellerComp_RefiringUniqueQuest), nameof(StorytellerComp.MakeIntervalIncidents)));
        yield return AccessTools.EnumeratorMoveNext(AccessTools.Method(typeof(StorytellerComp_MechanitorComplexQuest), nameof(StorytellerComp.MakeIntervalIncidents)));
        yield return AccessTools.Method(typeof(QuestNode_QuestUnique), nameof(QuestNode.TestRunInt));
        yield return AccessTools.Method(typeof(QuestNode_GetFaction), nameof(QuestNode_GetFaction.IsGoodFaction));
        yield return AccessTools.Method(typeof(QuestNode_Root_Gravship_Wreckage), nameof(QuestNode.TestRunInt));
        yield return AccessTools.Method(typeof(NaturalRandomQuestChooser), nameof(NaturalRandomQuestChooser.GetNaturalRandomSelectionWeight));
    }

    static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions, MethodBase original)
    {
        var all = AccessTools.PropertyGetter(typeof(QuestManager), nameof(QuestManager.QuestsListForReading));
        var shown = AccessTools.Field(typeof(QuestManager), nameof(QuestManager.questsInDisplayOrder));
        bool found = false;
        foreach (var instruction in instructions)
        {
            yield return instruction;
            if (!instruction.Calls(all) && !instruction.LoadsField(shown)) continue;
            found = true;
            yield return new CodeInstruction(OpCodes.Call, AccessTools.Method(typeof(ColonyQuestLimits), nameof(Own)));
        }
        if (!found) throw new InvalidOperationException($"No quest list in {original.DeclaringType}.{original.Name}");
    }

    static int JoinedTick(Faction faction)
    {
        foreach (var start in Find.World.GetComponent<SharedMapFactionStarts>().starts)
            if (start.factionId == faction.loadID) return start.joinedTick;
        return 0;
    }

    // Vanilla fires these on one exact day of the game, which anyone joining later has already missed.
    [HarmonyPatch(typeof(StorytellerComp_SingleOnceFixed), nameof(StorytellerComp_SingleOnceFixed.MakeIntervalIncidents))]
    static class FixedDayQuests
    {
        static bool Prefix(StorytellerComp_SingleOnceFixed __instance, IIncidentTarget target, ref IEnumerable<FiringIncident> __result)
        {
            if (__instance.Props.incident?.questScriptDef is not { } quest || !Scoped) return true;
            __result = Due(__instance, target, quest) && __instance.Props.incident.TargetAllowed(target)
                ? [new FiringIncident(__instance.Props.incident, __instance, __instance.GenerateParms(__instance.Props.incident.category, target))]
                : [];
            return false;
        }

        static bool Due(StorytellerComp_SingleOnceFixed comp, IIncidentTarget target, QuestScriptDef quest)
        {
            var props = comp.Props;
            int age = (Find.TickManager.TicksGame - JoinedTick(Faction.OfPlayer)) / 1000;
            if (age < props.fireAfterDaysPassed * 60 ||
                Find.QuestManager.QuestsListForReading.Exists(q => q.root == quest && Mine(q))) return false;

            var colonists = PawnsFinder.AllMapsCaravansAndTravellingTransporters_Alive_FreeColonists;
            if (colonists.Count < props.minColonistCount) return false;
            if (props.skipIfColonistHasMinTitle is { } title && colonists.Exists(p =>
                    p.royalty?.MainTitle() is { } held && held.seniority >= title.seniority)) return false;
            return !props.skipIfOnExtremeBiome || Find.AnyPlayerHomeMap is { Biome.isExtremeBiome: false };
        }
    }
}
