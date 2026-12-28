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

    internal static List<Faction> Connected(Faction actor, List<Faction> players)
    {
        var group = new List<Faction> { actor };
        for (int i = 0; i < group.Count; i++)
            foreach (var other in players)
                if (!group.Contains(other) && PlayerRelations.Allied(group[i], other))
                    group.Add(other);
        group.Sort((a, b) => a.loadID.CompareTo(b.loadID));
        return group;
    }

    static List<Faction> Players() => Multiplayer.WorldComp.factionData.Keys
        .Select(id => Find.FactionManager.GetById(id)).Where(PlayerRelations.Player).ToList();

    static void Share(ResearchManager manager, ResearchProjectDef project, Amount change, bool completed = false)
    {
        if (change.progress <= 0 && change.prints <= 0 || Source(manager) is not { } actor) return;
        foreach (var ally in Connected(actor, Players()))
            if (ally != actor)
                Apply(ally, Multiplayer.WorldComp.factionData[ally.loadID].researchManager, project, change, true, completed);
    }

    static void Apply(Faction ally, ResearchManager manager, ResearchProjectDef project, Amount incoming, bool notify, bool completed)
    {
        var old = Read(manager, project);
        if (incoming.prints > old.prints) manager.techprints[project] = incoming.prints;
        if (incoming.progress <= old.progress || old.progress >= project.Cost) return;
        if (!completed || incoming.progress < project.Cost)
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

    static bool Complete(ResearchManager manager, ResearchProjectDef project)
    {
        bool Missing(ResearchProjectDef required) => Read(manager, required).progress < required.Cost;
        return Read(manager, project).progress >= project.Cost &&
            project.prerequisites?.Exists(Missing) != true && project.hiddenPrerequisites?.Exists(Missing) != true;
    }

    internal static void Merge(Faction start = null)
    {
        var remaining = Players();
        var data = Multiplayer.WorldComp.factionData;
        while (remaining.Count > 0)
        {
            var group = Connected(start ?? remaining[0], remaining);
            foreach (var member in group) remaining.Remove(member);
            if (group.Count > 1)
                foreach (var project in DefDatabase<ResearchProjectDef>.AllDefsListForReading)
                {
                    Amount best = default;
                    bool completed = false;
                    foreach (var member in group)
                    {
                        var manager = data[member.loadID].researchManager;
                        var value = Read(manager, project);
                        best = best.Union(value);
                        if (value.progress > 0 && value.progress >= project.Cost)
                            completed |= Complete(manager, project);
                    }
                    if (best.progress <= 0 && best.prints <= 0) continue;
                    foreach (var member in group)
                        Apply(member, data[member.loadID].researchManager, project, best, false, completed);
                }
            if (start != null) return;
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
                Share(__instance, proj, Read(__instance, proj), completed: true);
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
