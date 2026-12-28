using RimWorld;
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
