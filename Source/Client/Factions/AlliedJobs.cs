using System.Linq;
using HarmonyLib;
using RimWorld;
using Verse;
using Verse.AI;

namespace Multiplayer.Client.Factions;

static class AlliedJobs
{
    internal static bool LivingAllies(Faction actor, Faction owner)
    {
        if (!PlayerRelations.Allied(actor, owner)) return false;
        var eliminated = Multiplayer.game?.worldComp?.eliminatedOwners;
        return eliminated == null || !eliminated.Contains(actor.loadID) && !eliminated.Contains(owner.loadID);
    }

    internal static bool CanInstall(Faction actor, Faction owner) =>
        !PlayerRelations.Pair(actor, owner) || LivingAllies(actor, owner);

    internal static bool CanUse(Faction actor, Faction owner) =>
        !PlayerRelations.Pair(actor, owner) || PlayerRelations.Allied(actor, owner);

    [HarmonyPatch(typeof(WorkGiver_DoBill), nameof(WorkGiver_DoBill.JobOnThing))]
    static class BillAccess
    {
        static bool Prefix(Pawn pawn, Thing thing) => thing is not Building || CanUse(pawn.Faction, thing.Faction);
    }

    [HarmonyPatch(typeof(Pawn_JobTracker), nameof(Pawn_JobTracker.TryTakeOrderedJob))]
    static class Orders
    {
        static bool Prefix(Pawn ___pawn, Job job) => !PlayerRelations.Active || !___pawn.Spawned ||
            !PlayerRelations.Player(___pawn.Faction) || Allowed(___pawn.Map, ___pawn.Faction, job);
    }

    static bool Allowed(Map map, Faction actor, Job job)
    {
        if (job?.def == null || NeutralItems.Blocked(job, actor) || !BuildingWork.Allowed(map, actor, job)) return false;
        var def = job.def;
        var target = job.targetA;
        bool Accessible(LocalTargetInfo spot) => CanUse(actor, spot.Thing?.Faction);
        if (def == JobDefOf.LayDown || def == JobDefOf.LayDownAwake || def == JobDefOf.LayDownResting)
            return Accessible(target);
        if (def == JobDefOf.TakeToBedToOperate || def == JobDefOf.TakeDownedPawnToBedDrafted)
            return Accessible(job.targetB);
        if (def == JobDefOf.DoBill || def == JobDefOf.Research || def == JobDefOf.Refuel || def == JobDefOf.RefuelAtomic)
            return target.Thing is not Building || Accessible(target);
        if (def == JobDefOf.FeedPatient || def == JobDefOf.TendPatient || def == JobDefOf.Rescue)
        {
            var patient = (def == JobDefOf.FeedPatient ? job.targetB : target).Pawn;
            return (patient == null || CanUse(actor, patient.HostFaction ?? patient.Faction)) &&
                (def != JobDefOf.Rescue || Accessible(job.targetB));
        }
        if (def == JobDefOf.Lessontaking || def == JobDefOf.Lessongiving)
            return Accessible(target) && Accessible(job.targetB);
        if (def.joyKind != null)
            return Accessible(target) && Accessible(job.targetB) && Accessible(job.targetC);

        bool fish = def == JobDefOf.Fish;
        bool grow = def == JobDefOf.Sow || def == JobDefOf.Harvest || def == JobDefOf.CutPlant ||
            job.workGiverDef?.Worker is WorkGiver_Grower;
        bool haul = def == JobDefOf.HaulToCell || def == JobDefOf.HaulToContainer ||
            def == JobDefOf.CarryGenepackToContainer || def == JobDefOf.HaulToTransporter ||
            def == JobDefOf.HaulToPortal || def == JobDefOf.PrepareCaravan_GatherItems;
        if (!fish && !grow && !haul && def != JobDefOf.BeatFire) return true;
        var comp = map.MpComp();
        if (comp == null || !comp.factionData.TryGetValue(actor.loadID, out var own)) return true;

        bool LostCell(LocalTargetInfo spot)
        {
            var cell = spot.Cell;
            if (!cell.InBounds(map)) return false;
            if (grow && cell.GetEdifice(map) is Building_PlantGrower grower)
                return !CanUse(actor, grower.Faction);
            bool lost = false;
            foreach (var data in comp.Residents)
            {
                bool applies = fish ? data.zoneManager.ZoneAt(cell) is Zone_Fishing :
                    grow ? data.zoneManager.ZoneAt(cell) is Zone_Growing :
                    haul ? data.haulDestinationManager.SlotGroupAt(cell) != null : data.areaManager.Home[cell];
                if (!applies) continue;
                if (data == own || PlayerRelations.Allied(actor, data.colony)) return false;
                lost = true;
            }
            return lost;
        }

        if (haul)
        {
            return Accessible(job.targetB) && (def != JobDefOf.HaulToCell || !LostCell(job.targetB)) &&
                job.targetQueueB?.Exists(t => !Accessible(t)) != true;
        }
        return !LostCell(target) && job.targetQueueA?.Exists(LostCell) != true;
    }

    internal static void Stop(Map map, Faction a, Faction b)
    {
        StopFor(a, b);
        StopFor(b, a);

        void StopFor(Faction actor, Faction former)
        {
            if (!map.MpComp().factionData.TryGetValue(former.loadID, out var other) ||
                !map.MpComp().factionData.ContainsKey(actor.loadID)) return;
            using var scope = new FactionMapScope(map, actor);
            AlliedLoading.Separate(map, actor);
            AlliedBeds.Separate(map, actor, former);
            BuildingWork.Separate(map, actor, former);
            foreach (var table in map.listerBuildings.allBuildingsColonist.OfType<Building_WorkTable>())
                if (table.Faction == actor)
                    foreach (var bill in table.BillStack.Bills.OfType<Bill_Production>())
                    {
                        if (bill is Bill_ProductionWithUft uft && uft.BoundUft?.Creator?.Faction == former)
                            uft.SetBoundUft(null);
                        if (!AlliedBills.Accessible(bill.GetSlotGroup(), actor))
                            bill.SetStoreMode(BillStoreModeDefOf.DropOnFloor);
                        if (!AlliedBills.Accessible(bill.GetIncludeSlotGroup(), actor))
                            bill.SetIncludeGroup(null);
                    }

            bool Invalid(Job job) => !Allowed(map, actor, job);
            foreach (var pawn in map.mapPawns.SpawnedPawnsInFaction(actor).OrderBy(p => p.thingIDNumber).ToList())
            {
                if (pawn.jobs == null) continue;
                var priority = pawn.mindState?.priorityWork;
                if (priority != null && priority.Cell.InBounds(map))
                {
                    var cell = priority.Cell;
                    if (cell.GetThingList(map).Exists(t => t.Faction == former) ||
                        BuildingWork.Order(priority.WorkGiver?.Worker) is { } order &&
                        BuildingWork.FormerFloor(map, cell, order, former) ||
                        other.zoneManager.ZoneAt(cell) is Zone_Growing or Zone_Fishing or Zone_Stockpile ||
                        priority.WorkGiver?.Worker is WorkGiver_FightFires && other.areaManager.Home[cell])
                        priority.Clear();
                }
                pawn.jobs.jobQueue.RemoveAll(pawn, Invalid);
                if (pawn.CurJob is { } job && Invalid(job))
                    pawn.jobs.EndCurrentJob(JobCondition.InterruptForced, startNewJob: false);
            }
        }
    }
}

[HarmonyPatch(typeof(WorkGiver_Researcher), nameof(WorkGiver_Researcher.HasJobOnThing))]
static class AlliedResearchBench
{
    static bool Prefix(Pawn pawn, Thing t) => AlliedJobs.CanUse(pawn.Faction, t.Faction);

    static void Postfix(WorkGiver_Researcher __instance, Pawn pawn, Thing t, bool forced, ref bool __result)
    {
        if (!__result || forced || !PlayerRelations.Allied(pawn.Faction, t.Faction)) return;
        int distance = pawn.Position.DistanceToSquared(t.Position);
        foreach (var own in pawn.Map.listerThings.ThingsInGroup(ThingRequestGroup.ResearchBench))
            if (own.Faction == pawn.Faction && pawn.Position.DistanceToSquared(own.Position) < distance &&
                !own.IsForbidden(pawn) && __instance.HasJobOnThing(pawn, own) &&
                pawn.CanReach(own, __instance.PathEndMode, __instance.MaxPathDanger(pawn)))
            {
                __result = false;
                return;
            }
    }
}

[HarmonyPatch(typeof(ReservationManager), nameof(ReservationManager.TryGetReserver))]
static class SharedReservations
{
    static void Postfix(ReservationManager __instance, LocalTargetInfo target, Faction faction, ref Pawn reserver, ref bool __result)
    {
        if (__result || !target.IsValid || !PlayerRelations.Active || !PlayerRelations.Player(faction) ||
            AlliedStorage.Current(__instance.map) is not { allies.Length: > 0 }) return;
        foreach (var entry in __instance.reservations)
            if (entry.Target == target && PlayerRelations.Allied(faction, entry.Claimant.Faction))
            {
                reserver = entry.Claimant;
                __result = true;
                return;
            }
    }
}
