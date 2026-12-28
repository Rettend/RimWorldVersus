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
    private bool sharedResearchInitialized = true;
    public static bool Active => Multiplayer.Client != null && Multiplayer.game?.gameComp?.multifaction == true;
    public static bool Player(Faction f) => f is { IsPlayer: true, temporary: false } && f != Multiplayer.game?.worldComp?.spectatorFaction;
    public static bool Pair(Faction a, Faction b) => Active && a != b && Player(a) && Player(b);
    internal static bool Participating(Faction faction) => Player(faction) && !FactionElimination.IsEliminated(faction);
    internal static bool CanNegotiate(Faction a, Faction b) => Pair(a, b) && Participating(a) && Participating(b);
    public static PlayerRelations Current => Find.World.GetComponent<PlayerRelations>();

    public override void ExposeData()
    {
        offers.ExposeData();
        Scribe_Values.Look(ref sharedResearchInitialized, "sharedResearchInitialized");
        if (Active && Scribe.mode == LoadSaveMode.PostLoadInit)
            RelationOffers.Normalize(Find.FactionManager.AllFactions, Multiplayer.WorldComp.spectatorFaction);
    }

    internal void InitializeResearch()
    {
        if (sharedResearchInitialized) return;
        AlliedResearch.Merge(Pairs());
        sharedResearchInitialized = true;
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

    internal void Establish(Faction actor, List<int> retired, int[] choices)
    {
        foreach (var id in retired)
        {
            offers.Retire(id);
            if (Find.FactionManager.GetById(id) is not { } old) continue;
            foreach (var other in Find.FactionManager.AllFactions.Where(f => Pair(old, f)).OrderBy(f => f.loadID))
            {
                if (old.RelationKindWith(other) == FactionRelationKind.Neutral) continue;
                bool allied = Allied(old, other);
                RelationOffers.Set(old, other, FactionRelationKind.Neutral);
                if (allied) AlliedItems.Change(old, other, false);
                Refresh(old, other);
            }
        }

        var notifications = new List<System.Action>();
        for (int i = 0; i < choices.Length; i += 2)
        {
            var other = Find.FactionManager.GetById(choices[i]);
            if (CanNegotiate(actor, other))
                Update(actor, other, (FactionRelationKind)choices[i + 1], Action.Choose, notifications);
        }
        AlliedResearch.Merge(Pairs().Where(pair => pair.Item1 == actor || pair.Item2 == actor));
        foreach (var notify in notifications)
            notify();
    }

    void Update(Faction actor, Faction other, FactionRelationKind kind, Action action, List<System.Action> notifications = null)
    {
        if (!Pair(actor, other)) return;
        var previous = actor.RelationKindWith(other);
        var result = offers.Update(actor, other, kind, action);
        if (result == RelationOffers.Result.Unchanged) return;
        if (result == RelationOffers.Result.Changed)
        {
            bool allied = Allied(actor, other);
            if (allied != (previous == FactionRelationKind.Ally))
                AlliedItems.Change(actor, other, allied);
            if (allied && notifications == null)
                AlliedResearch.Merge([(actor, other)]);
            Refresh(actor, other);
            // No existing jobs target a new colony. Lord transitions cannot be rolled back.
            if (notifications == null)
                foreach (var map in Find.Maps)
                {
                    React(map, actor, other, previous);
                    React(map, other, actor, previous);
                }
        }

        void Send() => Notify(actor, other, kind, result == RelationOffers.Result.Proposed);
        if (notifications == null) Send();
        else notifications.Add(Send);
    }

    internal static bool Allied(Faction a, Faction b) =>
        Pair(a, b) && a.RelationWith(b, allowNull: true)?.kind == FactionRelationKind.Ally;

    internal static void Refresh(Faction actor, Faction other)
    {
        ColoredText.ClearCache();
        foreach (var map in Find.Maps)
        {
            map.attackTargetsCache.Notify_FactionHostilityChanged(actor, other);
            map.reachability.ClearCache();
            foreach (var door in map.listerThings.AllThings.OfType<Building_Door>())
                if (door.Faction == actor || door.Faction == other) door.compForbiddable?.UpdateOverlayHandle();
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

    static void Notify(Faction a, Faction b, FactionRelationKind kind, bool proposal)
    {
        var text = proposal
            ? (kind == FactionRelationKind.Ally ? "MpVersusWantsAlliance" : "MpVersusWantsPeace").Translate(a.Name)
            : kind switch
            {
                FactionRelationKind.Ally => "MpVersusNowAllies".Translate(a.Name, b.Name),
                FactionRelationKind.Hostile => "MpVersusNowAtWar".Translate(a.Name, b.Name),
                _ => "MpVersusNowNeutral".Translate(a.Name, b.Name)
            };
        FactionLetterStack.Deliver(Find.FactionManager.AllFactions.Where(Participating), proposal ? b : null,
            () => RelationLetter.Send(a, b, kind, proposal, text));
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
    static bool Prefix(FactionRelation __instance, Faction faction) => !PlayerRelations.Pair(faction, __instance.other);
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
