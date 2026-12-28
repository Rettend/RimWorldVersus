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
            new(Math.Max(0, progress - before.progress), prints > before.prints ? prints : 0);

        internal Amount Union(Amount other) => new(Math.Max(progress, other.progress), Math.Max(prints, other.prints));
    }

    internal readonly struct Records(Dictionary<ResearchProjectDef, float> progress,
        Dictionary<ResearchProjectDef, float> knowledge, Dictionary<ResearchProjectDef, int> prints)
    {
        internal Records(ResearchManager manager) : this(manager.progress, manager.anomalyKnowledge, manager.techprints) { }

        Dictionary<ResearchProjectDef, float> Values(ResearchProjectDef project) =>
            project.baseCost > 0 ? progress : knowledge;

        internal Amount Read(ResearchProjectDef project)
        {
            // Vanilla GetProgress inserts zero entries, including during local UI reads.
            float value = 0;
            Values(project)?.TryGetValue(project, out value);
            prints.TryGetValue(project, out int count);
            return new Amount(value, count);
        }

        internal void Raise(ResearchProjectDef project, Amount old, Amount target)
        {
            if (target.prints > old.prints) prints[project] = target.prints;
            if (target.progress > old.progress) Values(project)[project] = target.progress;
        }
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
        return players.FindAll(other => actor == other || PlayerRelations.Allied(actor, other));
    }

    static List<Faction> Players() => Multiplayer.WorldComp.factionData.Keys
        .Select(id => Find.FactionManager.GetById(id)).Where(PlayerRelations.Player).ToList();

    static void Share(ResearchManager manager, ResearchProjectDef project, Amount change, bool completed = false)
    {
        if (change.progress <= 0 && change.prints <= 0 || Source(manager) is not { } actor) return;
        foreach (var ally in Connected(actor, Players()))
            if (ally != actor)
                Apply(ally, Multiplayer.WorldComp.factionData[ally.loadID].researchManager, project, change, completed);
    }

    static bool Credit(Records member, ResearchProjectDef project, Amount change, bool completed)
    {
        var old = member.Read(project);
        float cost = project.Cost;
        if (old.progress >= cost || !completed && change.progress <= 0)
        {
            member.Raise(project, old, new Amount(0, change.prints));
            return false;
        }

        float next = completed ? cost : old.progress + change.progress;
        if (next >= cost)
        {
            bool Missing(ResearchProjectDef required) => member.Read(required).progress < required.Cost;
            if (project.prerequisites?.Exists(Missing) != true && project.hiddenPrerequisites?.Exists(Missing) != true)
                return true;
            next = BitConverter.Int32BitsToSingle(BitConverter.SingleToInt32Bits(cost) - 1);
        }
        member.Raise(project, old, new Amount(next, change.prints));
        return false;
    }

    static void Apply(Faction ally, ResearchManager manager, ResearchProjectDef project, Amount change, bool completed)
    {
        if (!Credit(new Records(manager), project, change, completed)) return;
        using var incident = SharedMapIncidentContext.Suppress();
        using var maps = NativeMapIncidentState.EnterAllMapManagers(ally);
        int depth = FactionContext.stack.Count;
        Receiving = true;
        try
        {
            FactionExtensions.PushFaction(null, ally, force: true);
            manager.FinishProject(project, doCompletionDialog: false, doCompletionLetter: false);
            Find.LetterStack.ReceiveLetter("ResearchFinished".Translate(project.LabelCap),
                project.LabelCap + "\n\n" + project.description, LetterDefOf.PositiveEvent);
        }
        finally
        {
            Receiving = false;
            while (FactionContext.stack.Count > depth) FactionExtensions.PopFaction();
        }
    }

    static void Join(Records[] members, ResearchProjectDef project)
    {
        Amount best = default;
        foreach (var member in members) best = best.Union(member.Read(project));
        if (best.progress <= 0 && best.prints <= 0) return;

        // Including a member's own progress in the maximum can never raise it.
        var floor = new Amount(Math.Min(project.Cost, best.progress) * 0.5f, best.prints);
        foreach (var member in members) member.Raise(project, member.Read(project), floor);
    }

    internal static void Merge(List<AllianceGroups.Change> changes)
    {
        var remaining = Players();
        var data = Multiplayer.WorldComp.factionData;
        while (remaining.Count > 0)
        {
            var group = Connected(remaining[0], remaining);
            foreach (var member in group) remaining.Remove(member);
            if (group.Count < 2 || !changes.Exists(change => change.After == FactionRelationKind.Ally &&
                group.Exists(f => f.loadID == change.A))) continue;
            var managers = group.Select(f => new Records(data[f.loadID].researchManager)).ToArray();
            foreach (var project in DefDatabase<ResearchProjectDef>.AllDefsListForReading)
                Join(managers, project);
        }
    }

    [HarmonyPatch(typeof(ResearchManager), nameof(ResearchManager.ResearchPerformed))]
    static class Work
    {
        static void Prefix(ResearchManager __instance, ref (ResearchProjectDef project, Amount before) __state)
        {
            if (!Receiving && PlayerRelations.Active && __instance.GetProject() is { } project)
                __state = (project, new Records(__instance).Read(project));
        }

        static void Postfix(ResearchManager __instance, (ResearchProjectDef project, Amount before) __state)
        {
            if (__state.project != null)
                Share(__instance, __state.project, new Records(__instance).Read(__state.project).IncreasesSince(__state.before));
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
            if (!Receiving && PlayerRelations.Active && __0 != null) __state = new Records(__instance).Read(__0);
        }

        static void Postfix(ResearchManager __instance, ResearchProjectDef __0, Amount __state)
        {
            if (!Receiving && PlayerRelations.Active && __0 != null)
                Share(__instance, __0, new Records(__instance).Read(__0).IncreasesSince(__state));
        }
    }

    [HarmonyPatch(typeof(ResearchManager), nameof(ResearchManager.FinishProject))]
    static class Completion
    {
        static void Postfix(ResearchManager __instance, ResearchProjectDef proj, bool __runOriginal)
        {
            if (__runOriginal && !Receiving && PlayerRelations.Active && !Multiplayer.InInterface)
                Share(__instance, proj, new Records(__instance).Read(proj), completed: true);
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
