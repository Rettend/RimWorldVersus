using System.Collections.Generic;
using Multiplayer.API;
using RimWorld;
using RimWorld.Planet;
using Verse;
using Verse.Sound;

namespace Multiplayer.Client.Persistent
{
    /// <summary>
    /// Represents an active Caravan Split session. This session will track all the pawns and items being split.
    /// </summary>
    public class CaravanSplittingSession : ExposableSession, ITickingSession, ISessionWithTransferables, ISessionWithCreationRestrictions
    {
        // This session is only possible on the world, so the map is always null.
        public override Map Map => null;

        /// <summary>
        /// The list of items that can be transferred, along with their count.
        /// </summary>
        internal List<TransferableOneWay> transferables;

        /// <summary>
        /// Flag used to indicate that the ui needs to be redrawn.
        /// </summary>
        public bool uiDirty;

        /// <summary>
        /// The caravan being split.
        /// </summary>
        public Caravan Caravan
        {
            get => caravan;
            private set => caravan = value;
        }
        private Caravan caravan;
        private Faction owner;

        public override bool IsSessionValid => Caravan != null && owner != null;

        // Used when saving and loading
        public CaravanSplittingSession(Map map) : base(null)
        {
        }

        /// <summary>
        /// Handles creation of new CaravanSplittingSession.
        /// </summary>
        /// <param name="caravan"></param>
        public static CaravanSplittingSession Of(Caravan caravan)
        {
            var session = new CaravanSplittingSession(null);
            session.Caravan = caravan;
            session.owner = caravan.Faction;
            session.AddItems();
            return session;
        }

        private void AddItems()
        {
            var dialog = PrepareDialogProxy();
            dialog.CalculateAndRecacheTransferables();
            transferables = dialog.transferables;
        }

        /// <summary>
        /// Opens the dialog for a currently ongoing session. This should only be called
        /// when the dialog has been closed but the session still running.
        /// I.E. one player has closed the window without accepting/cancelling the session.
        /// </summary>
        public void OpenWindow(bool sound = true)
        {
            if (Factions.PlayerRelations.Active && !Factions.CommandTarget.Allowed(Caravan, Multiplayer.RealPlayerFaction)) return;
            var dialog = PrepareDialogProxy();
            if (!sound)
                dialog.soundAppear = null;

            CaravanUIUtility.CreateCaravanTransferableWidgets(
                transferables,
                out dialog.pawnsTransfer,
                out dialog.itemsTransfer,
                out dialog.foodAndMedicineTransfer,
                "SplitCaravanThingCountTip".Translate(),
                IgnorePawnsInventoryMode.Ignore,
                () => dialog.DestMassCapacity - dialog.DestMassUsage,
                false,
                Caravan.Tile
            );

            dialog.CountToTransferChanged();

            Find.WindowStack.Add(dialog);
        }

        private CaravanSplittingProxy PrepareDialogProxy()
        {
            CaravanSplittingProxy.CreatingProxy = true;
            try
            {
                return new CaravanSplittingProxy(Caravan) { transferables = transferables, session = this };
            }
            finally { CaravanSplittingProxy.CreatingProxy = false; }
        }

        public override void ExposeData()
        {
            base.ExposeData();
            Scribe_References.Look(ref caravan, "caravan");
            Scribe_References.Look(ref owner, "owner");
            Scribe_Collections.Look(ref transferables, "transferables", LookMode.Deep);
        }

        /// <summary>
        /// Find Transferable by thingId
        /// </summary>
        public Transferable GetTransferableByThingId(int thingId)
        {
            return transferables.Find(tr => tr.things.Any(t => t.thingIDNumber == thingId));
        }

        /// <summary>
        /// Sets the uiDirty flag.
        /// </summary>
        /// <param name="tr"></param>
        public void Notify_CountChanged(Transferable tr)
        {
            uiDirty = true;
        }

        /// <summary>
        /// Cancel a splitting session without accepting it. Closes the dialog and frees Multiplayer.WorldComp.splitSession
        /// </summary>
        [SyncMethod]
        public void CancelSplittingSession() {
            Multiplayer.WorldComp.sessionManager.RemoveSession(this);
        }

        /// <summary>
        /// Resets the counts on all the transferables to 0.
        /// </summary>
        [SyncMethod]
        public void ResetSplittingSession()
        {
            MpTransferableReference.Discard(this);
            transferables.ForEach(t => t.CountToTransfer = 0);
            uiDirty = true;
        }

        /// <summary>
        /// Accept the splitting session, split the caravan in to two caravans, free Multiplayer.WorldComp.splitSession and close the dialog.
        /// If the caravan fails to split, nothing will happen.
        /// </summary>
        [SyncMethod]
        public void AcceptSplitSession(int[] request)
        {
            if (!Available || !LiveTransferables.Unchanged(request, transferables))
            {
                CancelSplittingSession();
                return;
            }
            var dialog = PrepareDialogProxy();
            dialog.CalculateAndRecacheTransferables();
            if (!LiveTransferables.Restore(request, dialog.transferables, owner))
            {
                CancelSplittingSession();
                return;
            }
            dialog.CountToTransferChanged();
            if (dialog.TrySplitCaravan())
            {
                Multiplayer.WorldComp.sessionManager.RemoveSession(this);
                if (TickPatch.currentExecutingCmdIssuedBySelf)
                    SoundDefOf.Tick_High.PlayOneShotOnCamera();
            }
        }

        public override FloatMenuOption GetBlockingWindowOptions(ColonistBar.Entry entry)
        {
            if (Factions.PlayerRelations.Active && !Factions.CommandTarget.Allowed(Caravan, Multiplayer.RealPlayerFaction)) return null;
            if (!Caravan.pawns.Contains(entry.pawn))
                return null;

            return new FloatMenuOption("MpCaravanSplittingSession".Translate(), () =>
            {
                SwitchToMapOrWorld(entry.map);
                CameraJumper.TryJumpAndSelect(entry.pawn);
                OpenWindow();
            });
        }

        private bool Available => IsSessionValid && Caravan.Spawned && Caravan.Faction == owner;

        public void Tick()
        {
            if (!Available || LiveTransferables.MissingPawn(transferables, pawn => Caravan.pawns.Contains(pawn)))
            {
                CancelSplittingSession();
                return;
            }
            if ((Find.TickManager.TicksGame + SessionId) % 120 != 0) return;

            var dialog = PrepareDialogProxy();
            dialog.transferables = new();
            dialog.AddPawnsToTransferables();
            dialog.AddItemsToTransferables();
            LiveTransferables.Refresh(this, ref transferables, dialog.transferables);
            uiDirty = true;
        }

        public override void PostRemoveSession() => MpTransferableReference.Discard(this);

        public override bool IsCurrentlyPausing(Map map) => false;

        public bool CanExistWith(Session other) => other is not CaravanSplittingSession split || split.Caravan?.Faction != Caravan?.Faction;
    }
}
