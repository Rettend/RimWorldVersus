using HarmonyLib;
using RimWorld;
using Verse;
using MpClient = Multiplayer.Client.Multiplayer;

namespace RimWorldVersus
{
    internal static class RescuedColonist
    {
        // These are simulation checks, not permissions for the local interface.
        // Never use RealPlayerFaction or the context-sensitive IsColonist here.
        internal static bool Active =>
            MpClient.session != null && MpClient.GameComp?.multifaction == true &&
            (MpClient.Ticking || MpClient.ExecutingCmds);

        internal static bool IsOrdinaryPlayerColonist(Pawn pawn) =>
            pawn != null && pawn.Faction?.IsPlayer == true && pawn.RaceProps.Humanlike &&
            !pawn.IsMutant && !pawn.IsSubhuman && pawn.guest != null &&
            pawn.guest.GuestStatus == GuestStatus.Guest && pawn.SlaveFaction == null &&
            (pawn.questTags == null || pawn.questTags.Count == 0) &&
            !pawn.IsQuestLodger() && pawn.GetExtraHostFaction() == null &&
            !pawn.IsBorrowedByAnyFaction();

        internal static void ClearRescueGuestStatus(Pawn pawn)
        {
            BillStack surgeryStack = pawn.health.surgeryBills;
            Bill[] surgeryBills = surgeryStack.Bills.ToArray();
            Pawn_Ownership ownership = pawn.ownership;
            Building_Bed ownedBed = ownership?.OwnedBed;
            Building_Bed deathrestCasket = ownership?.AssignedDeathrestCasket;

            // Refresh components and registries without changing pawn.Faction.
            // Vanilla clears the surgery list, but does not delete its Bills.
            pawn.guest.SetGuestStatus(null);
            foreach (Bill bill in surgeryBills)
                surgeryStack.AddBill(bill);

            if (ownership == null)
                return;

            // Guest-status notification unclaims even the pawn's own faction's
            // beds. Restore only valid original assignments, never a foreign
            // rescue bed or a replacement assignment made during the transition.
            // Claim the ordinary bed first: ClaimBedIfNonMedical has a special
            // deathrest branch, so never pass a deathrest casket to that method.
            if (ownership.OwnedBed == null && CanRestoreAssignment(pawn, ownedBed) &&
                ownedBed.def != ThingDefOf.DeathrestCasket &&
                ownedBed.OwnersForReading.Count < ownedBed.SleepingSlotsCount &&
                ownership.ClaimBedIfNonMedical(ownedBed))
                ownedBed.NotifyRoomAssignedPawnsChanged();

            // ClaimDeathrestCasket can evict an existing owner. Require an empty
            // casket as well as CanAssignTo's gene/binding eligibility checks.
            if (ownership.AssignedDeathrestCasket == null &&
                CanRestoreAssignment(pawn, deathrestCasket) &&
                deathrestCasket.OwnersForReading.Count == 0 &&
                ownership.ClaimDeathrestCasket(deathrestCasket))
                deathrestCasket.NotifyRoomAssignedPawnsChanged();
        }

        private static bool CanRestoreAssignment(Pawn pawn, Building_Bed bed)
        {
            if (bed == null || bed.Destroyed || bed.Faction != pawn.Faction ||
                bed.Medical || !bed.ForColonists)
                return false;

            CompAssignableToPawn assignable = bed.CompAssignableToPawn;
            return assignable != null && assignable.HasFreeSlot &&
                assignable.CanAssignTo(pawn).Accepted && !assignable.IdeoligionForbids(pawn);
        }
    }

    // MP 4a3be27's two target annotations merge to CarryDownedPawn only, leaving
    // TakeToBed's guest creation intact. Intentionally retain that temporary
    // host while downed: FeedPatientUtility uses it to authorize rescuer feeding.
    // Vanilla undowning never releases established player-faction rescue guests.
    // Clear both new and saved cases on the next mobile pawn tick, under MP's
    // pawn faction context, not on load or through local UI permissions. Permanent
    // injuries must not prevent return to control, so no hediff test is needed.
    [HarmonyPatch(typeof(Pawn_GuestTracker), nameof(Pawn_GuestTracker.GuestTrackerTickInterval))]
    internal static class RescuedColonistGuestTickPatch
    {
        private static void Prefix(Pawn_GuestTracker __instance, Pawn ___pawn)
        {
            if (!RescuedColonist.Active) return;
            Multiplayer.Client.AlliedDoors.CheckExit(___pawn);
            if (__instance.HostFaction?.IsPlayer != true ||
                __instance.HostFaction == ___pawn.Faction || !___pawn.Spawned ||
                ___pawn.Dead || ___pawn.Downed ||
                !RescuedColonist.IsOrdinaryPlayerColonist(___pawn))
                return;

            Multiplayer.Client.AlliedDoors.Recovered(___pawn);
            RescuedColonist.ClearRescueGuestStatus(___pawn);
        }
    }
}
