using System.Linq;
using HarmonyLib;
using RimWorld;
using Verse;
using Verse.AI;

namespace Multiplayer.Client.Factions;

static class AlliedJobs
{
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

            bool LostZone(LocalTargetInfo spot) => spot.Cell.InBounds(map) &&
                (other.zoneManager.ZoneAt(spot.Cell) is Zone_Growing or Zone_Fishing ||
                 spot.Cell.GetEdifice(map)?.Faction == former);

            foreach (var pawn in map.mapPawns.SpawnedPawnsInFaction(actor).OrderBy(p => p.thingIDNumber).ToList())
            {
                var job = pawn.CurJob;
                if (job == null) continue;
                var target = job.targetA;
                bool work = job.def == JobDefOf.DoBill || job.def == JobDefOf.Research || job.def == JobDefOf.Refuel ||
                    job.def == JobDefOf.RefuelAtomic;
                bool zone = job.def == JobDefOf.Fish || job.def == JobDefOf.Sow ||
                    job.workGiverDef?.Worker is WorkGiver_Grower;
                bool haul = job.def == JobDefOf.HaulToCell || job.def == JobDefOf.HaulToContainer ||
                    job.def == JobDefOf.CarryGenepackToContainer || job.def == JobDefOf.HaulToTransporter ||
                    job.def == JobDefOf.HaulToPortal || job.def == JobDefOf.PrepareCaravan_GatherItems;
                if (work && target.Thing?.Faction == former ||
                    zone && (LostZone(target) || job.targetQueueA?.Exists(LostZone) == true) ||
                    haul && (job.targetB.Thing?.Faction == former || job.targetB.Cell.InBounds(map) &&
                        other.haulDestinationManager.SlotGroupAt(job.targetB.Cell) != null ||
                        target.Thing is { Spawned: true } item && !ColonyStock.Available(item)) ||
                    (job.def == JobDefOf.TendPatient || job.def == JobDefOf.Rescue) &&
                        target.Thing?.Faction == former ||
                    job.def == JobDefOf.FeedPatient && job.targetB.Thing?.Faction == former)
                    pawn.jobs.EndCurrentJob(JobCondition.InterruptForced, startNewJob: false);
            }
        }
    }
}

[HarmonyPatch(typeof(WorkGiver_Researcher), nameof(WorkGiver_Researcher.HasJobOnThing))]
static class AlliedResearchBench
{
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
