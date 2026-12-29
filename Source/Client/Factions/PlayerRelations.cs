using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using Verse;
using Verse.AI;
using Action = Multiplayer.Client.Factions.RelationOffers.Action;

namespace Multiplayer.Client.Factions;

public sealed class PlayerRelations(World world) : WorldComponent(world)
{
    public readonly RelationOffers offers = new();
    public static bool Active => Multiplayer.Client != null && Multiplayer.game?.gameComp?.multifaction == true;
    public static bool Player(Faction f) => f is { IsPlayer: true, temporary: false } && f != Multiplayer.game?.worldComp?.spectatorFaction;
    public static bool Pair(Faction a, Faction b) => Active && a != b && Player(a) && Player(b);
    internal static bool Allied(Faction a, Faction b) =>
        Pair(a, b) && a.RelationWith(b, allowNull: true)?.kind == FactionRelationKind.Ally;

    internal static bool Participating(Faction faction) => Player(faction) && !FactionElimination.IsEliminated(faction);
    internal static bool CanNegotiate(Faction a, Faction b) => Pair(a, b) && Participating(a) && Participating(b);
    public static PlayerRelations Current => Find.World.GetComponent<PlayerRelations>();

    static Faction Get(int id) => Find.FactionManager.GetById(id);
    static IEnumerable<Faction> Players => Find.FactionManager.AllFactions.Where(Player).OrderBy(f => f.loadID);

    internal static AllianceGroups Groups() => new(Players.Select(f => f.loadID), (a, b) => Get(a).RelationKindWith(Get(b)));

    public override void ExposeData()
    {
        offers.ExposeData();
        if (!Active || Scribe.mode != LoadSaveMode.PostLoadInit || Multiplayer.WorldComp.spectatorFaction == null) return;
        RelationOffers.Normalize(Find.FactionManager.AllFactions, Multiplayer.WorldComp.spectatorFaction);
        var groups = Groups();
        foreach (var f in Players.Where(f => ColonyOwnership.Instance.Retired(f.loadID)))
            groups.Remove(f.loadID);
        groups.Normalize();
        Apply(groups, loading: true);
    }

    public override void WorldComponentTick()
    {
        if (Active && Find.TickManager.TicksGame % 250 == 0)
            RemoveEliminated();
    }

    internal System.Action Snapshot()
    {
        var restoreOffers = offers.Snapshot();
        var eliminated = Multiplayer.WorldComp.eliminatedOwners.ToList();
        return () =>
        {
            Multiplayer.WorldComp.eliminatedOwners = eliminated;
            restoreOffers();
        };
    }

    void RemoveEliminated(AllianceGroups arrival = null)
    {
        AllianceGroups groups = arrival;
        var eliminated = Multiplayer.WorldComp.eliminatedOwners;
        foreach (var f in Players)
        {
            if (Participating(f))
            {
                if (eliminated.Contains(f.loadID) && !ColonyOwnership.Instance.Retired(f.loadID))
                    eliminated.Remove(f.loadID);
                continue;
            }
            if (!eliminated.Contains(f.loadID)) eliminated.Add(f.loadID);
            offers.Retire(f.loadID);
            if (Players.Any(other => other != f && f.RelationKindWith(other) != FactionRelationKind.Neutral))
                (groups ??= Groups()).Remove(f.loadID);
        }
        if (arrival == null && groups != null) Apply(groups);
    }

    internal static IEnumerable<(Faction, Faction)> Pairs() =>
        RelationOffers.PlayerPairs(Find.FactionManager.AllFactions, Multiplayer.WorldComp.spectatorFaction);

    public static void Initialize(Faction a, Faction b)
    {
        a.SetRelation(new FactionRelation(b, FactionRelationKind.Neutral));
        if (Pair(a, b)) RelationOffers.Set(a, b, FactionRelationKind.Neutral);
    }

    public static void Respond(Faction other, FactionRelationKind kind, Action action)
    {
        var actor = TickPatch.currentExecutingCmdFaction;
        if (CanNegotiate(actor, other))
            Current.Update(actor, other, kind, action);
    }

    internal static bool ValidChoices(int[] choices)
    {
        if (choices == null || choices.Length % 2 != 0) return false;
        var seen = new HashSet<int>();
        for (int i = 0; i < choices.Length; i += 2)
            if (!seen.Add(choices[i]) || !Player(Find.FactionManager.GetById(choices[i])) ||
                (FactionRelationKind)choices[i + 1] is < FactionRelationKind.Hostile or > FactionRelationKind.Ally)
                return false;
        return true;
    }

    internal List<AllianceGroups.Change> Establish(Faction actor, List<int> retired, int[] choices)
    {
        var groups = Groups();
        foreach (var id in retired)
        {
            offers.Retire(id);
            if (Player(Get(id))) groups.Remove(id);
        }

        RemoveEliminated(groups);
        var selected = new List<(int, FactionRelationKind)>();
        for (int i = 0; i < choices.Length; i += 2)
            if (CanNegotiate(actor, Get(choices[i])))
                selected.Add((choices[i], (FactionRelationKind)choices[i + 1]));

        var targets = groups.Arrive(actor.loadID, selected);
        var changes = groups.Changes();
        Apply(groups, arrival: true);
        foreach (var id in targets)
        {
            offers.Propose(actor.loadID, id, FactionRelationKind.Ally);
            Propose(actor, Get(id), FactionRelationKind.Ally, groups);
        }
        return changes;
    }

    void Update(Faction actor, Faction other, FactionRelationKind kind, Action action)
    {
        RemoveEliminated();
        var groups = Groups();
        switch (offers.Update(groups, actor, other, kind, action))
        {
            case RelationOffers.Result.Proposed:
                Propose(actor, other, kind, groups);
                break;
            case RelationOffers.Result.Changed:
                Apply(groups, leaver: actor.RelationKindWith(other) == FactionRelationKind.Ally ? actor : null);
                break;
        }
    }

    void Apply(AllianceGroups groups, bool arrival = false, bool loading = false, Faction leaver = null)
    {
        var changes = groups.Changes();
        foreach (var change in changes)
            RelationOffers.Set(Get(change.A), Get(change.B), change.After);
        offers.Prune(groups, changes);
        if (!arrival && !loading && changes.Count != 0) world?.GetComponent<TravelGroups>()?.CheckAlliances(leaver);
        if (loading || changes.Count == 0) return;
        if (!arrival)
        {
            AlliedItems.Apply(changes);
            NeutralItems.Peace(changes);
        }

        foreach (var change in changes)
        {
            var a = Get(change.A);
            var b = Get(change.B);
            if (!arrival && change.Before == FactionRelationKind.Ally)
                foreach (var map in Find.Maps) AlliedJobs.Stop(map, a, b);
            Refresh(a, b);
            // Colony creation can roll back, but lord transitions cannot.
            if (arrival) continue;
            foreach (var map in Find.Maps)
            {
                React(map, a, b, change.Before);
                React(map, b, a, change.Before);
            }
        }
        if (!arrival) MergeResearch(changes);
        Notify(changes, leaver);
    }

    internal static void Arrived(List<AllianceGroups.Change> changes)
    {
        if (changes == null) return;
        MergeResearch(changes);
        AlliedItems.Arrived(changes);
    }

    static void MergeResearch(List<AllianceGroups.Change> changes)
    {
        if (changes.Exists(change => change.After == FactionRelationKind.Ally)) AlliedResearch.Merge(changes);
    }

    internal static void Refresh(Faction actor, Faction other)
    {
        ColoredText.ClearCache();
        foreach (var map in Find.Maps)
        {
            map.attackTargetsCache.Notify_FactionHostilityChanged(actor, other);
            map.reachability.ClearCache();
            foreach (var thing in map.listerThings.AllThings)
                if (thing is Building or Blueprint && (thing.Faction == actor || thing.Faction == other))
                    ((ThingWithComps)thing).compForbiddable?.UpdateOverlayHandle();
            var data = map.MpComp().factionData;
            if (data.TryGetValue(actor.loadID, out var first)) first.dangerWatcher.lastUpdateTick = -10000;
            if (data.TryGetValue(other.loadID, out var second)) second.dangerWatcher.lastUpdateTick = -10000;
            foreach (var region in map.regionGrid.AllRegions_NoRebuild_InvalidAllowed)
                region.cachedDangers.Clear();
        }
    }

    static void React(Map map, Faction owner, Faction other, FactionRelationKind previous)
    {
        map.PushFaction(owner, force: true);
        try
        {
            foreach (var lord in map.lordManager.lords.Where(l => l.faction == owner).ToList())
                lord.Notify_FactionRelationsChanged(other, previous);
            if (previous != FactionRelationKind.Hostile) return;

            bool Attacking(Job job) => job?.targetA.Thing?.Faction == other &&
                (job.def == JobDefOf.AttackMelee || job.def == JobDefOf.AttackStatic);
            foreach (var pawn in map.mapPawns.AllPawnsSpawned.Where(p => p.Faction == owner).ToList())
            {
                pawn.jobs?.jobQueue.RemoveAll(pawn, Attacking);
                if (Attacking(pawn.CurJob))
                    pawn.jobs.EndCurrentJob(JobCondition.InterruptForced, startNewJob: false);
                if (pawn.stances?.curStance is Stance_Warmup warmup && warmup.focusTarg.Thing?.Faction == other)
                    pawn.stances.CancelBusyStanceHard();
            }
            foreach (var turret in map.listerThings.AllThings.OfType<Building_Turret>()
                         .Where(t => t.Faction == owner).OrderBy(t => t.thingIDNumber))
            {
                if (turret.ForcedTarget.Thing?.Faction == other)
                    turret.forcedTarget = LocalTargetInfo.Invalid;
                if (turret is Building_TurretGun gun && gun.CurrentTarget.Thing?.Faction == other)
                    gun.ResetCurrentTarget();
            }
        }
        finally { map.PopFaction(); }
    }

    static void Propose(Faction actor, Faction other, FactionRelationKind kind, AllianceGroups groups)
    {
        var text = (kind == FactionRelationKind.Ally ? "MpVersusWantsAlliance" : "MpVersusWantsPeace").Translate(actor.Name);
        FactionLetterStack.Deliver(groups.Members(other.loadID).Select(Get).Where(Participating), null,
            () => RelationLetter.Send(actor, Faction.OfPlayer, kind, true, text));
    }

    static void Notify(List<AllianceGroups.Change> changes, Faction leaver)
    {
        foreach (var player in Players.Where(Participating))
        {
            int id = player.loadID;
            var affected = changes.Where(c => c.A == id || c.B == id)
                .Select(c => (other: Get(c.A == id ? c.B : c.A), c.After)).ToList();
            if (affected.Count == 0) continue;
            var lines = new List<string>();
            if (leaver != null)
                lines.Add(leaver == player
                    ? "MpVersusYouLeft".Translate(string.Join(", ", affected.Select(c => c.other.Name)))
                    : "MpVersusLeft".Translate(leaver.Name));
            foreach (var group in affected.GroupBy(c => c.After))
            {
                if (leaver != null && group.Key == FactionRelationKind.Neutral) continue;
                var key = group.Key switch
                {
                    FactionRelationKind.Ally => "MpVersusNowAllies",
                    FactionRelationKind.Hostile => "MpVersusNowAtWar",
                    _ => "MpVersusNowNeutral"
                };
                lines.Add(key.Translate(string.Join(", ", group.Select(c => c.other.Name))));
            }
            var first = affected[0];
            FactionLetterStack.Deliver(new[] { player }, player,
                () => RelationLetter.Send(first.other, player, first.After, false, string.Join("\n", lines)));
        }
    }
}

[HarmonyPatch]
static class PreventPlayerGoodwill
{
    static IEnumerable<System.Reflection.MethodBase> TargetMethods()
    {
        yield return AccessTools.Method(typeof(Faction), nameof(Faction.CanChangeGoodwillFor));
        yield return AccessTools.Method(typeof(Faction), nameof(Faction.SetRelationDirect));
        yield return AccessTools.Method(typeof(Faction), nameof(Faction.ChangeGoodwill_Debug));
    }

    static bool Prefix(Faction __instance, Faction other) => !PlayerRelations.Pair(__instance, other);
}

[HarmonyPatch(typeof(FactionRelation), nameof(FactionRelation.CheckKindThresholds))]
static class PreventAutomaticRelations
{
    // Includes the spectators, who would otherwise drift into an alliance with every colony.
    static bool Prefix(FactionRelation __instance, Faction faction) =>
        !PlayerRelations.Active || !faction.IsPlayer || !__instance.other.IsPlayer;
}

[HarmonyPatch(typeof(FactionUtility), nameof(FactionUtility.ResetAllFactionRelations))]
static class PreservePlayerRelations
{
    static void Prefix(out List<(Faction, Faction, FactionRelationKind)> __state) =>
        __state = PlayerRelations.Active ? PlayerRelations.Pairs().Select(p => (p.Item1, p.Item2, p.Item1.RelationKindWith(p.Item2))).ToList() : null;

    static void Postfix(List<(Faction, Faction, FactionRelationKind)> __state)
    {
        if (__state == null) return;
        foreach (var (a, b, kind) in __state)
            RelationOffers.Set(a, b, kind);
    }
}
