using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using RimWorld;
using Verse;

namespace Multiplayer.Client.Factions;

internal static class AlliedResearch
{
    internal static bool Receiving { get; private set; }

    internal readonly struct Amount(float progress, int prints)
    {
        internal readonly float progress = progress;
        internal readonly int prints = prints;

        internal Amount IncreasesSince(Amount before) =>
            new(progress > before.progress ? progress : 0, prints > before.prints ? prints : 0);

        internal Amount Union(Amount other) => new(Math.Max(progress, other.progress), Math.Max(prints, other.prints));
    }

    static Amount Read(ResearchManager manager, ResearchProjectDef project)
    {
        // GetProgress inserts zero entries, including during local UI reads.
        var values = project.baseCost > 0 ? manager.progress : manager.anomalyKnowledge;
        float progress = 0;
        values?.TryGetValue(project, out progress);
        return new Amount(progress, manager.GetTechprints(project));
    }

    static Faction Source(ResearchManager manager)
    {
        if (Receiving || !PlayerRelations.Active || Multiplayer.InInterface || manager != Find.ResearchManager) return null;
        foreach (var pair in Multiplayer.WorldComp.factionData)
            if (pair.Value.researchManager == manager)
                return Find.FactionManager.GetById(pair.Key);
        return null;
    }

    static void Share(ResearchManager manager, ResearchProjectDef project, Amount change)
    {
        if (change.progress <= 0 && change.prints <= 0 || Source(manager) is not { } actor) return;
        foreach (var pair in Multiplayer.WorldComp.factionData)
        {
            var ally = Find.FactionManager.GetById(pair.Key);
            if (!PlayerRelations.Allied(actor, ally)) continue;
            Apply(ally, pair.Value.researchManager, project, change, true);
        }
    }

    static void Apply(Faction ally, ResearchManager manager, ResearchProjectDef project, Amount incoming, bool notify)
    {
        var old = Read(manager, project);
        if (incoming.prints > old.prints) manager.techprints[project] = incoming.prints;
        if (incoming.progress <= old.progress || old.progress >= project.Cost) return;
        if (incoming.progress < project.Cost)
        {
            var values = project.baseCost > 0 ? manager.progress : manager.anomalyKnowledge;
            values[project] = incoming.progress;
            return;
        }

        // Setting progress first would bypass native prerequisite and completion handling.
        using var incident = SharedMapIncidentContext.Suppress();
        using var maps = NativeMapIncidentState.EnterAllMapManagers(ally);
        int depth = FactionContext.stack.Count;
        Receiving = true;
        try
        {
            FactionExtensions.PushFaction(null, ally, force: true);
            manager.FinishProject(project, doCompletionDialog: false, doCompletionLetter: false);
            if (notify)
                Find.LetterStack.ReceiveLetter("ResearchFinished".Translate(project.LabelCap),
                    project.LabelCap + "\n\n" + project.description, LetterDefOf.PositiveEvent);
        }
        finally
        {
            Receiving = false;
            while (FactionContext.stack.Count > depth) FactionExtensions.PopFaction();
        }
    }

    internal static void Merge(IEnumerable<(Faction, Faction)> pairs)
    {
        // Read every edge before applying any, including simultaneous alliances on arrival.
        var pending = new SortedDictionary<int, Dictionary<ResearchProjectDef, Amount>>();
        var data = Multiplayer.WorldComp.factionData;
        foreach (var (a, b) in pairs)
        {
            if (!PlayerRelations.Allied(a, b) || !data.ContainsKey(a.loadID) || !data.ContainsKey(b.loadID)) continue;
            Collect(a, b);
            Collect(b, a);
        }
        foreach (var pair in pending)
        {
            var ally = Find.FactionManager.GetById(pair.Key);
            foreach (var project in DefDatabase<ResearchProjectDef>.AllDefsListForReading)
                if (pair.Value.TryGetValue(project, out var value))
                    Apply(ally, data[pair.Key].researchManager, project, value, false);
        }

        void Collect(Faction from, Faction to)
        {
            if (!pending.TryGetValue(to.loadID, out var amounts)) pending[to.loadID] = amounts = new();
            var manager = data[from.loadID].researchManager;
            foreach (var project in DefDatabase<ResearchProjectDef>.AllDefsListForReading)
            {
                var value = Read(manager, project);
                if (value.progress <= 0 && value.prints <= 0) continue;
                amounts.TryGetValue(project, out var previous);
                amounts[project] = previous.Union(value);
            }
        }
    }

    [HarmonyPatch(typeof(Game), nameof(Game.FinalizeInit))]
    static class ExistingAlliances
    {
        static void Postfix()
        {
            if (PlayerRelations.Active) PlayerRelations.Current.InitializeResearch();
        }
    }

    [HarmonyPatch(typeof(ResearchManager), nameof(ResearchManager.ResearchPerformed))]
    static class Work
    {
        static void Prefix(ResearchManager __instance, ref (ResearchProjectDef project, Amount before) __state)
        {
            if (!Receiving && PlayerRelations.Active && __instance.GetProject() is { } project)
                __state = (project, Read(__instance, project));
        }

        static void Postfix(ResearchManager __instance, (ResearchProjectDef project, Amount before) __state)
        {
            if (__state.project != null)
                Share(__instance, __state.project, Read(__instance, __state.project).IncreasesSince(__state.before));
        }
    }

    [HarmonyPatch]
    static class Progress
    {
        static IEnumerable<System.Reflection.MethodBase> TargetMethods()
        {
            yield return AccessTools.Method(typeof(ResearchManager), nameof(ResearchManager.AddProgress));
            yield return AccessTools.Method(typeof(ResearchManager), nameof(ResearchManager.ApplyTechprint));
            yield return AccessTools.Method(typeof(ResearchManager), nameof(ResearchManager.AddTechprints));
            yield return AccessTools.Method(typeof(ResearchManager), nameof(ResearchManager.ApplyKnowledge),
                [typeof(ResearchProjectDef), typeof(float), typeof(float).MakeByRefType()]);
        }

        static void Prefix(ResearchManager __instance, ResearchProjectDef __0, ref Amount __state)
        {
            if (!Receiving && PlayerRelations.Active && __0 != null) __state = Read(__instance, __0);
        }

        static void Postfix(ResearchManager __instance, ResearchProjectDef __0, Amount __state)
        {
            if (!Receiving && PlayerRelations.Active && __0 != null)
                Share(__instance, __0, Read(__instance, __0).IncreasesSince(__state));
        }
    }

    [HarmonyPatch(typeof(ResearchManager), nameof(ResearchManager.FinishProject))]
    static class Completion
    {
        static void Postfix(ResearchManager __instance, ResearchProjectDef proj, bool __runOriginal)
        {
            if (__runOriginal && !Receiving && PlayerRelations.Active && !Multiplayer.InInterface)
                Share(__instance, proj, Read(__instance, proj));
        }
    }

    [HarmonyPatch(typeof(ResearchManager), nameof(ResearchManager.DebugSetAllProjectsFinished))]
    static class DebugFinish
    {
        static bool Prefix(ResearchManager __instance)
        {
            if (Source(__instance) is not { } actor || !Multiplayer.WorldComp.factionData.Keys.Any(id =>
                PlayerRelations.Allied(actor, Find.FactionManager.GetById(id)))) return true;
            foreach (var project in DefDatabase<ResearchProjectDef>.AllDefsListForReading)
                if (project.Cost > 0 && (project.baseCost > 0 || ModsConfig.AnomalyActive) && !project.IsFinished)
                    __instance.FinishProject(project, doCompletionLetter: false);
            return false;
        }
    }
}
