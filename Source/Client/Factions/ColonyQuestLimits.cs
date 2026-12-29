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
    internal static bool Scoped => PlayerRelations.Active && PlayerRelations.Player(Faction.OfPlayerSilentFail);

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
        yield return AccessTools.Method(typeof(RitualAttachableOutcomeEffectWorker_DiscoverAncientComplex),
            nameof(RitualAttachableOutcomeEffectWorker_DiscoverAncientComplex.CanApplyNow));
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

    static int Age(int now) => now - ColonyOwnership.Instance.JoinedTick(Faction.OfPlayer.loadID);

    [HarmonyPatch(typeof(QuestNode_GetFaction), nameof(QuestNode_GetFaction.PeaceTalksExist))]
    static class ColonyPeaceTalks
    {
        static bool Prefix(Faction faction, ref bool __result)
        {
            if (!Scoped) return true;
            var quests = Find.QuestManager.QuestsListForReading;
            __result = Find.WorldObjects.PeaceTalks.Exists(site => site.Faction == faction &&
                site.questTags?.Exists(tag => FactionQuestSignals.Owner(tag, quests) is { } owner && owner != Faction.OfPlayer) != true &&
                !Find.QuestManager.ActiveQuestsListForReading.Exists(q =>
                    q.PartsListForReading.Exists(part => part is QuestPart_SpawnWorldObject spawn && spawn.worldObject == site) && !Mine(q)));
            return false;
        }
    }

    [HarmonyPatch(typeof(StorytellerComp_ImportantQuest), nameof(StorytellerComp.MakeIntervalIncidents))]
    static class MechanoidSignal
    {
        static bool Prefix(StorytellerComp_ImportantQuest __instance, IIncidentTarget target, ref IEnumerable<FiringIncident> __result)
        {
            var props = __instance.Props;
            if (!Scoped || props.questDef != QuestScriptDefOf.MechanoidSignal) return true;
            var incident = props.questIncident;
            __result = Age(Multiplayer.AsyncWorldTime.worldTicks) / 1000 > props.fireAfterDaysPassed * 60 &&
                !__instance.BeenGivenQuest && incident.TargetAllowed(target) &&
                !(SharedFinds.Active && (Find.QuestManager.QuestsListForReading.Exists(q => q.root == props.questDef) || SharedFinds.EngineTaken()))
                ? [new FiringIncident(incident, __instance, __instance.GenerateParms(incident.category, target))]
                : [];
            return false;
        }
    }

    [HarmonyPatch(typeof(StorytellerComp_RefiringUniqueQuest), nameof(StorytellerComp.MakeIntervalIncidents))]
    static class FirstRoyalAscent
    {
        static bool Prefix(StorytellerComp_RefiringUniqueQuest __instance, IIncidentTarget target, ref IEnumerable<FiringIncident> __result)
        {
            var props = __instance.Props;
            var incident = props.incident;
            if (!Scoped || incident?.questScriptDef?.defName != QuestAcceptance.RoyalAscent ||
                Find.QuestManager.QuestsListForReading.Exists(q => q.root == incident.questScriptDef && Mine(q))) return true;

            __result = [];
            int age = Age(Find.TickManager.TicksGame);
            bool due = __instance.generateSkipped
                ? age >= props.minDaysPassed * GenDate.TicksPerDay
                : age / 1000 == (int)(props.minDaysPassed * 60) + 1;
            if (!due || !incident.TargetAllowed(target) ||
                props.minColonyWealth > 0 && WealthUtility.PlayerWealth < props.minColonyWealth)
                return false;
            var parms = __instance.GenerateParms(incident.category, target);
            if (incident.Worker.CanFireNow(parms))
                __result = [new FiringIncident(incident, __instance, parms)];
            return false;
        }
    }

    // Vanilla fires these on one exact day of the game, which anyone joining later has already missed.
    [HarmonyPatch(typeof(StorytellerComp_SingleOnceFixed), nameof(StorytellerComp_SingleOnceFixed.MakeIntervalIncidents))]
    static class FixedDayQuests
    {
        static bool Prefix(StorytellerComp_SingleOnceFixed __instance, IIncidentTarget target, ref IEnumerable<FiringIncident> __result)
        {
            if (__instance.Props.incident?.questScriptDef is not { } quest || !Scoped) return true;
            __result = Due(__instance, quest) && __instance.Props.incident.TargetAllowed(target)
                ? [new FiringIncident(__instance.Props.incident, __instance, __instance.GenerateParms(__instance.Props.incident.category, target))]
                : [];
            return false;
        }

        static bool Blocks(Quest existing, QuestScriptDef quest, int now, List<StorytellerComp> comps)
        {
            if (existing.root == quest) return true;
            if (existing.root == null || now - existing.appearanceTick >= 3 * GenDate.TicksPerDay) return false;
            foreach (var other in comps)
                if (other.props is StorytellerCompProperties_SingleOnceFixed fixedDay && fixedDay.incident?.questScriptDef == existing.root)
                    return true;
            return false;
        }

        static bool Due(StorytellerComp_SingleOnceFixed comp, QuestScriptDef quest)
        {
            var props = comp.Props;
            int now = Find.TickManager.TicksGame;
            if (Age(now) / 1000 < props.fireAfterDaysPassed * 60 || SharedIntroQuests.Taken(quest)) return false;
            foreach (var existing in Find.QuestManager.QuestsListForReading)
                if (Blocks(existing, quest, now, Find.Storyteller.storytellerComps) && Mine(existing)) return false;

            var colonists = PawnsFinder.AllMapsCaravansAndTravellingTransporters_Alive_FreeColonists;
            if (colonists.Count < props.minColonistCount) return false;
            if (props.skipIfColonistHasMinTitle is { } title && colonists.Exists(p =>
                    p.royalty?.MainTitle() is { } held && held.seniority >= title.seniority)) return false;
            return !props.skipIfOnExtremeBiome || Find.AnyPlayerHomeMap is { Biome.isExtremeBiome: false };
        }
    }
}
