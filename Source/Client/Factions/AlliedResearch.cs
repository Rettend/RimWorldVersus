using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using RimWorld;
using Verse;

namespace Multiplayer.Client.Factions;

internal static class AlliedResearch
{
    const float AllyShare = 0.5f;

    internal readonly struct Amount(float progress, int prints)
    {
        internal readonly float progress = progress;
        internal readonly int prints = prints;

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
        if (!PlayerRelations.Active || Multiplayer.InInterface || manager != Find.ResearchManager) return null;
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

    // The same rule applies when joining and during the alliance, so queues and completed projects stay separate.
    static Amount Floor(ResearchProjectDef project, Amount best) =>
        new(Math.Min(project.Cost, best.progress) * AllyShare, best.prints);

    static void Share(ResearchManager manager, ResearchProjectDef project)
    {
        if (project == null || Source(manager) is not { } actor) return;
        var floor = Floor(project, new Records(manager).Read(project));
        if (floor.progress <= 0 && floor.prints <= 0) return;
        foreach (var ally in Connected(actor, Players()))
        {
            if (ally == actor) continue;
            var records = new Records(Multiplayer.WorldComp.factionData[ally.loadID].researchManager);
            records.Raise(project, records.Read(project), floor);
        }
    }

    static void Join(Records[] members, ResearchProjectDef project)
    {
        Amount best = default;
        foreach (var member in members) best = best.Union(member.Read(project));
        if (best.progress <= 0 && best.prints <= 0) return;

        // Including a member's own progress in the maximum can never raise it.
        var floor = Floor(project, best);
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
        static void Postfix(ResearchManager __instance) => Share(__instance, __instance.GetProject());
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

        static void Postfix(ResearchManager __instance, ResearchProjectDef __0) => Share(__instance, __0);
    }

    [HarmonyPatch(typeof(ResearchManager), nameof(ResearchManager.FinishProject))]
    static class Completion
    {
        static void Postfix(ResearchManager __instance, ResearchProjectDef proj) => Share(__instance, proj);
    }
}
