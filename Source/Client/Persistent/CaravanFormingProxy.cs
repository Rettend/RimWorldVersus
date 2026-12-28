using System.Collections.Generic;
using System.Linq;
using RimWorld;
using RimWorld.Planet;
using System;
using UnityEngine;
using Verse;

namespace Multiplayer.Client
{
    public class CaravanFormingProxy : Dialog_FormCaravan, ISwitchToMap
    {
        public static CaravanFormingProxy drawing;

        public CaravanFormingSession Session => map.MpComp()?.sessionManager.GetFirstWithId<CaravanFormingSession>(originalSessionId)
            is { } session && (!Factions.PlayerRelations.Active || session.faction == Multiplayer.RealPlayerFaction) ? session : null;

        public int originalSessionId;

        public CaravanFormingProxy(int originalSessionId, Map map, bool reform = false, Action onClosed = null, bool mapAboutToBeRemoved = false, IntVec3? meetingSpot = null) : base(map, reform, onClosed, mapAboutToBeRemoved, meetingSpot)
        {
            this.originalSessionId = originalSessionId;
        }

        internal int[] request;
        internal int[] warnings;

        // Match the conditions shown by Dialog_FormCaravan.TrySend without comparing translated text.
        internal int[] Warnings()
        {
            var result = new List<int> { startingTile.tileId, startingTile.layerId, destinationTile.tileId, destinationTile.layerId };
            if (reform) return result.ToArray();

            var pawns = TransferableUtility.GetPawnsFromTransferables(transferables);
            float days = DaysWorthOfFood.days;
            result.Add(days < 0.1f ? 0 : days < 5f ? Mathf.RoundToInt(days * 10f) : MostFoodWillRotSoon ? -1 : -2);
            result.Add(pawns.Any(p => CaravanUtility.IsOwner(p, Faction.OfPlayer) && !p.skills.GetSkill(SkillDefOf.Social).TotallyDisabled) ? 1 : 0);
            result.Add(ShouldShowWarningForUndesirableFood() ? 1 : 0);
            result.Add(ShouldShowWarningForMechWithoutMechanitor() ? 1 : 0);
            if (ModsConfig.BiotechActive)
                foreach (var pawn in pawns)
                    if (pawn.health.hediffSet.GetFirstHediffOfDef(HediffDefOf.PsychicBond) is Hediff_PsychicBond bond &&
                        ThoughtWorker_PsychicBondProximity.NearPsychicBondedPerson(pawn, bond) && !pawns.Contains(bond.target))
                    {
                        result.Add(pawn.thingIDNumber);
                        result.Add(bond.target.thingIDNumber);
                    }
            return result.ToArray();
        }

        internal void RefreshDisplay()
        {
            massUsageDirty = massCapacityDirty = tilesPerDayDirty = daysWorthOfFoodDirty = true;
            foragedFoodPerDayDirty = visibilityDirty = ticksToArriveDirty = true;
        }

        public override void DoWindowContents(Rect inRect)
        {
            var session = Session;
            SyncSessionWithTransferablesMarker.DrawnSessionWithTransferables = session;
            drawing = this;

            try
            {
                if (session == null)
                {
                    Close();
                    return;
                }
                if (transferables != session.transferables)
                {
                    transferables = session.transferables;
                    Persistent.LiveTransferables.BindWidgets(transferables, pawnsTransfer, itemsTransfer, travelSuppliesTransfer);
                }
                if (session.uiDirty)
                {
                    RefreshDisplay();
                    startingTile = session.startingTile;
                    destinationTile = session.destinationTile;
                    autoSelectTravelSupplies = session.autoSelectTravelSupplies;

                    session.uiDirty = false;
                }

                base.DoWindowContents(inRect);
            }
            finally
            {
                drawing = null;
                SyncSessionWithTransferablesMarker.DrawnSessionWithTransferables = null;
            }
        }
    }

}
