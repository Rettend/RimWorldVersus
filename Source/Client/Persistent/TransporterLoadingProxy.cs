using System.Collections.Generic;
using RimWorld;
using UnityEngine;
using Verse;

namespace Multiplayer.Client
{
    public class TransporterLoadingProxy : Dialog_LoadTransporters, ISwitchToMap
    {
        public bool itemsReady;
        internal int[] request;
        internal bool immobile;

        public static TransporterLoadingProxy drawing;

        public int originalSessionId;
        public TransporterLoading Session => map.MpComp()?.sessionManager.GetFirstWithId<TransporterLoading>(originalSessionId)
            is { } session && (!Factions.PlayerRelations.Active || session.faction == Multiplayer.RealPlayerFaction) ? session : null;

        public TransporterLoadingProxy(Map map, List<CompTransporter> transporters) : base(map, transporters)
        {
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
                    Persistent.LiveTransferables.BindWidgets(transferables, pawnsTransfer, itemsTransfer);
                }
                if (session.uiDirty)
                {
                    CountToTransferChanged();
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
